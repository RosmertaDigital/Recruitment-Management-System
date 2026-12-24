using Dapper;
using Microsoft.Extensions.Options;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Applications;
using RMS.Libraries.Approvals;
using RMS.Libraries.Audit;
using RMS.Libraries.CandidateDocuments;
using RMS.Libraries.Candidates;
using RMS.Libraries.Compensation;
using RMS.Libraries.Files;
using RMS.Libraries.Joining;
using RMS.Libraries.Notifications;
using RMS.Libraries.Requisitions;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Libraries.Shared.Time;

namespace RMS.Libraries.Offers;

/// <summary>
/// LOI and offer letters from draft to answer. Nothing is released without an approved salary, management's approval of
/// the hire and the authorization of exactly this version. RMS does not send e-mail yet, so HR sends the file and records the answer.
/// </summary>
public sealed class OfferService(DapperRepository database, ApplicationAccess access, ApprovalEngine engine, VacancyService vacancies, FileStore files, AuditService audit, NotificationService notifications,
    IOptions<LetterSettings> letterSettings, IOptions<RecruitmentSettings> settings, CurrentUser current) : IApprovalDocument
{
    public const string Entity = "Letter";
    public string DocumentType => Entity;

    // ---------------------------------------------------------------- reading
    /// <summary>HR with the permission, and whoever was asked to authorize one of the letters.</summary>
    private async Task<ApplicationScope> FindAsync(int id, CancellationToken ct)
    {
        var scope = await access.ReachAsync(id, ct);
        if (scope.CanSeeOffers || await engine.IsApproverAsync(Entity, [.. await database.QueryAsync<int>("SELECT letter_id FROM offer_letter WHERE application_id = @id", new { id }, ct)], ct)) return scope;
        throw new RecordNotFoundException();
    }

    public async Task<OfferPage> PageAsync(int id, CancellationToken ct = default)
    {
        var scope = await FindAsync(id, ct);
        var letters = await database.QueryAsync<LetterRow>("SELECT * FROM offer_letter WHERE application_id = @id ORDER BY letter_id DESC", new { id }, ct);
        var ids = letters.Select(l => l.LetterId).ToArray();
        var versions = (await database.QueryAsync<LetterVersionRow>("""
            SELECT v.*, t.template_name, p.proposed_ctc, p.revision_no, u.full_name AS created_by_name, r.full_name AS released_by_name, a.full_name AS response_by_name
            FROM offer_letter_version v JOIN salary_proposal p USING (proposal_id) JOIN user_master u ON u.user_id = v.created_by_user_id LEFT JOIN letter_template t USING (template_id)
            LEFT JOIN user_master r ON r.user_id = v.released_by_user_id LEFT JOIN user_master a ON a.user_id = v.response_by_user_id WHERE v.letter_id = ANY(@ids) ORDER BY v.version_no DESC
            """, new { ids }, ct)).ToLookup(v => v.LetterId);
        var approvals = (await engine.HistoryAsync(Entity, ids, ct)).ToLookup(r => r.DocumentId);
        foreach (var letter in letters)
        {
            (letter.Versions, letter.Approvals) = ([.. versions[letter.LetterId]], [.. approvals[letter.LetterId]]);
            if (letter.Status == LetterStatus.PendingApproval) letter.TaskId = await engine.MyTaskAsync(Entity, letter.LetterId, ct);
        }
        var terms = await database.QuerySingleOrDefaultAsync<TermsRow>(TermsSql, new { id }, ct) ?? new TermsRow();
        return new OfferPage
        {
            Scope = scope, Letters = letters, Waiting = terms.Waiting, ApprovedCtc = terms.ProposedCtc, JoiningDate = terms.JoiningDate, HasVacancy = scope.VacancyId is not null, Activity = await audit.HistoryAsync(Entity, ids, ct)
        };
    }

    public async Task<(Stream Content, StoredFile File)> OpenAsync(int id, Guid fileId, CancellationToken ct = default)
    {
        await FindAsync(id, ct);
        var file = await database.QuerySingleOrDefaultAsync<StoredFile>("SELECT f.* FROM stored_file f WHERE f.file_id = @fileId AND EXISTS (SELECT 1 FROM offer_letter_version v WHERE v.application_id = @id AND (v.file_id = f.file_id OR v.signed_file_id = f.file_id))", new { id, fileId }, ct)
            ?? throw new RecordNotFoundException();
        return (files.Open(fileId), file);
    }

    // ---------------------------------------------------------------- what a letter rests on
    private sealed class TermsRow
    {
        public int? ProposalId { get; set; }
        public decimal? ProposedCtc { get; set; }
        public DateOnly? JoiningDate { get; set; }
        public bool HasPending { get; set; }
        public string? Hiring { get; set; }

        public string? Waiting => HasPending ? "A salary proposal is waiting for approval." : ProposalId is null ? "The salary is not approved yet." : Hiring switch
        {
            ProposalStatus.Approved => null, ProposalStatus.Pending => "Management has not decided about the hire yet.", _ => "The hire has to be approved by management."
        };
    }

    private const string TermsSql = """
        SELECT p.proposal_id, p.proposed_ctc, p.joining_date, EXISTS (SELECT 1 FROM salary_proposal x WHERE x.application_id = a.application_id AND x.status = 'Pending') AS has_pending,
               (SELECT h.status FROM hiring_approval h WHERE h.application_id = a.application_id AND h.status IN ('Pending', 'Approved')) AS hiring
        FROM application a LEFT JOIN salary_proposal p ON p.application_id = a.application_id AND p.status = 'Approved' WHERE a.application_id = @id
        """;

    private static async Task<TermsRow> DemandTermsAsync(NpgsqlTransaction tx, int id)
    {
        var terms = await tx.Connection!.QuerySingleAsync<TermsRow>(TermsSql, new { id }, tx);
        return terms.Waiting is { } waiting ? throw new BusinessRuleException(waiting) : terms;
    }

    /// <summary>The version that goes out must state the salary that is approved now.</summary>
    private static async Task DemandCurrentAsync(NpgsqlTransaction tx, LockedLetter letter)
    {
        var terms = await DemandTermsAsync(tx, letter.ApplicationId);
        if (letter.ProposalId != terms.ProposalId) throw new BusinessRuleException("The salary was revised after this version was prepared. Prepare a new version.");
        if (letter.ValidUntil < IndianTimeZone.Today) throw new BusinessRuleException($"The answer was expected by {letter.ValidUntil:dd MMM yyyy}, which has passed. Prepare a new version.");
        if (letter.JoiningDate < IndianTimeZone.Today) throw new BusinessRuleException($"The joining date {letter.JoiningDate:dd MMM yyyy} has passed. Revise the salary proposal with a new date, then prepare a new version.");
    }

    private async Task<ApplicationScope> LockAsync(NpgsqlTransaction tx, int id)
    {
        var scope = await access.ReachAsync(tx, id);
        if (!scope.CanSeeOffers) throw new RecordNotFoundException();
        if (!scope.CanManageOffers) throw new ForbiddenException();
        ApplicationAccess.DemandSelected(scope);
        return scope;
    }

    private sealed class LockedLetter
    {
        public int LetterId { get; set; }
        public int ApplicationId { get; set; }
        public string LetterType { get; set; } = "";
        public string LetterNo { get; set; } = "";
        public string Status { get; set; } = "";
        public int VersionNo { get; set; }
        public int RowVersion { get; set; }
        public int ProposalId { get; set; }
        public string Source { get; set; } = "";
        public DateOnly JoiningDate { get; set; }
        public DateOnly ValidUntil { get; set; }
        public DateTime? ReleasedOn { get; set; }
        public int CreatedByUserId { get; set; }
        public string TypeName => LetterTypes.Names[LetterType];
    }

    private static async Task<LockedLetter> LetterAsync(NpgsqlTransaction tx, int applicationId, int letterId, int? rowVersion)
    {
        var letter = await tx.Connection!.QuerySingleOrDefaultAsync<LockedLetter>("""
            SELECT o.letter_id, o.application_id, o.letter_type, o.letter_no, o.status, o.version_no, o.row_version, v.proposal_id, v.source, v.joining_date, v.valid_until, v.released_on, v.created_by_user_id
            FROM offer_letter o JOIN offer_letter_version v USING (letter_id, version_no) WHERE o.letter_id = @letterId AND o.application_id = @applicationId FOR UPDATE OF o
            """, new { letterId, applicationId }, tx) ?? throw new RecordNotFoundException();
        return rowVersion is null || letter.RowVersion == rowVersion ? letter : throw new StaleRecordException();
    }

    private static string Text(string status) => LetterStatus.Display[status].Text;

    private async Task MoveAsync(NpgsqlTransaction tx, ApplicationScope scope, LockedLetter letter, string to, string title, string? reason = null, string? actor = null)
    {
        await tx.Connection!.ExecuteAsync("UPDATE offer_letter SET status = @to, status_on = now(), status_reason = @reason, updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1 WHERE letter_id = @LetterId",
            new { letter.LetterId, to, reason, UserId = actor is null ? current.UserId : (int?)null }, tx);
        await audit.WriteAsync(tx, AuditActions.StatusChanged, Entity, letter.LetterId, $"{letter.LetterNo} · {scope.FullName}", scope.CompanyId, new AuditChanges().Add("Status", Text(letter.Status), Text(to)).Add("Reason", null, reason), actorName: actor);
        await CandidateTimeline.WriteAsync(tx, actor is null ? current.UserId : 0, scope.CandidateId, scope.CompanyId, scope.ApplicationId, CandidateTimeline.Offer, $"{letter.TypeName} {title}");
        letter.Status = to;
    }

    // ---------------------------------------------------------------- preparing
    public async Task<LetterForm> FormAsync(int id, int letterId, CancellationToken ct = default)
    {
        var page = await PageAsync(id, ct);
        if (!page.Scope.CanManageOffers) throw new ForbiddenException();
        ApplicationAccess.DemandSelected(page.Scope);
        if (page.Waiting is { } waiting) throw new BusinessRuleException(waiting);
        var validUntil = IndianTimeZone.Today.AddDays(settings.Value.LetterValidDays);
        if (letterId == 0)
            return new LetterForm { ApplicationId = id, ValidUntil = validUntil, LetterType = page.NextType ?? throw new BusinessRuleException("The next letter cannot be prepared yet. The offer letter follows after the candidate accepts the LOI.") };
        var letter = page.Letters.FirstOrDefault(l => l.LetterId == letterId) ?? throw new RecordNotFoundException();
        if (!LetterStatus.CanRevise(letter.Status)) throw new BusinessRuleException($"A letter that is {Text(letter.Status).ToLowerInvariant()} cannot be changed.");
        return new LetterForm { ApplicationId = id, LetterId = letterId, RowVersion = letter.RowVersion, LetterType = letter.LetterType, Source = letter.Current.Source, ValidUntil = validUntil };
    }

    /// <summary>Active templates of the application's company, its own first.</summary>
    public async Task<List<SelectOption>> TemplatesAsync(int id, string letterType, CancellationToken ct = default)
    {
        var scope = await FindAsync(id, ct);
        return await database.QueryAsync<SelectOption>("SELECT template_id AS id, template_name AS name FROM letter_template WHERE is_active AND letter_type = @letterType AND (company_id IS NULL OR company_id = @CompanyId) ORDER BY company_id NULLS LAST, lower(template_name)", new { letterType, scope.CompanyId }, ct);
    }

    /// <summary>A new letter, or a new version of one. Either way it is a draft that needs authorization.</summary>
    public Task PrepareAsync(LetterForm form, UploadedFile? upload)
    {
        if (form.Source is not ("Generated" or "Uploaded")) throw new BusinessRuleException("Choose how the letter is made.", nameof(form.Source));
        if (form.ValidUntil is not { } validUntil || validUntil < IndianTimeZone.Today) throw new BusinessRuleException("The last day for the answer cannot be in the past.", nameof(form.ValidUntil));
        if (form.Source == "Uploaded" && upload is null) throw new BusinessRuleException("Choose the PDF file.", "File");
        var note = TextRules.Clean(form.ChangeNote);
        if (form.LetterId != 0 && note is null) throw new BusinessRuleException("Write what changed.", nameof(form.ChangeNote));
        return files.KeepAsync(added => DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
        {
            var db = tx.Connection!;
            var scope = await LockAsync(tx, form.ApplicationId);
            var terms = await DemandTermsAsync(tx, scope.ApplicationId);
            if (validUntil > terms.JoiningDate) throw new BusinessRuleException($"The answer is needed before the joining date, {terms.JoiningDate:dd MMM yyyy}.", nameof(form.ValidUntil));

            var (letterId, letterNo, version, type) = (0, "", 1, form.LetterType);
            if (form.LetterId == 0)
            {
                if (!LetterTypes.Names.ContainsKey(type)) throw new BusinessRuleException("Choose the letter.");
                // Confirmed (P-08): every candidate gets an LOI first.
                if (type == LetterTypes.Offer && !await db.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM offer_letter WHERE application_id = @ApplicationId AND letter_type = 'LOI' AND status = 'Accepted')", new { scope.ApplicationId }, tx))
                    throw new BusinessRuleException("The offer letter follows after the candidate accepted the LOI.");
                letterNo = await DocumentNumber.NextAsync(tx, scope.CompanyId, type == LetterTypes.Loi ? DocumentNumber.LetterOfIntent : DocumentNumber.OfferLetter);
                letterId = await db.QuerySingleAsync<int>("INSERT INTO offer_letter (company_id, application_id, letter_type, letter_no, created_by_user_id) VALUES (@CompanyId, @ApplicationId, @type, @letterNo, @UserId) RETURNING letter_id",
                    new { scope.CompanyId, scope.ApplicationId, type, letterNo, current.UserId }, tx);
            }
            else
            {
                var letter = await LetterAsync(tx, scope.ApplicationId, form.LetterId, form.RowVersion);
                if (!LetterStatus.CanRevise(letter.Status)) throw new BusinessRuleException($"A letter that is {Text(letter.Status).ToLowerInvariant()} cannot be changed.");
                (letterId, letterNo, version, type) = (letter.LetterId, letter.LetterNo, letter.VersionNo + 1, letter.LetterType);
                await db.ExecuteAsync("UPDATE offer_letter SET status = 'Draft', status_on = now(), status_reason = NULL, version_no = @version, updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1 WHERE letter_id = @letterId", new { letterId, version, current.UserId }, tx);
            }

            var fileId = form.Source == "Uploaded" ? await files.SaveAsync(tx, scope.CompanyId, upload!, FileKind.Pdf) : await GenerateAsync(tx, scope, form.TemplateId, type, letterNo, version, terms.ProposalId!.Value, validUntil);
            added.Add(fileId);
            await db.ExecuteAsync("""
                INSERT INTO offer_letter_version (letter_id, version_no, company_id, application_id, proposal_id, source, template_id, file_id, joining_date, valid_until, change_note, created_by_user_id)
                VALUES (@letterId, @version, @CompanyId, @ApplicationId, @ProposalId, @Source, @TemplateId, @fileId, @JoiningDate, @validUntil, @note, @UserId)
                """, new { letterId, version, scope.CompanyId, scope.ApplicationId, terms.ProposalId, form.Source, TemplateId = form.Source == "Generated" ? form.TemplateId : null, fileId, terms.JoiningDate, validUntil, note, current.UserId }, tx);
            await audit.WriteAsync(tx, version == 1 ? AuditActions.Created : AuditActions.Updated, Entity, letterId, $"{letterNo} · {scope.FullName}", scope.CompanyId,
                new AuditChanges().Add("Version", version == 1 ? null : version - 1, version).Add("Made from", null, form.Source == "Generated" ? "Template" : "Uploaded file").Add("Note", null, note));
            await CandidateTimeline.WriteAsync(tx, current.UserId, scope.CandidateId, scope.CompanyId, scope.ApplicationId, CandidateTimeline.Offer, $"{LetterTypes.Names[type]} {(version == 1 ? "prepared" : $"changed, version {version}")}");
            return true;
        })));
    }

    private async Task<Guid> GenerateAsync(NpgsqlTransaction tx, ApplicationScope scope, int? templateId, string type, string letterNo, int version, int proposalId, DateOnly validUntil)
    {
        var db = tx.Connection!;
        var template = await db.QuerySingleOrDefaultAsync<LetterTemplateForm>("SELECT * FROM letter_template WHERE template_id = @templateId AND letter_type = @type AND is_active AND (company_id IS NULL OR company_id = @CompanyId)", new { templateId, type, scope.CompanyId }, tx)
            ?? throw new BusinessRuleException("Choose a template.", nameof(LetterForm.TemplateId));
        var data = await db.QuerySingleAsync<LetterData>("""
            SELECT m.company_code, m.company_name, c.full_name AS candidate_name, g.designation_name, d.department_name, l.location_name, t.employment_type_name, coalesce(w.employee_name, q.employee_name) AS manager_name,
                   p.proposed_ctc, p.buyout_days, p.buyout_amount, p.joining_date
            FROM salary_proposal p JOIN application a USING (application_id) JOIN candidate c USING (candidate_id) JOIN company_master m ON m.company_id = a.company_id JOIN job j USING (job_id) JOIN requisition r USING (requisition_id)
            JOIN designation_master g ON g.designation_id = r.designation_id JOIN department_master d ON d.department_id = r.department_id JOIN employee_master q ON q.employee_id = r.requester_employee_id
            LEFT JOIN employee_master w ON w.employee_id = r.position_manager_id LEFT JOIN location_master l ON l.location_id = r.location_id LEFT JOIN employment_type_master t ON t.employment_type_id = r.employment_type_id
            WHERE p.proposal_id = @proposalId
            """, new { proposalId }, tx);
        data.Lines = (await db.QueryAsync<SalaryLine>("SELECT * FROM salary_proposal_line WHERE proposal_id = @proposalId ORDER BY line_no", new { proposalId }, tx)).AsList();
        (data.LetterNo, data.LetterDate, data.ValidUntil) = (letterNo, IndianTimeZone.Today, validUntil);
        return await files.SaveOwnAsync(tx, scope.CompanyId, $"{letterNo} v{version}.pdf", LetterPdf.Create(template.Body!, data, template.SignatoryName!, template.SignatoryTitle!, letterSettings.Value.LogoFolder));
    }

    // ---------------------------------------------------------------- authorization and release
    public Task SubmitAsync(LetterActionForm form) => ActAsync(form, async (tx, scope, letter) =>
    {
        if (letter.Status != LetterStatus.Draft) throw new BusinessRuleException("Only a draft can be sent for approval.");
        await DemandCurrentAsync(tx, letter);
        await MoveAsync(tx, scope, letter, LetterStatus.PendingApproval, "sent for approval");
        var facts = await SalaryService.ApprovalFactsAsync(tx, scope, letter.ProposalId);
        (facts["letter_type"], facts["source"]) = (letter.LetterType, letter.Source);
        await engine.SubmitAsync(tx, new ApprovalSubmission(ApprovalWorkflowTypes.Letter, Entity, letter.LetterId, $"{letter.TypeName} {letter.LetterNo} for {scope.FullName}", Url(scope.ApplicationId), scope.CompanyId, scope.DepartmentId, scope.RequesterEmployeeId, facts));
    });

    public Task ReleaseAsync(LetterActionForm form) => ActAsync(form, async (tx, scope, letter) =>
    {
        if (letter.Status != LetterStatus.Approved) throw new BusinessRuleException("Only an approved letter can be released.");
        await DemandCurrentAsync(tx, letter);
        await tx.Connection!.ExecuteAsync("UPDATE offer_letter_version SET released_on = now(), released_by_user_id = @UserId WHERE letter_id = @LetterId AND version_no = @VersionNo", new { letter.LetterId, letter.VersionNo, current.UserId }, tx);
        await MoveAsync(tx, scope, letter, LetterStatus.Released, "released");
        await TellAsync(tx, scope, await ApplicationAccess.RecruitersAsync(tx, scope), $"{letter.TypeName} released", $"{scope.FullName} for {scope.JobTitle}. An answer is expected by {letter.ValidUntil:dd MMM yyyy}.", scope.Url);
    });

    private Task ActAsync(LetterActionForm form, Func<NpgsqlTransaction, ApplicationScope, LockedLetter, Task> act) => DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
    {
        var scope = await LockAsync(tx, form.ApplicationId);
        await act(tx, scope, await LetterAsync(tx, scope.ApplicationId, form.LetterId, form.RowVersion));
        return true;
    }));

    private Task TellAsync(NpgsqlTransaction tx, ApplicationScope scope, IEnumerable<int> users, string title, string message, string? url = null) =>
        notifications.SendAsync(tx, users.Distinct().Where(u => u != current.UserId), "Offer", title, message.Length > 500 ? message[..497] + "..." : message, url ?? Url(scope.ApplicationId));

    // ---------------------------------------------------------------- the answer
    public Task AnswerAsync(LetterAnswerForm form, UploadedFile? signed)
    {
        if (form.Response is not (LetterStatus.Accepted or LetterStatus.Declined or LetterStatus.Negotiation)) throw new BusinessRuleException("Choose the answer.", nameof(form.Response));
        var note = TextRules.Multiline(form.Note);
        if (form.Response != LetterStatus.Accepted && note is null) throw new BusinessRuleException("Write what the candidate said.", nameof(form.Note));
        return files.KeepAsync(added => DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
        {
            var db = tx.Connection!;
            var scope = await LockAsync(tx, form.ApplicationId);
            var letter = await LetterAsync(tx, scope.ApplicationId, form.LetterId, form.RowVersion);
            if (!LetterStatus.CanAnswer(letter.Status)) throw new BusinessRuleException("Only a released letter can be answered.");
            var released = DateOnly.FromDateTime(IndianTimeZone.FromUtc(letter.ReleasedOn!.Value));
            if (form.RespondedOn is not { } on || on < released || on > IndianTimeZone.Today) throw new BusinessRuleException($"Enter a date from {released:dd MMM yyyy} to today.", nameof(form.RespondedOn));
            if (form.Response == LetterStatus.Accepted && on > letter.ValidUntil) throw new BusinessRuleException($"The letter was valid until {letter.ValidUntil:dd MMM yyyy}. Prepare a new version to extend it.", nameof(form.RespondedOn));

            Guid? signedId = null;
            if (signed is not null && form.Response == LetterStatus.Accepted)
            {
                signedId = await files.SaveAsync(tx, scope.CompanyId, signed, FileKind.Scan);
                added.Add(signedId.Value);
            }
            await db.ExecuteAsync("UPDATE offer_letter_version SET response = @Response, responded_on = @on, response_note = @note, response_by_user_id = @UserId, signed_file_id = @signedId WHERE letter_id = @LetterId AND version_no = @VersionNo",
                new { letter.LetterId, letter.VersionNo, form.Response, on, note, signedId, current.UserId }, tx);
            await MoveAsync(tx, scope, letter, form.Response, form.Response switch { LetterStatus.Accepted => "accepted by the candidate", LetterStatus.Declined => "declined by the candidate", _ => "under negotiation" });
            switch (form.Response)
            {
                case LetterStatus.Accepted:
                    if (scope.VacancyId is null) // Confirmed (P-06): on acceptance, not on release. The LOI is the first acceptance.
                    {
                        var vacancyId = await vacancies.ReserveAsync(tx, scope.RequisitionId);
                        await db.ExecuteAsync("UPDATE application SET vacancy_id = @vacancyId WHERE application_id = @ApplicationId", new { scope.ApplicationId, vacancyId }, tx);
                    }
                    if (letter.LetterType == LetterTypes.Loi) await DocumentService.AskAsync(tx, scope, "PreJoining", current.UserId);
                    else await JoiningService.StartAsync(tx, scope, letter.LetterId, letter.JoiningDate, current.UserId);
                    break;
                case LetterStatus.Declined:
                    await FreeVacancyAsync(tx, vacancies, scope);
                    break;
                default:
                    await SalaryService.NegotiateAsync(tx, scope, form.AskedCtc, note!, current.UserId);
                    break;
            }
            var people = await ApplicationAccess.RecruitersAsync(tx, scope);
            people.AddRange(await ApplicationAccess.HiringManagersAsync(tx, scope));
            var what = form.Response switch { LetterStatus.Accepted => "accepted", LetterStatus.Declined => "declined", _ => "wants to negotiate" };
            await TellAsync(tx, scope, people, $"{letter.TypeName}: {Text(form.Response).ToLowerInvariant()}", $"{scope.FullName} {what} the {(letter.LetterType == LetterTypes.Loi ? "LOI" : "offer letter")} for {scope.JobTitle}.", scope.Url);
            return true;
        })));
    }

    private static async Task FreeVacancyAsync(NpgsqlTransaction tx, VacancyService vacancies, ApplicationScope scope)
    {
        if (scope.VacancyId is not { } vacancyId) return;
        await tx.Connection!.ExecuteAsync("UPDATE application SET vacancy_id = NULL WHERE application_id = @ApplicationId", new { scope.ApplicationId }, tx);
        await vacancies.ReleaseAsync(tx, vacancyId);
        scope.VacancyId = null;
    }

    // ---------------------------------------------------------------- withdrawal and expiry
    public Task WithdrawAsync(LetterActionForm form)
    {
        var reason = TextRules.Clean(form.Reason) ?? throw new BusinessRuleException("Enter the reason.", nameof(form.Reason));
        return ActAsync(form, async (tx, scope, letter) =>
        {
            if (!LetterStatus.IsLive(letter.Status)) throw new BusinessRuleException("This letter has already ended.");
            if (letter.LetterType == LetterTypes.Loi && await tx.Connection!.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM offer_letter WHERE application_id = @ApplicationId AND letter_type = 'Offer' AND status NOT IN ('Declined', 'Withdrawn'))", new { scope.ApplicationId }, tx))
                throw new BusinessRuleException("Withdraw the offer letter first.");
            var wasReleased = letter.ReleasedOn is not null;
            await WithdrawAsync(tx, scope, letter, reason);
            // An accepted LOI still holds the position when only the offer letter is withdrawn.
            if (letter.LetterType == LetterTypes.Loi) await FreeVacancyAsync(tx, vacancies, scope);
            if (wasReleased) await TellAsync(tx, scope, await ApplicationAccess.RecruitersAsync(tx, scope), $"{letter.TypeName} withdrawn", $"{scope.FullName} for {scope.JobTitle}. Tell the candidate.", scope.Url);
        });
    }

    private async Task WithdrawAsync(NpgsqlTransaction tx, ApplicationScope scope, LockedLetter letter, string reason)
    {
        if (letter.Status == LetterStatus.PendingApproval) await ApprovalEngine.CancelAsync(tx, Entity, letter.LetterId);
        if (letter.LetterType == LetterTypes.Offer) await JoiningService.EndAsync(tx, scope.ApplicationId, reason.Length > 500 ? reason[..500] : reason, current.UserId);
        await MoveAsync(tx, scope, letter, LetterStatus.Withdrawn, "withdrawn", reason.Length > 500 ? reason[..500] : reason);
    }

    /// <summary>The candidate is no longer selected: every letter ends and the position is free again.</summary>
    internal async Task StopAsync(NpgsqlTransaction tx, ApplicationScope scope, string reason)
    {
        var live = (await tx.Connection!.QueryAsync<int>("SELECT letter_id FROM offer_letter WHERE application_id = @ApplicationId AND status NOT IN ('Declined', 'Withdrawn') ORDER BY letter_id", new { scope.ApplicationId }, tx)).AsList();
        foreach (var letterId in live) await WithdrawAsync(tx, scope, await LetterAsync(tx, scope.ApplicationId, letterId, null), reason);
        await FreeVacancyAsync(tx, vacancies, scope);
    }

    /// <summary>Released letters without an answer in time. Called by the reminder service, which runs without a user.</summary>
    internal static async Task<int> ExpireAsync(NpgsqlTransaction tx, NotificationService notifications)
    {
        var db = tx.Connection!;
        // SKIP LOCKED: an answer is being recorded this moment.
        var expired = (await db.QueryAsync<(int LetterId, string LetterNo, string Type, int ApplicationId, int CompanyId, int CandidateId, string FullName, int UserId)>("""
            WITH due AS (SELECT o.letter_id, v.released_by_user_id FROM offer_letter o JOIN offer_letter_version v USING (letter_id, version_no) WHERE o.status = 'Released' AND v.valid_until < @Today FOR UPDATE OF o SKIP LOCKED),
                 done AS (UPDATE offer_letter o SET status = 'Expired', status_on = now(), updated_on = now(), updated_by_user_id = NULL, row_version = o.row_version + 1 FROM due WHERE o.letter_id = due.letter_id
                          RETURNING o.letter_id, o.letter_no, o.letter_type, o.application_id, o.company_id, due.released_by_user_id)
            SELECT d.letter_id, d.letter_no, d.letter_type, d.application_id, d.company_id, a.candidate_id, c.full_name, d.released_by_user_id FROM done d JOIN application a USING (application_id) JOIN candidate c USING (candidate_id) ORDER BY d.letter_id
            """, new { IndianTimeZone.Today }, tx)).AsList();
        foreach (var letter in expired)
        {
            var name = LetterTypes.Names[letter.Type];
            await db.ExecuteAsync("""INSERT INTO audit_log (user_name, company_id, action, entity_type, entity_id, entity_name, changes) VALUES ('System', @CompanyId, @Action, @Entity, @Id, @Name, '[{"field":"Status","from":"Released","to":"Expired"}]'::jsonb)""",
                new { letter.CompanyId, Action = AuditActions.StatusChanged, Entity, Id = letter.LetterId.ToString(), Name = $"{letter.LetterNo} · {letter.FullName}" }, tx);
            await CandidateTimeline.WriteAsync(tx, 0, letter.CandidateId, letter.CompanyId, letter.ApplicationId, CandidateTimeline.Offer, $"{name} expired without an answer");
            await notifications.SendAsync(tx, [letter.UserId], "Offer", $"{name} expired", $"{letter.FullName} did not answer {letter.LetterNo} in time. Record the answer, extend it with a new version, or withdraw it.", Url(letter.ApplicationId));
        }
        return expired.Count;
    }

    // ---------------------------------------------------------------- called by the approval engine
    Task IApprovalDocument.LockAsync(NpgsqlTransaction tx, int documentId) =>
        tx.Connection!.ExecuteAsync("SELECT 1 FROM application WHERE application_id = (SELECT application_id FROM offer_letter WHERE letter_id = @documentId) FOR UPDATE", new { documentId }, tx);

    async Task IApprovalDocument.CompleteAsync(NpgsqlTransaction tx, ApprovalOutcome outcome)
    {
        var id = await tx.Connection!.QuerySingleAsync<int>("SELECT application_id FROM offer_letter WHERE letter_id = @DocumentId", new { outcome.DocumentId }, tx);
        var scope = await access.ReachAsync(tx, id);
        var letter = await LetterAsync(tx, id, outcome.DocumentId, null);
        var by = letter.CreatedByUserId;
        // Sent back: the same version may be corrected with a new one. Rejected: this letter ends.
        var (to, title, text) = outcome.Status switch
        {
            "Approved" => (LetterStatus.Approved, "approved", "can be released now."), "Rejected" => (LetterStatus.Withdrawn, "not authorized", $"was rejected by {outcome.DecidedBy}: {outcome.Comments}"),
            _ => (LetterStatus.Draft, "sent back", $"was sent back by {outcome.DecidedBy}: {outcome.Comments}")
        };
        var reason = outcome.Status == "Approved" ? null : $"{outcome.DecidedBy}: {outcome.Comments}";
        await MoveAsync(tx, scope, letter, to, title, reason is { Length: > 500 } ? reason[..500] : reason);
        await TellAsync(tx, scope, [by], $"{letter.TypeName} {title}", $"{letter.LetterNo} for {scope.FullName} {text}");
    }

    private static string Url(int applicationId) => $"/Offers/Details/{applicationId}";
}
