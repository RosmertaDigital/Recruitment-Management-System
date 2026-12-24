using System.Security.Cryptography;
using System.Text;
using Dapper;
using Microsoft.Extensions.Options;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Applications;
using RMS.Libraries.Audit;
using RMS.Libraries.Candidates;
using RMS.Libraries.Files;
using RMS.Libraries.Notifications;
using RMS.Libraries.OrganizationMaster;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;

namespace RMS.Libraries.CandidateDocuments;

/// <summary>
/// The documents a selected candidate has to give: the list, uploads by HR and by the candidate, verification and
/// the upload link. Every upload is kept; a new one replaces the earlier one without removing it.
/// </summary>
public sealed class DocumentService(DapperRepository database, ApplicationAccess access, FileStore files, AuditService audit, NotificationService notifications, IOptions<RecruitmentSettings> settings, CurrentUser current)
{
    public const string Entity = "Candidate document";
    public const int MaxFiles = 5;
    /// <summary>A link can be passed on, so it must not be able to fill the disk.</summary>
    private const int MaxSubmissions = 20;

    // ---------------------------------------------------------------- reading
    private async Task<ApplicationScope> FindAsync(int id, CancellationToken ct)
    {
        var scope = await access.ReachAsync(id, ct);
        return scope.CanSeeDocuments ? scope : throw new RecordNotFoundException();
    }

    private async Task<ApplicationScope> LockAsync(NpgsqlTransaction tx, int id, Func<ApplicationScope, bool> allowed)
    {
        var scope = await access.ReachAsync(tx, id);
        if (!scope.CanSeeDocuments) throw new RecordNotFoundException();
        if (!allowed(scope)) throw new ForbiddenException();
        ApplicationAccess.DemandSelectedOrJoined(scope);
        return scope;
    }

    /// <summary>
    /// Background verification compares identity, education and employment documents, so whoever carries it out may open
    /// those. Salary and bank documents stay closed to them.
    /// </summary>
    internal static bool CanOpen(ApplicationScope scope, string category) => DocumentCategories.IsConfidential(category)
        ? (scope.CanSeeDocuments && scope.CanSeeConfidential) || (scope.CanManageBgv && category == "Identity")
        : scope.CanSeeDocuments || (scope.CanManageBgv && category is ("Education" or "Employment"));

    public async Task<DocumentsPage> PageAsync(int id, CancellationToken ct = default)
    {
        var scope = await FindAsync(id, ct);
        return new DocumentsPage
        {
            Scope = scope, Documents = await DocumentsAsync(scope, ct),
            Link = await database.QuerySingleOrDefaultAsync<UploadLinkRow>("SELECT l.*, u.full_name AS created_by_name FROM upload_link l JOIN user_master u ON u.user_id = l.created_by_user_id WHERE l.application_id = @id AND l.revoked_on IS NULL", new { id }, ct)
        };
    }

    /// <summary>The caller has checked that the reader may see the list.</summary>
    internal async Task<List<DocumentRow>> DocumentsAsync(ApplicationScope scope, CancellationToken ct)
    {
        var documents = await database.QueryAsync<DocumentRow>("""
            SELECT d.*, t.document_type_name AS type_name, t.category, t.asked_at, t.instructions FROM application_document d JOIN document_type_master t USING (document_type_id)
            WHERE d.application_id = @ApplicationId ORDER BY t.asked_at DESC, d.application_document_id
            """, new { scope.ApplicationId }, ct);
        var ids = documents.Select(d => d.ApplicationDocumentId).ToArray();
        var submissions = await database.QueryAsync<SubmissionRow>("""
            SELECT s.*, u.full_name AS submitted_by_name, r.full_name AS reviewed_by_name FROM document_submission s LEFT JOIN user_master u ON u.user_id = s.submitted_by_user_id LEFT JOIN user_master r ON r.user_id = s.reviewed_by_user_id
            WHERE s.application_document_id = ANY(@ids) ORDER BY s.submission_no DESC
            """, new { ids }, ct);
        var byDocument = submissions.ToLookup(s => s.ApplicationDocumentId);
        var stored = (await database.QueryAsync<DocumentFileRow>("SELECT x.submission_id, f.file_id, f.file_name, f.content_type, f.size_bytes FROM document_submission_file x JOIN stored_file f USING (file_id) WHERE x.submission_id = ANY(@Ids) ORDER BY x.submission_id, x.line_no",
            new { Ids = submissions.Select(s => s.SubmissionId).ToArray() }, ct)).ToLookup(f => f.SubmissionId);
        foreach (var submission in submissions) submission.Files = [.. stored[submission.SubmissionId]];
        foreach (var document in documents) (document.Submissions, document.CanOpen) = ([.. byDocument[document.ApplicationDocumentId]], CanOpen(scope, document.Category));
        return documents;
    }

