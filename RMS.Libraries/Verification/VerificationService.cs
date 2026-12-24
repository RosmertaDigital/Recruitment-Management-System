using Dapper;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Applications;
using RMS.Libraries.Audit;
using RMS.Libraries.CandidateDocuments;
using RMS.Libraries.Candidates;
using RMS.Libraries.Files;
using RMS.Libraries.Notifications;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;

namespace RMS.Libraries.Verification;

/// <summary>
/// Background verification and reference checks. Confirmed (P-07): the result is shown to the people with access and
/// stops nothing. What was found never appears in the timeline, the audit log or a notification to anybody else.
/// </summary>
public sealed class VerificationService(DapperRepository database, ApplicationAccess access, DocumentService documents, FileStore files, AuditService audit, NotificationService notifications, CurrentUser current)
{
    public const string Entity = "Background verification";

    // ---------------------------------------------------------------- reading
    private async Task<ApplicationScope> FindAsync(int id, CancellationToken ct)
    {
        var scope = await access.ReachAsync(id, ct);
        return scope.CanSeeBgv ? scope : throw new RecordNotFoundException();
    }

    private async Task<ApplicationScope> LockAsync(NpgsqlTransaction tx, int id, bool accept = false)
    {
        var scope = await access.ReachAsync(tx, id);
        if (!scope.CanSeeBgv) throw new RecordNotFoundException();
        if (accept ? !scope.CanAcceptBgv : !scope.CanManageBgv) throw new ForbiddenException();
        ApplicationAccess.DemandSelectedOrJoined(scope);
        return scope;
    }

    public async Task<VerificationPage> PageAsync(int id, CancellationToken ct = default)
    {
        var scope = await FindAsync(id, ct);
        var check = await database.QuerySingleOrDefaultAsync<BackgroundCheckRow>("SELECT b.*, u.full_name AS created_by_name FROM background_check b JOIN user_master u ON u.user_id = b.created_by_user_id WHERE b.application_id = @id", new { id }, ct);
        if (check is not null)
        {
            check.Items = await database.QueryAsync<CheckItemRow>("SELECT i.*, m.verification_check_name AS check_name FROM background_check_item i JOIN verification_check_master m USING (verification_check_id) WHERE i.background_check_id = @BackgroundCheckId ORDER BY i.item_id", new { check.BackgroundCheckId }, ct);
            var findings = (await database.QueryAsync<FindingRow>("""
                SELECT f.*, s.file_name, u.full_name AS created_by_name FROM background_check_finding f JOIN user_master u ON u.user_id = f.created_by_user_id LEFT JOIN stored_file s USING (file_id) WHERE f.item_id = ANY(@Ids) ORDER BY f.finding_id DESC
                """, new { Ids = check.Items.Select(i => i.ItemId).ToArray() }, ct)).ToLookup(f => f.ItemId);
            foreach (var item in check.Items) item.Findings = [.. findings[item.ItemId]];
            check.Decisions = await database.QueryAsync<DecisionRow>("SELECT d.*, u.full_name AS created_by_name FROM background_check_decision d JOIN user_master u ON u.user_id = d.created_by_user_id WHERE d.background_check_id = @BackgroundCheckId ORDER BY d.decision_id DESC", new { check.BackgroundCheckId }, ct);
        }
        return new VerificationPage
        {
            Scope = scope, Check = check, Documents = [.. (await documents.DocumentsAsync(scope, ct)).Where(d => d.CanOpen && d.Current is not null)],
            References = await database.QueryAsync<ReferenceRow>("SELECT r.*, u.full_name AS checked_by_name FROM reference_check r LEFT JOIN user_master u ON u.user_id = r.checked_by_user_id WHERE r.application_id = @id ORDER BY r.reference_check_id", new { id }, ct)
        };
    }

    public async Task<(Stream Content, StoredFile File)> OpenFileAsync(int id, Guid fileId, CancellationToken ct = default)
    {
        await FindAsync(id, ct);
        var file = await database.QuerySingleOrDefaultAsync<StoredFile>("""
            SELECT f.* FROM stored_file f JOIN background_check_finding x USING (file_id) JOIN background_check_item i USING (item_id) JOIN background_check b USING (background_check_id) WHERE f.file_id = @fileId AND b.application_id = @id
            """, new { id, fileId }, ct) ?? throw new RecordNotFoundException();
        return (files.Open(fileId), file);
    }

