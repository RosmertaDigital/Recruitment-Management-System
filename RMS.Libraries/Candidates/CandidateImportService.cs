using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.IO.Compression;
using ClosedXML.Excel;
using Dapper;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Applications;
using RMS.Libraries.Audit;
using RMS.Libraries.Files;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;

namespace RMS.Libraries.Candidates;

public sealed class ImportRow
{
    public required int RowNo { get; init; }
    public required CandidateForm Form { get; init; }
    public List<string> Errors { get; } = [];
    /// <summary>What happens to a correct row that is not simply added.</summary>
    public string? Note { get; set; }
    public int? ExistingId { get; set; }
    public bool IsValid => Errors.Count == 0;
}

public sealed class ImportPreview
{
    public int ImportId { get; set; }
    public int? JobId { get; set; }
    public string? JobTitle { get; set; }
    public string FileName { get; set; } = "";
    public string Status { get; set; } = "";
    public List<ImportRow> Rows { get; set; } = [];
    public int ValidCount => Rows.Count(r => r.IsValid);
}

public sealed record ImportResult(int Added, int Linked, int Applied, IReadOnlyList<(int RowNo, string Name, string Reason)> Skipped);

/// <summary>
/// Candidates from an Excel file, in two steps: the file is checked and shown, then imported. The second
/// step checks everything again with the same code, because other people keep working in between.
/// </summary>
public sealed class CandidateImportService(DapperRepository database, CandidateService candidates, ApplicationStarter starter, AuditService audit, CurrentUser current)
{
    public const int MaxRows = 500;
    public const long MaxBytes = 2 * 1024 * 1024;
    private const long MaxUnpackedBytes = 40 * 1024 * 1024;

    private static readonly string[] Columns =
    [
        "Full name", "Email", "Mobile number", "Current company", "Current designation", "Total experience (years)", "Relevant experience (years)", "Education", "Qualifications", "Skills (separate with commas)",
        "Current location", "Preferred location", "Current CTC (yearly, rupees)", "Expected CTC (yearly, rupees)", "Notice period (days)", "Available from", "Source", "Employee code (referral or internal)", "Consent received", "Consent date"
    ];

    // ---------------------------------------------------------------- template
    public async Task<byte[]> TemplateAsync(CancellationToken ct = default)
    {
        current.Demand(Permissions.CandidatesManage, current.CompanyId);
        var sources = await SourcesAsync(ct);
        using var book = new XLWorkbook();
        var sheet = book.AddWorksheet("Candidates");
        for (var c = 0; c < Columns.Length; c++) sheet.Cell(1, c + 1).Value = Columns[c];
        sheet.Row(1).Style.Font.Bold = true;
        sheet.Column(3).Style.NumberFormat.Format = "@"; // Text, so Excel does not turn a mobile number into 9.87E+09.
        sheet.Columns(1, Columns.Length).Width = 22;
        sheet.SheetView.FreezeRows(1);

        var help = book.AddWorksheet("Help");
        string[] lines =
        [
            "Fill in the Candidates sheet, one person in each row. Do not change the headings.",
            "Full name, Source and at least one of Email and Mobile number are required.",
            "Write dates as 2026-12-31 or use an Excel date.",
            $"At most {MaxRows} candidates in one file.",
            "Employee code is needed when the source is a referral or an internal candidate."
        ];
        for (var i = 0; i < lines.Length; i++) help.Cell(i + 1, 1).Value = lines[i];
        help.Cell(8, 1).Value = "Sources";
        for (var i = 0; i < sources.Count; i++) help.Cell(i + 9, 1).Value = sources[i].Name;
        help.Cell(8, 2).Value = "Consent received";
        var n = 9;
        foreach (var label in ConsentMethods.Labels.Values) help.Cell(n++, 2).Value = label;
        help.Row(8).Style.Font.Bold = true;
        help.Columns(1, 2).Width = 40;
        sheet.Range(2, 17, MaxRows + 1, 17).CreateDataValidation().List(help.Range(9, 1, 8 + sources.Count, 1));
        sheet.Range(2, 19, MaxRows + 1, 19).CreateDataValidation().List(help.Range(9, 2, n - 1, 2));
        using var stream = new MemoryStream();
        book.SaveAs(stream);
        return stream.ToArray();
    }

    private Task<List<SelectOption>> SourcesAsync(CancellationToken ct = default) => database.QueryAsync<SelectOption>("""
        SELECT recruitment_source_id AS id, recruitment_source_name AS name, recruitment_source_code AS detail FROM recruitment_source_master WHERE is_active AND (company_id IS NULL OR company_id = @CompanyId) ORDER BY lower(recruitment_source_name)
        """, new { current.CompanyId }, ct);

