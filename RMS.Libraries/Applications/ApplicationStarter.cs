using Dapper;
using Microsoft.Extensions.Options;
using Npgsql;
using RMS.Libraries.Audit;
using RMS.Libraries.Candidates;
using RMS.Libraries.Notifications;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;

namespace RMS.Libraries.Applications;

/// <summary>The one place where an application begins, whether by hand, by import or by a referral.</summary>
public sealed class ApplicationStarter(AuditService audit, NotificationService notifications, IOptions<RecruitmentSettings> settings, CurrentUser current)
{
    public const string Entity = "Application";

    private sealed class JobRow
    {
        public int CompanyId { get; set; }
        public int DepartmentId { get; set; }
        public string JobNo { get; set; } = "";
        public string JobTitle { get; set; } = "";
        public string Status { get; set; } = "";
        public bool IsInternal { get; set; }
        public bool IsJobRecruiter { get; set; }
    }

    /// <summary>
    /// Checks the job, the source and earlier applications, then creates the application.
    /// asReferral: an employee refers someone for an internal opening and needs no recruiting permission.
    /// </summary>
    public async Task<int> StartAsync(NpgsqlTransaction tx, NewApplication form, bool asReferral = false)
    {
        var db = tx.Connection!;
        var job = await db.QuerySingleOrDefaultAsync<JobRow>("""
            SELECT j.company_id, r.department_id, j.job_no, j.job_title, j.status, j.is_internal, EXISTS (SELECT 1 FROM job_recruiter x WHERE x.job_id = j.job_id AND x.user_id = @UserId) AS is_job_recruiter
            FROM job j JOIN requisition r USING (requisition_id) WHERE j.job_id = @JobId FOR SHARE OF j
            """, new { form.JobId, current.UserId }, tx);
        var allowed = job is not null && job.CompanyId == current.CompanyId && (asReferral ? job.IsInternal
            : current.Access.Covers(Permissions.ApplicationsManage, job.CompanyId, job.DepartmentId) || (job.IsJobRecruiter && current.Can(Permissions.JobsRecruit)));
        if (!allowed) throw new BusinessRuleException("Choose a job from the list.", nameof(form.JobId));
        if (job!.Status != "Open") throw new BusinessRuleException("This job is not open, so candidates cannot be added.", nameof(form.JobId));

        // Two people adding the same person wait for each other here, so the checks below see the other's work.
        if (await db.ExecuteAsync("UPDATE candidate_profile SET updated_on = updated_on WHERE candidate_id = @CandidateId AND company_id = @CompanyId", new { form.CandidateId, current.CompanyId }, tx) == 0) throw new RecordNotFoundException();
        var earlier = await db.QuerySingleOrDefaultAsync<(int Id, string Status)?>("SELECT application_id, status FROM application WHERE job_id = @JobId AND candidate_id = @CandidateId", new { form.JobId, form.CandidateId }, tx);
        if (earlier is not null)
            throw new BusinessRuleException(ApplicationStatus.IsClosed(earlier.Value.Status) ? $"This person's earlier application for this job was {ApplicationStatus.Display[earlier.Value.Status].Text.ToLowerInvariant()}. HR can reopen it." : "This person has already applied for this job.", nameof(form.JobId));
        var early = await CheckWaitAsync(tx, form, job.CompanyId, job.DepartmentId);

        var employeeId = await SourceRules.CheckAsync(tx, job.CompanyId, form.SourceId, form.SourceEmployeeId);
        // The person who adds the candidate follows it up when they recruit for the job. Otherwise the only recruiter does, or nobody yet.
        var recruiter = form.RecruiterUserId ?? await db.QuerySingleOrDefaultAsync<int?>("""
            SELECT CASE WHEN bool_or(user_id = @UserId) THEN @UserId WHEN count(*) = 1 THEN min(user_id) END FROM job_recruiter WHERE job_id = @JobId
            """, new { form.JobId, current.UserId }, tx);
        var number = await DocumentNumber.NextAsync(tx, job.CompanyId, DocumentNumber.Application);
        var id = await db.QuerySingleAsync<int>("""
            INSERT INTO application (company_id, application_no, job_id, candidate_id, recruitment_source_id, source_employee_id, recruiter_user_id, created_by_user_id)
            VALUES (@CompanyId, @number, @JobId, @CandidateId, @SourceId, @employeeId, @recruiter, @UserId) RETURNING application_id
            """, new { job.CompanyId, number, form.JobId, form.CandidateId, form.SourceId, employeeId, recruiter, current.UserId }, tx);

        var name = await db.QuerySingleAsync<string>("SELECT full_name FROM candidate WHERE candidate_id = @CandidateId", new { form.CandidateId }, tx);
        await CandidateTimeline.WriteAsync(tx, current.UserId, form.CandidateId, job.CompanyId, id, CandidateTimeline.Stage, asReferral ? $"Referred for {job.JobTitle}" : $"Applied for {job.JobTitle}", form.Note, null, ApplicationStatus.Applied);
        if (early is not null) await CandidateTimeline.WriteAsync(tx, current.UserId, form.CandidateId, job.CompanyId, id, CandidateTimeline.Override, "Early reapplication allowed", early);
        await audit.WriteAsync(tx, AuditActions.Created, Entity, id, $"{number} · {name}", job.CompanyId, new AuditChanges().Add("Job", null, $"{job.JobNo} · {job.JobTitle}").Add("Early reapplication", null, early));
        var recipients = recruiter is { } one ? [one] : (await db.QueryAsync<int>("SELECT user_id FROM job_recruiter WHERE job_id = @JobId", new { form.JobId }, tx)).AsList();
        await notifications.SendAsync(tx, recipients.Where(u => u != current.UserId), Entity, asReferral ? "New referral" : "New application", $"{name} · {job.JobTitle}", $"/Applications/Details/{id}");
        return id;
    }

    /// <summary>After a rejection the person waits before applying to the same company again, unless HR allows it with a reason.</summary>
    private async Task<string?> CheckWaitAsync(NpgsqlTransaction tx, NewApplication form, int companyId, int departmentId)
    {
        if (settings.Value.ReapplyMonths <= 0) return null;
        var until = await tx.Connection!.QuerySingleOrDefaultAsync<DateTime?>("""
            SELECT max(status_on) + make_interval(months => @ReapplyMonths) FROM application WHERE candidate_id = @CandidateId AND company_id = @companyId AND status = 'Rejected'
            """, new { settings.Value.ReapplyMonths, form.CandidateId, companyId }, tx);
        if (until is null || until <= DateTime.UtcNow) return null;
        var day = Shared.Time.IndianTimeZone.FromUtc(until.Value).ToString("dd MMM yyyy");
        if (!current.Access.Covers(Permissions.ApplicationsOverride, companyId, departmentId))
            throw new BusinessRuleException($"This person was rejected recently and can apply again from {day}. An HR Manager or HR Head can allow it earlier.", nameof(form.JobId));
        return TextRules.Clean(form.EarlyReason) ?? throw new BusinessRuleException($"This person was rejected recently and can normally apply again from {day}. Enter a reason to allow it now.", nameof(form.EarlyReason));
    }
}