    /// <summary>Checks that can still be added.</summary>
    public async Task<List<SelectOption>> ChecksAsync(int id, CancellationToken ct = default)
    {
        var scope = await FindAsync(id, ct);
        return await database.QueryAsync<SelectOption>("""
            SELECT m.verification_check_id AS id, m.verification_check_name AS name FROM verification_check_master m WHERE m.is_active AND (m.company_id IS NULL OR m.company_id = @CompanyId)
              AND NOT EXISTS (SELECT 1 FROM background_check_item i JOIN background_check b USING (background_check_id) WHERE b.application_id = @id AND i.verification_check_id = m.verification_check_id) ORDER BY 2
            """, new { id, scope.CompanyId }, ct);
    }

    /// <summary>Documents that verification can ask for.</summary>
    public async Task<List<SelectOption>> DocumentTypesAsync(int id, CancellationToken ct = default)
    {
        var scope = await FindAsync(id, ct);
        return await database.QueryAsync<SelectOption>("SELECT document_type_id AS id, document_type_name AS name FROM document_type_master WHERE is_active AND category IN ('Identity', 'Education', 'Employment', 'Other') AND (company_id IS NULL OR company_id = @CompanyId) ORDER BY 2", new { scope.CompanyId }, ct);
    }

    // ---------------------------------------------------------------- the checks
    public Task StartAsync(int id, string? agency) => DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
    {
        var db = tx.Connection!;
        var scope = await LockAsync(tx, id);
        var clean = TextRules.Clean(agency);
        if (clean is { Length: > 150 }) throw new BusinessRuleException("Use at most 150 characters.", "Agency");
        var checkId = await db.QuerySingleAsync<int>("INSERT INTO background_check (company_id, application_id, agency, created_by_user_id) VALUES (@CompanyId, @id, @clean, @UserId) RETURNING background_check_id", new { scope.CompanyId, id, clean, current.UserId }, tx);
        await db.ExecuteAsync("""
            INSERT INTO background_check_item (company_id, background_check_id, verification_check_id) SELECT @CompanyId, @checkId, verification_check_id FROM verification_check_master
            WHERE is_active AND applies = 'Always' AND (company_id IS NULL OR company_id = @CompanyId) ORDER BY verification_check_id
            """, new { scope.CompanyId, checkId }, tx);
        await RecordAsync(tx, scope, "Started", "Background verification started");
        return true;
    }));

    private sealed class LockedCheck
    {
        public int BackgroundCheckId { get; set; }
        public string Status { get; set; } = "";
        public int RowVersion { get; set; }
    }

    private static async Task<LockedCheck> CheckAsync(NpgsqlTransaction tx, int applicationId, bool mustBeOpen)
    {
        var check = await tx.Connection!.QuerySingleOrDefaultAsync<LockedCheck>("SELECT background_check_id, status, row_version FROM background_check WHERE application_id = @applicationId FOR UPDATE", new { applicationId }, tx) ?? throw new BusinessRuleException("The background verification has not started yet.");
        if (mustBeOpen && check.Status != VerificationStatus.InProgress) throw new BusinessRuleException("The background verification is completed. Reopen it to change something.");
        return check;
    }

    public Task AddCheckAsync(int id, int? checkId) => DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
    {
        var scope = await LockAsync(tx, id);
        var check = await CheckAsync(tx, id, true);
        var added = await tx.Connection!.ExecuteAsync("INSERT INTO background_check_item (company_id, background_check_id, verification_check_id) SELECT @CompanyId, @BackgroundCheckId, verification_check_id FROM verification_check_master WHERE verification_check_id = @checkId AND is_active AND (company_id IS NULL OR company_id = @CompanyId)",
            new { scope.CompanyId, check.BackgroundCheckId, checkId }, tx);
        if (added == 0) throw new BusinessRuleException("Choose the check.", "CheckId");
        await RecordAsync(tx, scope, "Check added", null);
        return true;
    }));

    /// <summary>Every update of a check is a new finding with its comment, so the history stays complete.</summary>
    public Task AddFindingAsync(FindingForm form, UploadedFile? upload)
    {
        if (form.Status is null or "Pending" || !VerificationStatus.Items.ContainsKey(form.Status)) throw new BusinessRuleException("Choose the status.", nameof(form.Status));
        var comments = TextRules.Multiline(form.Comments) ?? throw new BusinessRuleException("Write what was checked and found.", nameof(form.Comments));
        return files.KeepAsync(added => DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
        {
            var db = tx.Connection!;
            var scope = await LockAsync(tx, form.ApplicationId);
            var check = await CheckAsync(tx, form.ApplicationId, true);
            var version = await db.QuerySingleOrDefaultAsync<int?>("SELECT row_version FROM background_check_item WHERE item_id = @ItemId AND background_check_id = @BackgroundCheckId FOR UPDATE", new { form.ItemId, check.BackgroundCheckId }, tx) ?? throw new RecordNotFoundException();
            if (version != form.RowVersion) throw new StaleRecordException();
            Guid? fileId = null;
            if (upload is not null)
            {
                fileId = await files.SaveAsync(tx, scope.CompanyId, upload, FileKind.Scan);
                added.Add(fileId.Value);
            }
            await db.ExecuteAsync("""
                INSERT INTO background_check_finding (company_id, item_id, status, comments, file_id, created_by_user_id) VALUES (@CompanyId, @ItemId, @Status, @comments, @fileId, @UserId);
                UPDATE background_check_item SET status = @Status, updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1 WHERE item_id = @ItemId;
                """, new { scope.CompanyId, form.ItemId, form.Status, comments, fileId, current.UserId }, tx);
            // The candidate reads this note on the upload page, so it does not repeat what the verifier wrote.
            if (form.Status == "NeedsInformation" && form.DocumentTypeId is { } typeId) await documents.AskAgainAsync(tx, scope, typeId, "Needed again to verify your information. Please upload a clear and complete copy.");
            await RecordAsync(tx, scope, "Check updated", null);
            return true;
        })));
    }

    // ---------------------------------------------------------------- the result
    public Task DecideAsync(CheckDecisionForm form)
    {
        var comments = TextRules.Multiline(form.Comments) ?? throw new BusinessRuleException("Write a comment.", nameof(form.Comments));
        return database.InTransactionAsync(async tx =>
        {
            var db = tx.Connection!;
            var scope = await LockAsync(tx, form.ApplicationId, form.Action == "Exception");
            var check = await CheckAsync(tx, form.ApplicationId, form.Action == "Complete");
            if (check.RowVersion != form.RowVersion) throw new StaleRecordException();
            string status, decision, title;
            switch (form.Action)
            {
                case "Complete":
                    var items = (await db.QueryAsync<string>("SELECT status FROM background_check_item WHERE background_check_id = @BackgroundCheckId", new { check.BackgroundCheckId }, tx)).AsList();
                    if (items.Count == 0) throw new BusinessRuleException("Add at least one check.");
                    if (items.Count(i => !VerificationStatus.IsFinal(i)) is > 0 and var open) throw new BusinessRuleException($"{(open == 1 ? "1 check is" : $"{open} checks are")} not finished yet.");
                    // The result follows from the checks, so a discrepancy cannot be completed as clear.
                    status = decision = items.Contains("Discrepancy") ? VerificationStatus.Discrepancy : VerificationStatus.Clear;
                    title = "Background verification completed";
                    break;
                case "Exception":
                    if (check.Status != VerificationStatus.Discrepancy) throw new BusinessRuleException("An exception is possible only when a discrepancy was found.");
                    (status, decision, title) = (VerificationStatus.Exception, "Exception", "Background verification reviewed");
                    break;
                case "Reopen":
                    if (check.Status == VerificationStatus.InProgress) throw new BusinessRuleException("The background verification is still open.");
                    (status, decision, title) = (VerificationStatus.InProgress, "Reopened", "Background verification reopened");
                    break;
                default:
                    throw new RecordNotFoundException();
            }
            await db.ExecuteAsync("""
                UPDATE background_check SET status = @status, updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1 WHERE background_check_id = @BackgroundCheckId;
                INSERT INTO background_check_decision (company_id, background_check_id, decision, comments, created_by_user_id) VALUES (@CompanyId, @BackgroundCheckId, @decision, @comments, @UserId);
                """, new { check.BackgroundCheckId, scope.CompanyId, status, decision, comments, current.UserId }, tx);
            await RecordAsync(tx, scope, form.Action switch { "Complete" => "Completed", "Exception" => "Reviewed", _ => AuditActions.Reopened }, title);
            if (form.Action != "Complete") return;
            // Whoever decides about exceptions must know there is something to decide. The result itself is on the page.
            var people = await db.QueryAsync<int>(PermissionHolders.Sql, new { Permission = Permissions.BgvException, scope.CompanyId, scope.DepartmentId }, tx);
            await notifications.SendAsync(tx, people.Where(u => u != current.UserId), "Verification", "Background verification completed", $"{scope.FullName} for {scope.JobTitle}", $"/Verification/Details/{scope.ApplicationId}");
        });
    }

    /// <summary>The candidate is no longer selected.</summary>
    internal static Task StopAsync(NpgsqlTransaction tx, int applicationId) =>
        tx.Connection!.ExecuteAsync("UPDATE background_check SET status = 'Stopped', updated_on = now(), row_version = row_version + 1 WHERE application_id = @applicationId AND status = 'InProgress'", new { applicationId }, tx);

    // ---------------------------------------------------------------- references
    public Task AddReferenceAsync(ReferenceForm form)
    {
        var (name, organization, relationship, contact) = (TextRules.Clean(form.RefereeName), TextRules.Clean(form.Organization), TextRules.Clean(form.Relationship), TextRules.Clean(form.Contact));
        if (name is null || organization is null || relationship is null || contact is null) throw new BusinessRuleException("Fill in all fields.");
        return database.InTransactionAsync(async tx =>
        {
            var scope = await LockAsync(tx, form.ApplicationId);
            await tx.Connection!.ExecuteAsync("INSERT INTO reference_check (company_id, application_id, referee_name, organization, relationship, contact, created_by_user_id) VALUES (@CompanyId, @ApplicationId, @name, @organization, @relationship, @contact, @UserId)",
                new { scope.CompanyId, scope.ApplicationId, name, organization, relationship, contact, current.UserId }, tx);
            await RecordAsync(tx, scope, "Reference added", null);
        });
    }

    public Task CompleteReferenceAsync(ReferenceResultForm form)
    {
        if (form.Status is not ("Completed" or "NotReachable")) throw new BusinessRuleException("Choose the result.", nameof(form.Status));
        if (form.Status == "Completed" && (form.Outcome is null || !VerificationStatus.Outcomes.ContainsKey(form.Outcome))) throw new BusinessRuleException("Choose the impression.", nameof(form.Outcome));
        var comments = TextRules.Multiline(form.Comments) ?? throw new BusinessRuleException("Write what was said, or how you tried to reach them.", nameof(form.Comments));
        return database.InTransactionAsync(async tx =>
        {
            var db = tx.Connection!;
            var scope = await LockAsync(tx, form.ApplicationId);
            var (status, version) = await db.QuerySingleOrDefaultAsync<(string?, int)>("SELECT status, row_version FROM reference_check WHERE reference_check_id = @ReferenceCheckId AND application_id = @ApplicationId FOR UPDATE", new { form.ReferenceCheckId, form.ApplicationId }, tx);
            if (status is null) throw new RecordNotFoundException();
            if (version != form.RowVersion) throw new StaleRecordException();
            // Somebody who could not be reached may be reached later. What a referee said is not rewritten.
            if (status == "Completed") throw new BusinessRuleException("This reference is completed.");
            await db.ExecuteAsync("UPDATE reference_check SET status = @Status, outcome = @Outcome, comments = @comments, checked_on = now(), checked_by_user_id = @UserId, row_version = row_version + 1 WHERE reference_check_id = @ReferenceCheckId",
                new { form.ReferenceCheckId, form.Status, Outcome = form.Status == "Completed" ? form.Outcome : null, comments, current.UserId }, tx);
            await RecordAsync(tx, scope, "Reference checked", null);
        });
    }

    private async Task RecordAsync(NpgsqlTransaction tx, ApplicationScope scope, string action, string? timeline)
    {
        await audit.WriteAsync(tx, action, Entity, scope.ApplicationId, scope.Title, scope.CompanyId);
        if (timeline is not null) await CandidateTimeline.WriteAsync(tx, current.UserId, scope.CandidateId, scope.CompanyId, scope.ApplicationId, CandidateTimeline.Verification, timeline);
    }
}