    // ---------------------------------------------------------------- step 1: read and keep the rows
    public async Task<int> UploadAsync(UploadedFile file, int? jobId)
    {
        current.Demand(Permissions.CandidatesManage, current.CompanyId);
        var rows = await ReadAsync(file);
        if (rows.Count == 0) throw new BusinessRuleException("The file holds no candidates. Fill in the rows below the headings.", "File");
        if (rows.Count > MaxRows) throw new BusinessRuleException($"The file holds {rows.Count} candidates. Import at most {MaxRows} at a time.", "File");
        var name = Path.GetFileName(file.FileName);
        return await database.InTransactionAsync(async tx =>
        {
            var db = tx.Connection!;
            await DiscardAsync(tx, "created_by_user_id = @UserId AND company_id = @CompanyId", new { current.UserId, current.CompanyId });
            var id = await db.QuerySingleAsync<int>("INSERT INTO candidate_import (company_id, job_id, file_name, row_count, created_by_user_id) VALUES (@CompanyId, @jobId, @Name, @Count, @UserId) RETURNING import_id",
                new { current.CompanyId, jobId, Name = name.Length > 200 ? name[..200] : name, rows.Count, current.UserId }, tx);
            await db.ExecuteAsync("INSERT INTO candidate_import_row (import_id, row_no, cell_texts) VALUES (@id, @RowNo, @Cells)", rows.Select(r => new { id, r.RowNo, r.Cells }), tx);
            return id;
        });
    }

    /// <summary>Ends imports nobody finished and removes the personal data they held.</summary>
    internal static Task DiscardAsync(NpgsqlTransaction tx, string condition, object args) => tx.Connection!.ExecuteAsync($"""
        DELETE FROM candidate_import_row WHERE import_id IN (SELECT import_id FROM candidate_import WHERE status = 'Checked' AND {condition});
        UPDATE candidate_import SET status = 'Discarded', completed_on = now() WHERE status = 'Checked' AND {condition};
        """, args, tx);