    public async Task<(Stream Content, StoredFile File)> OpenAsync(int id, Guid fileId, CancellationToken ct = default)
    {
        var scope = await access.ReachAsync(id, ct);
        var found = await database.QuerySingleOrDefaultAsync<FoundFile>("""
            SELECT f.*, t.category, t.document_type_name AS type_name, d.application_document_id FROM document_submission_file x JOIN stored_file f USING (file_id) JOIN document_submission s USING (submission_id)
            JOIN application_document d USING (application_document_id) JOIN document_type_master t USING (document_type_id) WHERE d.application_id = @id AND x.file_id = @fileId
            """, new { id, fileId }, ct);
        if (found is null || (!scope.CanSeeDocuments && !scope.CanManageBgv)) throw new RecordNotFoundException();
        if (!CanOpen(scope, found.Category)) throw new ForbiddenException("Opening this document needs access to confidential documents.");
        // Who looked at an identity, salary or bank document must be answerable later.
        if (DocumentCategories.IsConfidential(found.Category))
            await database.InTransactionAsync(tx => audit.WriteAsync(tx, "Opened", Entity, found.ApplicationDocumentId, $"{found.TypeName} · {scope.Title}", scope.CompanyId), ct);
        return (files.Open(fileId), new StoredFile { FileId = fileId, FileName = found.FileName, ContentType = found.ContentType, SizeBytes = found.SizeBytes });
    }

    private sealed class FoundFile
    {
        public string FileName { get; set; } = "";
        public string ContentType { get; set; } = "";
        public long SizeBytes { get; set; }
        public string Category { get; set; } = "";
        public string TypeName { get; set; } = "";
        public int ApplicationDocumentId { get; set; }
    }

    // ---------------------------------------------------------------- the list
    /// <summary>
    /// Adds the documents every candidate gives at this point ("Selection" or "PreJoining") and that are not on the list
    /// yet. Called when a candidate is selected and when they accept the LOI.
    /// </summary>
    internal static Task<int> AskAsync(NpgsqlTransaction tx, ApplicationScope scope, string askedAt, int userId) => tx.Connection!.ExecuteAsync("""
        INSERT INTO application_document (company_id, application_id, document_type_id, is_required, created_by_user_id)
        SELECT @CompanyId, @ApplicationId, t.document_type_id, t.requirement = 'Required', @userId FROM document_type_master t
        WHERE t.is_active AND t.asked_at = @askedAt AND (t.company_id IS NULL OR t.company_id = @CompanyId) ORDER BY t.document_type_id
        ON CONFLICT (application_id, document_type_id) DO NOTHING
        """, new { scope.CompanyId, scope.ApplicationId, askedAt, userId }, tx);

    /// <summary>For candidates who were selected before the document types existed.</summary>
    public Task StartAsync(int id) => database.InTransactionAsync(async tx =>
    {
        var scope = await LockAsync(tx, id, s => s.CanManageDocuments);
        var added = await AskAsync(tx, scope, "Selection", current.UserId);
        if (added == 0) throw new BusinessRuleException("Every usual document is already on the list.");
        await audit.WriteAsync(tx, AuditActions.Created, Entity, id, scope.Title, scope.CompanyId, new AuditChanges().Add("Documents asked for", null, added));
    });

    /// <summary>Active document types that are not on the list yet.</summary>
    public async Task<List<SelectOption>> TypesAsync(int id, CancellationToken ct = default)
    {
        var scope = await FindAsync(id, ct);
        return await database.QueryAsync<SelectOption>("""
            SELECT t.document_type_id AS id, t.document_type_name AS name FROM document_type_master t WHERE t.is_active AND (t.company_id IS NULL OR t.company_id = @CompanyId)
              AND NOT EXISTS (SELECT 1 FROM application_document d WHERE d.application_id = @id AND d.document_type_id = t.document_type_id) ORDER BY t.document_type_name
            """, new { id, scope.CompanyId }, ct);
    }

