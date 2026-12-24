using System.ComponentModel.DataAnnotations;
using Dapper;
using RMS.Dapper;
using RMS.Libraries.Applications;
using RMS.Libraries.Files;
using RMS.Libraries.Notifications;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Libraries.Shared.Time;

namespace RMS.Libraries.Candidates;

public sealed class ReferralForm : IValidatableObject
{
    public int JobId { get; set; }
    [Display(Name = "Full name"), Required(ErrorMessage = "Enter the full name."), StringLength(150)] public string? FullName { get; set; }
    [Display(Name = "Email"), StringLength(254), EmailAddress(ErrorMessage = "Enter a valid email address.")] public string? Email { get; set; }
    [Display(Name = "Mobile number"), StringLength(20)] public string? Mobile { get; set; }
    [Display(Name = "Current company"), StringLength(150)] public string? CurrentCompany { get; set; }
    [Display(Name = "Current designation"), StringLength(150)] public string? CurrentDesignation { get; set; }
    [Display(Name = "Total experience (years)"), Range(0, 60, ErrorMessage = "Enter 0 to 60 years.")] public decimal? TotalExperience { get; set; }
    [Display(Name = "Why do you recommend them?"), StringLength(1000)] public string? Note { get; set; }
    [Display(Name = "They agreed that I share their details for this opening")] public bool HasAgreed { get; set; }

    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (!HasAgreed) yield return new ValidationResult("Ask the person first, then confirm it here.", [nameof(HasAgreed)]);
    }
}

public sealed class ReferralRow
{
    public string FullName { get; set; } = "";
    public string JobTitle { get; set; } = "";
    public string JobNo { get; set; } = "";
    public DateTime AppliedOn { get; set; }
    public string Status { get; set; } = "";

    /// <summary>An employee learns the outcome, not the stage, the reason or anybody's opinion.</summary>
    public (string Text, string Kind) Display => Status switch { "Selected" => ("Selected", "success"), "Rejected" or "Withdrawn" => ("Not taken forward", "neutral"), _ => ("In review", "warning") };
}

/// <summary>Employees recommend people for internal openings. They need no recruiting permission and see only their own referrals.</summary>
public sealed class ReferralService(DapperRepository database, FileStore files, CandidateService candidates, ApplicationStarter starter, NotificationService notifications, CurrentUser current)
{
    private async Task<int> DemandEmployeeAsync(CancellationToken ct = default)
    {
        if (current.EmployeeId is { } id && await database.QuerySingleOrDefaultAsync<bool>("SELECT EXISTS (SELECT 1 FROM employee_master WHERE employee_id = @id AND company_id = @CompanyId AND is_active)", new { id, current.CompanyId }, ct)) return id;
        throw new ForbiddenException("Only employees of this company can refer someone.");
    }

    public async Task<string> OpeningAsync(int jobId, CancellationToken ct = default)
    {
        await DemandEmployeeAsync(ct);
        return await database.QuerySingleOrDefaultAsync<string?>("SELECT job_title || ' (' || job_no || ')' FROM job WHERE job_id = @jobId AND company_id = @CompanyId AND is_internal AND status = 'Open'", new { jobId, current.CompanyId }, ct) ?? throw new RecordNotFoundException();
    }

    public async Task<List<ReferralRow>> MineAsync(CancellationToken ct = default) => current.EmployeeId is null || current.Company is null ? [] : await database.QueryAsync<ReferralRow>("""
        SELECT c.full_name, j.job_title, j.job_no, a.applied_on, a.status FROM application a JOIN candidate c USING (candidate_id) JOIN job j USING (job_id) JOIN recruitment_source_master s ON s.recruitment_source_id = a.recruitment_source_id
        WHERE a.source_employee_id = @EmployeeId AND a.company_id = @CompanyId AND s.recruitment_source_code = 'REFERRAL' ORDER BY a.application_id DESC LIMIT 100
        """, new { current.EmployeeId, current.CompanyId }, ct);

    /// <summary>
    /// The employee gets the same answer whether or not the person is already known, because an
    /// application is confidential. The recruiters are told in both cases.
    /// </summary>
    public async Task ReferAsync(ReferralForm form, UploadedFile? resume)
    {
        var employeeId = await DemandEmployeeAsync();
        var opening = await OpeningAsync(form.JobId);
        Guid? added = null;
        try
        {
            await DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
            {
                var db = tx.Connection!;
                var sourceId = await db.QuerySingleOrDefaultAsync<int?>("SELECT recruitment_source_id FROM recruitment_source_master WHERE recruitment_source_code = 'REFERRAL' AND is_active AND (company_id IS NULL OR company_id = @CompanyId) ORDER BY company_id NULLS LAST LIMIT 1", new { current.CompanyId }, tx)
                    ?? throw new BusinessRuleException("Referrals are switched off at the moment. Contact HR.");
                var (_, emailKey, _, mobileKey) = ContactRules.Check(form.Email, form.Mobile);
                var known = (await candidates.FindMatchesAsync(tx, emailKey, mobileKey)).FirstOrDefault(m => m.IsHere);
                var id = known?.CandidateId ?? (await candidates.RegisterAsync(tx, new CandidateForm
                {
                    FullName = form.FullName, Email = form.Email, Mobile = form.Mobile, CurrentCompany = form.CurrentCompany, CurrentDesignation = form.CurrentDesignation, TotalExperience = form.TotalExperience,
                    SourceId = sourceId, SourceEmployeeId = employeeId, ConsentMethod = "Referrer", ConsentDate = IndianTimeZone.Today, DuplicateChoice = "Use"
                })).CandidateId;
                // Somebody else's upload never replaces the resume the recruiters work with.
                if (resume is not null && !await db.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM candidate_resume WHERE candidate_id = @id AND company_id = @CompanyId)", new { id, current.CompanyId }, tx))
                    added = await candidates.AddResumeAsync(tx, id, resume);
                try { await starter.StartAsync(tx, new NewApplication(form.JobId, id, sourceId, employeeId, Note: TextRules.Multiline(form.Note)), asReferral: true); }
                catch (BusinessRuleException ex) when (known is not null)
                {
                    var recruiters = await db.QueryAsync<int>("SELECT user_id FROM job_recruiter WHERE job_id = @JobId", new { form.JobId }, tx);
                    await notifications.SendAsync(tx, recruiters, ApplicationStarter.Entity, "Referral for a known candidate", $"{current.FullName} referred {known.FullName} for {opening}. {ex.Message}", $"/Candidates/Details/{id}");
                }
                return true;
            }));
        }
        catch
        {
            files.Delete(added);
            throw;
        }
    }
}