    private static async Task<List<(int RowNo, string[] Cells)>> ReadAsync(UploadedFile file)
    {
        const string field = "File";
        if (!file.FileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)) throw new BusinessRuleException("Upload an Excel file (.xlsx).", field);
        if (file.Length is 0 or > MaxBytes) throw new BusinessRuleException(file.Length == 0 ? "This file is empty." : "The file is larger than 2 MB.", field);
        using var content = new MemoryStream();
        await using (var source = file.Open()) await source.CopyToAsync(content);
        try
        {
            // An Excel file is a zip. A small one can unpack to gigabytes, so its size is checked first.
            using (var zip = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true))
                if (zip.Entries.Sum(e => e.Length) > MaxUnpackedBytes) throw new BusinessRuleException("This file is too large to read. Copy the rows into a new template.", field);
            content.Position = 0;
            using var book = new XLWorkbook(content);
            var sheet = book.Worksheets.FirstOrDefault(w => w.Name.Equals("Candidates", StringComparison.OrdinalIgnoreCase)) ?? book.Worksheets.First();
            for (var c = 0; c < Columns.Length; c++)
                if (!Text(sheet.Cell(1, c + 1)).Equals(Columns[c], StringComparison.OrdinalIgnoreCase))
                    throw new BusinessRuleException($"Column {c + 1} must be \"{Columns[c]}\". Use the template and keep its headings.", field);
            var rows = new List<(int, string[])>();
            foreach (var row in sheet.RowsUsed().Where(r => r.RowNumber() > 1))
            {
                var cells = Enumerable.Range(1, Columns.Length).Select(c => Text(row.Cell(c))).ToArray();
                if (cells.Any(c => c.Length > 0)) rows.Add((row.RowNumber(), cells));
                if (rows.Count > MaxRows) break;
            }
            return rows;
        }
        catch (Exception ex) when (ex is not BusinessRuleException) { throw new BusinessRuleException("This file cannot be read. Save it as an Excel workbook (.xlsx) and try again.", field); }
    }

    private static string Text(IXLCell cell)
    {
        var value = cell.HasFormula ? cell.CachedValue : cell.Value;
        var text = value.IsDateTime ? value.GetDateTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : value.IsNumber ? value.GetNumber().ToString("0.####", CultureInfo.InvariantCulture)
            : value.IsText ? value.GetText().Trim() : value.IsBlank ? "" : value.ToString(CultureInfo.InvariantCulture).Trim();
        return text.Length > 2000 ? text[..2000] : text;
    }

    // ---------------------------------------------------------------- step 2: check
    private sealed class Lookups
    {
        public required Dictionary<string, SelectOption> Sources { get; init; }
        public required Dictionary<string, int> Employees { get; init; }
        public required bool CanSeeCtc { get; init; }
    }

    public async Task<ImportPreview> PreviewAsync(int importId, CancellationToken ct = default) => await database.InTransactionAsync(async tx => await LoadAsync(tx, importId), ct);

    /// <summary>Only the person who uploaded a file sees it.</summary>
    private async Task<ImportPreview> LoadAsync(NpgsqlTransaction tx, int importId)
    {
        current.Demand(Permissions.CandidatesManage, current.CompanyId);
        var db = tx.Connection!;
        var preview = await db.QuerySingleOrDefaultAsync<ImportPreview>("""
            SELECT i.*, j.job_title || ' (' || j.job_no || ')' AS job_title FROM candidate_import i LEFT JOIN job j ON j.job_id = i.job_id WHERE i.import_id = @importId AND i.company_id = @CompanyId AND i.created_by_user_id = @UserId FOR UPDATE OF i
            """, new { importId, current.CompanyId, current.UserId }, tx) ?? throw new RecordNotFoundException();
        if (preview.Status != "Checked") throw new BusinessRuleException(preview.Status == "Imported" ? "This file was already imported." : "This upload was discarded. Upload the file again.");

        var raw = (await db.QueryAsync<(int RowNo, string[] Cells)>("SELECT row_no, cell_texts FROM candidate_import_row WHERE import_id = @importId ORDER BY row_no", new { importId }, tx)).AsList();
        var codes = raw.Select(r => r.Cells[17].ToLowerInvariant()).Where(c => c.Length > 0).Distinct().ToArray();
        var lookups = new Lookups
        {
            Sources = (await SourcesAsync()).DistinctBy(s => s.Name.ToLowerInvariant()).ToDictionary(s => s.Name.ToLowerInvariant()),
            Employees = (await db.QueryAsync<(string Code, int Id)>("SELECT lower(employee_code), employee_id FROM employee_master WHERE company_id = @CompanyId AND is_active AND lower(employee_code) = ANY(@codes)", new { current.CompanyId, codes }, tx)).ToDictionary(e => e.Code, e => e.Id),
            CanSeeCtc = candidates.CanSeeCtc
        };
        var seen = new Dictionary<string, int>();
        foreach (var (rowNo, cells) in raw)
        {
            var row = Parse(rowNo, cells, lookups);
            preview.Rows.Add(row);
            string?[] keys = [];
            try
            {
                var (_, emailKey, _, mobileKey) = ContactRules.Check(row.Form.Email, row.Form.Mobile);
                keys = [emailKey, mobileKey];
            }
            catch (BusinessRuleException ex) { row.Errors.Add(ex.Message); }
            foreach (var key in keys.OfType<string>())
                if (!seen.TryAdd(key, rowNo)) row.Errors.Add($"Same email or mobile as row {seen[key]}.");
            if (row.IsValid) await MatchAsync(tx, row, keys[0], keys[1], preview.JobId);
        }
        return preview;
    }

    private static ImportRow Parse(int rowNo, string[] cells, Lookups lookups)
    {
        var errors = new List<string>();
        string? At(int i) => TextRules.Clean(cells[i]);
        decimal? Number(int i)
        {
            if (At(i) is not { } text) return null;
            if (decimal.TryParse(text.Replace(",", ""), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)) return value;
            errors.Add($"{Columns[i]} is not a number.");
            return null;
        }
        DateOnly? Date(int i)
        {
            if (At(i) is not { } text) return null;
            if (DateOnly.TryParseExact(text, ["yyyy-MM-dd", "dd-MM-yyyy", "dd/MM/yyyy", "dd MMM yyyy", "dd-MMM-yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var value)) return value;
            errors.Add($"{Columns[i]} is not a date. Write it as 2026-12-31.");
            return null;
        }

        var form = new CandidateForm
        {
            FullName = At(0), Email = At(1), Mobile = At(2), CurrentCompany = At(3), CurrentDesignation = At(4), TotalExperience = Number(5), RelevantExperience = Number(6), Education = At(7), Qualification = At(8), Skills = At(9),
            CurrentLocation = At(10), PreferredLocation = At(11), CurrentCtc = lookups.CanSeeCtc ? Number(12) : null, ExpectedCtc = lookups.CanSeeCtc ? Number(13) : null, AvailableFrom = Date(15), ConsentDate = Date(19)
        };
        if (Number(14) is { } days) { if (days == Math.Truncate(days) && days is >= 0 and <= 365) form.NoticeDays = (int)days; else errors.Add("Notice period must be 0 to 365 days."); }
        if (At(16) is { } source)
        {
            if (!lookups.Sources.TryGetValue(source.ToLowerInvariant(), out var found)) errors.Add($"Source \"{source}\" does not exist.");
            else
            {
                form.SourceId = found.Id;
                if (found.Detail is SourceCodes.Referral or SourceCodes.Internal)
                {
                    if (At(17) is not { } code) errors.Add("Enter the employee code for this source.");
                    else if (lookups.Employees.TryGetValue(code.ToLowerInvariant(), out var employee)) form.SourceEmployeeId = employee;
                    else errors.Add($"No active employee has the code \"{code}\".");
                }
            }
        }
        if (At(18) is { } consent)
        {
            form.ConsentMethod = ConsentMethods.Labels.FirstOrDefault(m => m.Value.Equals(consent, StringComparison.OrdinalIgnoreCase)).Key;
            if (form.ConsentMethod is null) errors.Add($"\"{consent}\" is not a way to receive consent. See the Help sheet.");
        }
        if (form.ConsentDate > Shared.Time.IndianTimeZone.Today) errors.Add("The consent date cannot be in the future.");

        // The same rules as the form on screen.
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(form, new ValidationContext(form), results, validateAllProperties: true);
        if (results.Count == 0) results.AddRange(form.Validate(new ValidationContext(form)));
        var row = new ImportRow { RowNo = rowNo, Form = form };
        row.Errors.AddRange(errors.Concat(results.Select(r => r.ErrorMessage!)).Distinct());
        return row;
    }

    /// <summary>Known people are used, not added twice. When it is unclear who is meant, a person has to decide.</summary>
    private async Task MatchAsync(NpgsqlTransaction tx, ImportRow row, string? emailKey, string? mobileKey, int? jobId)
    {
        var matches = await candidates.FindMatchesAsync(tx, emailKey, mobileKey);
        if (matches.Count == 0) return;
        if (matches.Count > 1) { row.Errors.Add("The email and mobile belong to different people in RMS. Add this person by hand."); return; }
        var match = matches[0];
        row.Form.DuplicateChoice = "Use";
        if (!match.IsHere)
        {
            row.Note = "Already known to another group company. The same person is used.";
            return;
        }
        row.ExistingId = match.CandidateId;
        if (jobId is null) row.Errors.Add($"Already registered as {match.CandidateNo} · {match.FullName}.");
        else if (await tx.Connection!.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM application WHERE job_id = @jobId AND candidate_id = @CandidateId)", new { jobId, match.CandidateId }, tx))
            row.Errors.Add($"{match.CandidateNo} · {match.FullName} has already applied for this job.");
        else row.Note = $"Already registered as {match.CandidateNo} · {match.FullName}. Only the application is added.";
    }

    // ---------------------------------------------------------------- step 3: import
    public Task<ImportResult> ConfirmAsync(int importId) => DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
    {
        var preview = await LoadAsync(tx, importId);
        var (added, linked, applied) = (0, 0, 0);
        var skipped = preview.Rows.Where(r => !r.IsValid).Select(r => (r.RowNo, r.Form.FullName ?? "", string.Join(" ", r.Errors))).ToList();
        foreach (var row in preview.Rows.Where(r => r.IsValid))
        {
            var known = row.ExistingId is not null;
            var id = row.ExistingId ?? 0;
            if (!known) (id, known) = await candidates.RegisterAsync(tx, row.Form);
            if (known) linked++; else added++;
            if (preview.JobId is not { } jobId) continue;
            // These rules only read before they refuse, so the import goes on with the next row.
            try { await starter.StartAsync(tx, new NewApplication(jobId, id, row.Form.SourceId!.Value, row.Form.SourceEmployeeId)); applied++; }
            catch (BusinessRuleException ex) { skipped.Add((row.RowNo, row.Form.FullName!, $"Not added to the job: {ex.Message}")); }
        }
        if (added + linked == 0) throw new BusinessRuleException("No row can be imported. Correct the file and upload it again.");
        await tx.Connection!.ExecuteAsync("""
            DELETE FROM candidate_import_row WHERE import_id = @importId;
            UPDATE candidate_import SET status = 'Imported', added_count = @added, linked_count = @linked, skipped_count = @Skipped, completed_on = now() WHERE import_id = @importId;
            """, new { importId, added, linked, Skipped = preview.Rows.Count(r => !r.IsValid) }, tx);
        await audit.WriteAsync(tx, "Imported", "Candidate import", importId, preview.FileName, current.CompanyId, new AuditChanges().Add("Added", null, added).Add("Already known", null, linked).Add("Applications", null, applied));
        return new ImportResult(added, linked, applied, skipped.OrderBy(s => s.Item1).ToList());
    }));

    public Task DiscardAsync(int importId)
    {
        current.Demand(Permissions.CandidatesManage, current.CompanyId);
        return database.InTransactionAsync(tx => DiscardAsync(tx, "import_id = @importId AND created_by_user_id = @UserId AND company_id = @CompanyId", new { importId, current.UserId, current.CompanyId }));
    }
}