    public Task RequestAsync(DocumentRequestForm form) => DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
    {
        var scope = await LockAsync(tx, form.ApplicationId, s => s.CanManageDocuments);
        await RequestAsync(tx, scope, form.DocumentTypeId, form.IsRequired, TextRules.Clean(form.Note));
        return true;
    }));

    private async Task RequestAsync(NpgsqlTransaction tx, ApplicationScope scope, int? typeId, bool isRequired, string? note)
    {
        var name = await tx.Connection!.QuerySingleOrDefaultAsync<string>("SELECT document_type_name FROM document_type_master WHERE document_type_id = @typeId AND is_active AND (company_id IS NULL OR company_id = @CompanyId)", new { typeId, scope.CompanyId }, tx)
            ?? throw new BusinessRuleException("Choose an active document type.", nameof(DocumentRequestForm.DocumentTypeId));
        var id = await tx.Connection!.QuerySingleAsync<int>("INSERT INTO application_document (company_id, application_id, document_type_id, is_required, note, created_by_user_id) VALUES (@CompanyId, @ApplicationId, @typeId, @isRequired, @note, @UserId) RETURNING application_document_id",
            new { scope.CompanyId, scope.ApplicationId, typeId, isRequired, note, current.UserId }, tx);
        await RecordAsync(tx, scope, id, name, "asked for", note);
    }

    /// <summary>Verification needs a document again, or one that was never asked for. The recruiters are told.</summary>
    internal async Task AskAgainAsync(NpgsqlTransaction tx, ApplicationScope scope, int typeId, string note)
    {
        var existing = await tx.Connection!.QuerySingleOrDefaultAsync<int?>("SELECT application_document_id FROM application_document WHERE application_id = @ApplicationId AND document_type_id = @typeId", new { scope.ApplicationId, typeId }, tx);
        if (existing is not { } id) await RequestAsync(tx, scope, typeId, true, note);
        else
        {
            var document = await DocumentAsync(tx, scope, id);
            await ReopenAsync(tx, id, note);
            await RecordAsync(tx, scope, id, document.TypeName, "needed again", note);
        }
        await notifications.SendAsync(tx, (await ApplicationAccess.RecruitersAsync(tx, scope)).Where(u => u != current.UserId), Entity, "A document is needed again", $"{scope.FullName} for {scope.JobTitle}", Url(scope));
    }

    private Task ReopenAsync(NpgsqlTransaction tx, int documentId, string note) => tx.Connection!.ExecuteAsync("""
        UPDATE document_submission SET status = 'Rejected', reviewed_on = now(), reviewed_by_user_id = @UserId, review_note = @note WHERE application_document_id = @documentId AND status IN ('Pending', 'Verified');
        UPDATE application_document SET status = 'Rejected', note = @note, waived_reason = NULL, updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1 WHERE application_document_id = @documentId;
        """, new { documentId, note, current.UserId }, tx);

    private sealed class LockedDocument
    {
        public string Status { get; set; } = "";
        public string TypeName { get; set; } = "";
        public int RowVersion { get; set; }
    }

    private static async Task<LockedDocument> DocumentAsync(NpgsqlTransaction tx, ApplicationScope scope, int documentId) => await tx.Connection!.QuerySingleOrDefaultAsync<LockedDocument>("""
        SELECT d.status, d.row_version, t.document_type_name AS type_name FROM application_document d JOIN document_type_master t USING (document_type_id) WHERE d.application_document_id = @documentId AND d.application_id = @ApplicationId FOR UPDATE OF d
        """, new { documentId, scope.ApplicationId }, tx) ?? throw new RecordNotFoundException();

    /// <summary>Not needed for this candidate, with the reason. An empty reason in the database means it is needed.</summary>
    public Task WaiveAsync(DocumentWaiveForm form)
    {
        var reason = TextRules.Clean(form.Reason) ?? throw new BusinessRuleException("Enter the reason.", nameof(form.Reason));
        return ChangeAsync(form.ApplicationId, form.DocumentId, form.RowVersion, async (tx, scope, document) =>
        {
            if (document.Status is not (DocumentStatus.Requested or DocumentStatus.Rejected)) throw new BusinessRuleException("Only a missing document can be marked as not needed.");
            await tx.Connection!.ExecuteAsync("UPDATE application_document SET status = 'Waived', waived_reason = @reason, updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1 WHERE application_document_id = @DocumentId", new { form.DocumentId, reason, current.UserId }, tx);
            await RecordAsync(tx, scope, form.DocumentId, document.TypeName, "marked as not needed", reason);
        });
    }

    public Task RestoreAsync(int applicationId, int documentId, int rowVersion) => ChangeAsync(applicationId, documentId, rowVersion, async (tx, scope, document) =>
    {
        if (document.Status != DocumentStatus.Waived) throw new BusinessRuleException("This document is already on the list.");
        await tx.Connection!.ExecuteAsync("UPDATE application_document SET status = 'Requested', waived_reason = NULL, updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1 WHERE application_document_id = @documentId", new { documentId, current.UserId }, tx);
        await RecordAsync(tx, scope, documentId, document.TypeName, "asked for", null);
    });

    private Task ChangeAsync(int applicationId, int documentId, int rowVersion, Func<NpgsqlTransaction, ApplicationScope, LockedDocument, Task> change) => database.InTransactionAsync(async tx =>
    {
        var scope = await LockAsync(tx, applicationId, s => s.CanManageDocuments);
        var document = await DocumentAsync(tx, scope, documentId);
        if (document.RowVersion != rowVersion) throw new StaleRecordException();
        await change(tx, scope, document);
    });

    // ---------------------------------------------------------------- uploading
    public Task UploadAsync(int applicationId, int documentId, IReadOnlyList<UploadedFile> uploads) => files.KeepAsync(added => DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
    {
        var scope = await LockAsync(tx, applicationId, s => s.CanManageDocuments);
        await SubmitAsync(tx, scope, documentId, uploads, null, added);
        return true;
    })));

    private async Task SubmitAsync(NpgsqlTransaction tx, ApplicationScope scope, int documentId, IReadOnlyList<UploadedFile> uploads, int? linkId, List<Guid> added)
    {
        var db = tx.Connection!;
        if (uploads.Count is 0 or > MaxFiles) throw new BusinessRuleException(uploads.Count == 0 ? "Choose a file." : $"Choose at most {MaxFiles} files.", "File");
        var document = await DocumentAsync(tx, scope, documentId);
        if (document.Status is DocumentStatus.Verified) throw new BusinessRuleException("This document is already verified.", "File");
        if (document.Status is DocumentStatus.Waived) throw new BusinessRuleException("This document is not needed any more.", "File");
        var number = await db.QuerySingleAsync<int>("SELECT coalesce(max(submission_no), 0) + 1 FROM document_submission WHERE application_document_id = @documentId", new { documentId }, tx);
        if (number > MaxSubmissions) throw new BusinessRuleException("This document was uploaded too many times. Contact the recruitment team.", "File");

        await db.ExecuteAsync("UPDATE document_submission SET status = 'Replaced' WHERE application_document_id = @documentId AND status = 'Pending'", new { documentId }, tx);
        var id = await db.QuerySingleAsync<int>("INSERT INTO document_submission (company_id, application_document_id, submission_no, link_id, submitted_by_user_id) VALUES (@CompanyId, @documentId, @number, @linkId, @UserId) RETURNING submission_id",
            new { scope.CompanyId, documentId, number, linkId, UserId = linkId is null ? current.UserId : (int?)null }, tx);
        for (var i = 0; i < uploads.Count; i++)
        {
            var fileId = await files.SaveAsync(tx, scope.CompanyId, uploads[i], FileKind.Scan);
            added.Add(fileId);
            await db.ExecuteAsync("INSERT INTO document_submission_file (submission_id, line_no, company_id, file_id) VALUES (@id, @Line, @CompanyId, @fileId)", new { id, Line = i + 1, scope.CompanyId, fileId }, tx);
        }
        await db.ExecuteAsync("UPDATE application_document SET status = 'Uploaded', updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1 WHERE application_document_id = @documentId", new { documentId, UserId = linkId is null ? current.UserId : (int?)null }, tx);
        await RecordAsync(tx, scope, documentId, document.TypeName, "uploaded", null, linkId is not null);
        var verifiers = (await db.QueryAsync<int>(PermissionHolders.Sql, new { Permission = Permissions.DocumentsVerify, scope.CompanyId, scope.DepartmentId }, tx)).AsList();
        if (linkId is not null) verifiers.AddRange(await ApplicationAccess.RecruitersAsync(tx, scope));
        await notifications.SendAsync(tx, verifiers.Distinct().Where(u => u != current.UserId), Entity, "Document to verify", $"{document.TypeName} of {scope.FullName}", Url(scope));
    }

    // ---------------------------------------------------------------- verification
    public Task ReviewAsync(DocumentReviewForm form)
    {
        if (form.Decision is not ("Verify" or "Reject")) throw new BusinessRuleException("Choose the result.", nameof(form.Decision));
        var note = TextRules.Clean(form.Note);
        if (form.Decision == "Reject" && note is null) throw new BusinessRuleException("Tell the candidate what is wrong.", nameof(form.Note));
        return database.InTransactionAsync(async tx =>
        {
            var db = tx.Connection!;
            var scope = await LockAsync(tx, form.ApplicationId, s => s.CanVerifyDocuments);
            var document = await DocumentAsync(tx, scope, form.DocumentId);
            var submission = await db.QuerySingleOrDefaultAsync<(int Id, string Status)?>("SELECT submission_id, status FROM document_submission WHERE application_document_id = @DocumentId AND status IN ('Pending', 'Verified')", new { form.DocumentId }, tx);
            if (submission is not { } open || open.Id != form.SubmissionId) throw new BusinessRuleException("This document changed in the meantime. Close the form and look at the newest upload.");
            if (form.Decision == "Reject")
            {
                await ReopenAsync(tx, form.DocumentId, note!);
                await RecordAsync(tx, scope, form.DocumentId, document.TypeName, "rejected", note);
                await notifications.SendAsync(tx, (await ApplicationAccess.RecruitersAsync(tx, scope)).Where(u => u != current.UserId), Entity, "Document rejected", $"{document.TypeName} of {scope.FullName}: {note}", Url(scope));
                return;
            }
            if (open.Status == "Verified") throw new BusinessRuleException("This document is already verified.");
            // Somebody who is not allowed to open the file cannot have checked it.
            var category = await db.QuerySingleAsync<string>("SELECT category FROM application_document JOIN document_type_master USING (document_type_id) WHERE application_document_id = @DocumentId", new { form.DocumentId }, tx);
            if (!CanOpen(scope, category)) throw new ForbiddenException("Verifying this document needs access to confidential documents.");
            await db.ExecuteAsync("""
                UPDATE document_submission SET status = 'Verified', reviewed_on = now(), reviewed_by_user_id = @UserId, review_note = @note WHERE submission_id = @SubmissionId;
                UPDATE application_document SET status = 'Verified', note = NULL, updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1 WHERE application_document_id = @DocumentId;
                """, new { form.SubmissionId, form.DocumentId, note, current.UserId }, tx);
            await RecordAsync(tx, scope, form.DocumentId, document.TypeName, "verified", note);
        });
    }

    // ---------------------------------------------------------------- the upload link
    /// <summary>A new link, which ends the earlier one. The token is returned once and cannot be read again.</summary>
    public Task<string> CreateLinkAsync(int id) => DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
    {
        var scope = await LockAsync(tx, id, s => s.CanManageDocuments);
        if (await tx.Connection!.ExecuteScalarAsync<int>("SELECT count(*) FROM application_document WHERE application_id = @id AND status <> 'Waived'", new { id }, tx) == 0) throw new BusinessRuleException("Add the documents the candidate should upload first.");
        await EndLinkAsync(tx, id);
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var link = await tx.Connection!.QuerySingleAsync<int>("INSERT INTO upload_link (company_id, application_id, token_hash, expires_on, created_by_user_id) VALUES (@CompanyId, @id, @Hash, now() + make_interval(days => @UploadLinkDays), @UserId) RETURNING link_id",
            new { scope.CompanyId, id, Hash = Hash(token), settings.Value.UploadLinkDays, current.UserId }, tx);
        await audit.WriteAsync(tx, AuditActions.Created, "Upload link", link, scope.Title, scope.CompanyId, new AuditChanges().Add("Valid for days", null, settings.Value.UploadLinkDays));
        await CandidateTimeline.WriteAsync(tx, current.UserId, scope.CandidateId, scope.CompanyId, id, CandidateTimeline.Document, "Upload link created");
        return token;
    }));

    public Task RevokeLinkAsync(int id) => database.InTransactionAsync(async tx =>
    {
        var scope = await access.ReachAsync(tx, id);
        if (!scope.CanSeeDocuments) throw new RecordNotFoundException();
        if (!scope.CanManageDocuments) throw new ForbiddenException();
        if (await EndLinkAsync(tx, id) == 0) throw new BusinessRuleException("There is no link to end.");
        await audit.WriteAsync(tx, AuditActions.Cancelled, "Upload link", id, scope.Title, scope.CompanyId);
        await CandidateTimeline.WriteAsync(tx, current.UserId, scope.CandidateId, scope.CompanyId, id, CandidateTimeline.Document, "Upload link ended");
    });

    internal static Task<int> EndLinkAsync(NpgsqlTransaction tx, int applicationId) =>
        tx.Connection!.ExecuteAsync("UPDATE upload_link SET revoked_on = now() WHERE application_id = @applicationId AND revoked_on IS NULL", new { applicationId }, tx);

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private const string LiveLinkSql = "SELECT l.link_id, l.application_id, l.expires_on FROM upload_link l JOIN application a USING (application_id) WHERE l.token_hash = @Hash AND l.revoked_on IS NULL AND l.expires_on > now() AND a.status IN ('Selected', 'Joined')";

    /// <summary>What the candidate sees. Null for an unknown, ended or expired link alike, so guessing teaches nothing.</summary>
    public async Task<UploadPortal?> PortalAsync(string token, CancellationToken ct = default)
    {
        var link = await database.QuerySingleOrDefaultAsync<(int LinkId, int ApplicationId, DateTime ExpiresOn)?>(LiveLinkSql, new { Hash = Hash(token) }, ct);
        if (link is not { } found) return null;
        await database.ExecuteAsync("UPDATE upload_link SET last_used_on = now() WHERE link_id = @LinkId", new { found.LinkId }, ct);
        var scope = await access.ReachAsync(found.ApplicationId, ct);
        var documents = (await DocumentsAsync(scope, ct)).Where(d => d.Status != DocumentStatus.Waived).ToList();
        foreach (var document in documents) document.Submissions = []; // Nothing that was uploaded goes back out.
        return new UploadPortal
        {
            FirstName = scope.FullName.Split(' ')[0], JobTitle = scope.JobTitle, ExpiresOn = found.ExpiresOn, Documents = documents,
            CompanyName = (await database.QuerySingleOrDefaultAsync<string>("SELECT company_name FROM company_master WHERE company_id = @CompanyId", new { scope.CompanyId }, ct))!,
            NoticeText = await database.QuerySingleOrDefaultAsync<string>("SELECT notice_text FROM privacy_notice ORDER BY version_no DESC LIMIT 1", ct: ct)
        };
    }

    /// <summary>An upload by the candidate. False when the link has ended.</summary>
    public Task<bool> PortalUploadAsync(string token, int documentId, IReadOnlyList<UploadedFile> uploads) => files.KeepAsync(added => DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
    {
        var link = await tx.Connection!.QuerySingleOrDefaultAsync<(int LinkId, int ApplicationId, DateTime ExpiresOn)?>(LiveLinkSql, new { Hash = Hash(token) }, tx);
        if (link is not { } found) return false;
        var scope = await access.ReachAsync(tx, found.ApplicationId);
        // Asked again under the lock: the link may have been ended, or the application stopped, while this request waited.
        if (await tx.Connection!.QuerySingleOrDefaultAsync<(int, int, DateTime)?>(LiveLinkSql, new { Hash = Hash(token) }, tx) is null) return false;
        await SubmitAsync(tx, scope, documentId, uploads, found.LinkId, added);
        return true;
    })));

    // ---------------------------------------------------------------- history
    private async Task RecordAsync(NpgsqlTransaction tx, ApplicationScope scope, int documentId, string typeName, string what, string? note, bool byCandidate = false)
    {
        await CandidateTimeline.WriteAsync(tx, byCandidate ? 0 : current.UserId, scope.CandidateId, scope.CompanyId, scope.ApplicationId, CandidateTimeline.Document, $"{typeName} {what}", note);
        await audit.WriteAsync(tx, char.ToUpperInvariant(what[0]) + what[1..], Entity, documentId, $"{typeName} · {scope.Title}", scope.CompanyId, new AuditChanges().Add("Note", null, note), actorName: byCandidate ? "Candidate (upload link)" : null);
    }

    private static string Url(ApplicationScope scope) => $"/Documents/Details/{scope.ApplicationId}";
}
