using Dapper;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Applications;
using RMS.Libraries.Audit;
using RMS.Libraries.EmployeeMaster;
using RMS.Libraries.Files;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Libraries.Shared.Time;

namespace RMS.Libraries.Candidates;

/// <summary>
/// The candidate database. A person exists once for the whole group with a name, an email and a mobile.
/// Everything else is a profile that belongs to one company and is invisible to the others.
/// </summary>
public sealed class CandidateService(DapperRepository database, FileStore files, ApplicationStarter starter, AuditService audit, CurrentUser current)
{
    public const string Entity = "Candidate";

    public bool CanList => current.Can(Permissions.CandidatesView);
    public bool CanManage => current.Can(Permissions.CandidatesManage);
    public bool CanSeeCtc => current.Can(Permissions.CandidatesCtc);
    public bool CanResolve => current.Can(Permissions.CandidatesResolve);

    /// <summary>A department-limited user sees the people who applied there, and those they registered themselves.</summary>
    private const string VisibleSql = """
        c.merged_into_id IS NULL AND (@Scope::int[] IS NULL OR p.created_by_user_id = @UserId OR EXISTS (
            SELECT 1 FROM application x JOIN job xj ON xj.job_id = x.job_id JOIN requisition xr ON xr.requisition_id = xj.requisition_id
            WHERE x.candidate_id = p.candidate_id AND x.company_id = p.company_id AND xr.department_id = ANY(@Scope)))
        """;

    private int[]? Scope => current.Access.DepartmentScope(Permissions.CandidatesView, current.CompanyId);

    // ---------------------------------------------------------------- list
    private static readonly Dictionary<string, string> Sorts = new()
    {
        ["newest"] = "c.candidate_id", ["name"] = "lower(c.full_name)", ["experience"] = "p.total_experience", ["notice"] = "p.notice_days", ["added"] = "p.created_on"
    };

    public async Task<PageResult<CandidateRow>> ListAsync(CandidateQuery query, CancellationToken ct = default)
    {
        current.Demand(Permissions.CandidatesView, current.CompanyId);
        // Sorting or filtering by CTC would let someone work it out, so without the permission it is ignored.
        if (!CanSeeCtc) (query.MinCtc, query.MaxCtc) = (null, null);
        const string from = $"""
            FROM candidate_profile p JOIN candidate c USING (candidate_id) JOIN recruitment_source_master s USING (recruitment_source_id)
            LEFT JOIN candidate_resume f ON f.candidate_id = p.candidate_id AND f.company_id = p.company_id AND f.is_current
            WHERE p.company_id = @CompanyId AND {VisibleSql}
              AND (@Pattern::text IS NULL OR concat_ws(' ', c.full_name, c.candidate_no, c.email, c.mobile, p.current_company, p.current_designation) ILIKE @Pattern OR (@Digits::text IS NOT NULL AND c.mobile_key LIKE '%' || @Digits || '%'))
              AND (@Keywords::text IS NULL OR f.search_text @@ websearch_to_tsquery('simple', @Keywords))
              AND (@Skill::text IS NULL OR EXISTS (SELECT 1 FROM candidate_skill k JOIN skill_master m USING (skill_id) WHERE k.candidate_id = p.candidate_id AND k.company_id = p.company_id AND m.skill_name ILIKE @Skill))
              AND (@Designation::text IS NULL OR p.current_designation ILIKE @Designation)
              AND (@Qualification::text IS NULL OR concat_ws(' ', p.education, p.qualification) ILIKE @Qualification)
              AND (@Location::text IS NULL OR concat_ws(' ', p.current_location, p.preferred_location) ILIKE @Location)
              AND (@MinExperience::numeric IS NULL OR p.total_experience >= @MinExperience) AND (@MaxExperience::numeric IS NULL OR p.total_experience <= @MaxExperience)
              AND (@SourceId::int IS NULL OR p.recruitment_source_id = @SourceId)
              AND (@MaxNotice::int IS NULL OR p.notice_days <= @MaxNotice)
              AND (@MinCtc::numeric IS NULL OR p.expected_ctc >= @MinCtc) AND (@MaxCtc::numeric IS NULL OR p.expected_ctc <= @MaxCtc)
              AND (@AvailableBy::date IS NULL OR coalesce(p.available_from, @Today + p.notice_days) <= @AvailableBy)
              AND (@Applications::text IS NULL OR (@Applications = 'active') = EXISTS (SELECT 1 FROM application a WHERE a.candidate_id = p.candidate_id AND a.company_id = p.company_id AND a.status NOT IN ('Rejected', 'Withdrawn', 'Joined')))
            """;
        var digits = new string((query.Search ?? "").Where(char.IsAsciiDigit).ToArray());
        var args = new
        {
            current.CompanyId, current.UserId, Scope, query.Pattern, Digits = digits.Length >= 4 ? digits : null, Keywords = TextRules.Clean(query.Keywords),
            Skill = ListQuery.ToPattern(query.Skill), Designation = ListQuery.ToPattern(query.Designation), Qualification = ListQuery.ToPattern(query.Qualification), Location = ListQuery.ToPattern(query.Location),
            query.MinExperience, query.MaxExperience, query.SourceId, query.MaxNotice, query.MinCtc, query.MaxCtc, query.AvailableBy, IndianTimeZone.Today,
            Applications = query.Applications is "active" or "none" ? query.Applications : null, query.Limit, query.Offset
        };
        var total = await database.QuerySingleOrDefaultAsync<long>("SELECT count(*) " + from, args, ct);
        if (string.IsNullOrEmpty(query.Sort)) query.Desc = true;
        var rows = await database.QueryAsync<CandidateRow>($"""
            SELECT c.candidate_id, c.candidate_no, c.full_name, c.email, c.mobile, p.current_company, p.current_designation, p.total_experience, p.current_location, p.notice_days, p.expected_ctc, p.created_on,
                   s.recruitment_source_name AS source_name, f.resume_id IS NOT NULL AS has_resume,
                   (SELECT string_agg(m.skill_name, ', ' ORDER BY m.skill_name) FROM candidate_skill k JOIN skill_master m USING (skill_id) WHERE k.candidate_id = p.candidate_id AND k.company_id = p.company_id) AS skills,
                   EXISTS (SELECT 1 FROM candidate_consent n WHERE n.candidate_id = p.candidate_id AND n.company_id = p.company_id AND n.withdrawn_on IS NULL) AS has_consent,
                   (SELECT count(*) FROM application a WHERE a.candidate_id = p.candidate_id AND a.company_id = p.company_id AND a.status NOT IN ('Rejected', 'Withdrawn', 'Joined'))::int AS active_applications
            {from} ORDER BY {query.OrderBy(Sorts, "newest")}, c.candidate_id DESC LIMIT @Limit OFFSET @Offset
            """, args, ct);
        if (!CanSeeCtc) rows.ForEach(r => r.ExpectedCtc = null);
        return PageResult<CandidateRow>.Create(rows, total, query);
    }

    // ---------------------------------------------------------------- detail
    private Task<bool> IsVisibleAsync(int id, CancellationToken ct) => database.QuerySingleOrDefaultAsync<bool>($"""
        SELECT EXISTS (SELECT 1 FROM candidate_profile p JOIN candidate c USING (candidate_id) WHERE p.candidate_id = @id AND p.company_id = @CompanyId AND {VisibleSql})
        """, new { id, current.CompanyId, current.UserId, Scope }, ct);

    private async Task DemandVisibleAsync(int id, string permission, CancellationToken ct = default)
    {
        current.Demand(permission, current.CompanyId);
        if (!current.Can(Permissions.CandidatesView) || !await IsVisibleAsync(id, ct)) throw new RecordNotFoundException();
    }

    public async Task<CandidateDetail> DetailAsync(int id, CancellationToken ct = default)
    {
        current.Demand(Permissions.CandidatesView, current.CompanyId);
        // An old link to a merged record leads to the one that stayed.
        var merged = await database.QuerySingleOrDefaultAsync<int?>("""
            SELECT c.merged_into_id FROM candidate c JOIN candidate_profile p ON p.candidate_id = c.merged_into_id AND p.company_id = @CompanyId WHERE c.candidate_id = @id
            """, new { id, current.CompanyId }, ct);
        if (merged is not null) return new CandidateDetail { CandidateId = id, MergedIntoId = merged };
        if (!await IsVisibleAsync(id, ct)) throw new RecordNotFoundException();

        var d = (await LoadProfileAsync(database, id, current.CompanyId, ct))!;
        d.Applications = await database.QueryAsync<CandidateApplicationRow>($"""
            SELECT a.application_id, a.application_no, a.applied_on, j.job_title, j.job_no, {ApplicationStatus.PipelineSql} AS pipeline, z.closing_reason_name AS closing_reason, {ApplicationAccess.ListSql} AS can_open
            FROM application a JOIN job j USING (job_id) JOIN requisition r USING (requisition_id) JOIN department_master d ON d.department_id = r.department_id
            LEFT JOIN closing_reason_master z ON z.closing_reason_id = a.closing_reason_id
            WHERE a.candidate_id = @id AND a.company_id = @CompanyId ORDER BY a.application_id DESC
            """, ApplicationAccess.ListArgs(current, new { id }), ct);
        d.Timeline = await CandidateTimeline.ForCandidateAsync(database, id, current.CompanyId, d.Applications.Where(a => a.CanOpen).Select(a => a.ApplicationId).ToArray(), ct);
        d.CanManage = CanManage;
        d.CanSeeCtc = CanSeeCtc;
        if (!d.CanSeeCtc) (d.CurrentCtc, d.ExpectedCtc) = (null, null);
        d.HasOpenDuplicate = await database.QuerySingleOrDefaultAsync<bool>("SELECT EXISTS (SELECT 1 FROM candidate_duplicate WHERE status = 'Open' AND company_id = @CompanyId AND @id IN (first_candidate_id, second_candidate_id))", new { id, current.CompanyId }, ct);
        return d;
    }

    /// <summary>Profile, skills, resumes and consent. The caller has checked access and hides the CTC when needed.</summary>
    internal static async Task<CandidateDetail?> LoadProfileAsync(DapperRepository database, int id, int companyId, CancellationToken ct)
    {
        var d = await database.QuerySingleOrDefaultAsync<CandidateDetail>("""
            SELECT p.*, c.candidate_no, c.full_name, c.email, c.mobile, s.recruitment_source_name AS source_name, e.employee_name || ' (' || e.employee_code || ')' AS source_employee_name, u.full_name AS created_by_name
            FROM candidate_profile p JOIN candidate c USING (candidate_id) JOIN recruitment_source_master s USING (recruitment_source_id) JOIN user_master u ON u.user_id = p.created_by_user_id
            LEFT JOIN employee_master e ON e.employee_id = p.source_employee_id WHERE p.candidate_id = @id AND p.company_id = @companyId
            """, new { id, companyId }, ct);
        if (d is null) return null;
        d.Skills = await database.QueryAsync<string>("SELECT m.skill_name FROM candidate_skill JOIN skill_master m USING (skill_id) WHERE candidate_id = @id AND candidate_skill.company_id = @companyId ORDER BY lower(m.skill_name)", new { id, companyId }, ct);
        d.Resumes = await database.QueryAsync<ResumeRow>("""
            SELECT r.resume_id, r.version_no, r.file_id, r.is_current, r.extracted_text IS NOT NULL AS has_text, r.uploaded_on, f.file_name, f.content_type, f.size_bytes, u.full_name AS uploaded_by_name
            FROM candidate_resume r JOIN stored_file f USING (file_id) JOIN user_master u ON u.user_id = r.uploaded_by_user_id WHERE r.candidate_id = @id AND r.company_id = @companyId ORDER BY r.version_no DESC
            """, new { id, companyId }, ct);
        d.Consents = await database.QueryAsync<ConsentRow>("""
            SELECT n.*, v.version_no, u.full_name AS recorded_by_name FROM candidate_consent n JOIN privacy_notice v USING (notice_id) JOIN user_master u ON u.user_id = n.recorded_by_user_id
            WHERE n.candidate_id = @id AND n.company_id = @companyId ORDER BY n.consent_id DESC
            """, new { id, companyId }, ct);
        return d;
    }

    // ---------------------------------------------------------------- form
    private const string FormSql = """
        SELECT p.*, p.row_version AS profile_version, c.row_version AS row_version, c.full_name, c.email, c.mobile, p.recruitment_source_id AS source_id,
               e.employee_name || ' (' || e.employee_code || ')' AS source_employee_label,
               (SELECT string_agg(m.skill_name, ', ' ORDER BY lower(m.skill_name)) FROM candidate_skill k JOIN skill_master m USING (skill_id) WHERE k.candidate_id = p.candidate_id AND k.company_id = p.company_id) AS skills
        FROM candidate_profile p JOIN candidate c USING (candidate_id) LEFT JOIN employee_master e ON e.employee_id = p.source_employee_id
        WHERE p.candidate_id = @id AND p.company_id = @CompanyId
        """;

    public async Task<CandidateForm> GetFormAsync(int id, CancellationToken ct = default)
    {
        current.Demand(Permissions.CandidatesManage, current.CompanyId);
        if (id == 0) return new CandidateForm { CanSeeCtc = CanSeeCtc };
        await DemandVisibleAsync(id, Permissions.CandidatesManage, ct);
        var form = (await database.QuerySingleOrDefaultAsync<CandidateForm>(FormSql, new { id, current.CompanyId }, ct))!;
        (form.TotalExperience, form.RelevantExperience, form.CurrentCtc, form.ExpectedCtc) = (Money.Plain(form.TotalExperience), Money.Plain(form.RelevantExperience), Money.Plain(form.CurrentCtc), Money.Plain(form.ExpectedCtc));
        form.CanSeeCtc = CanSeeCtc;
        if (!form.CanSeeCtc) (form.CurrentCtc, form.ExpectedCtc) = (null, null);
        return form;
    }

    /// <summary>Employees who may have referred someone, or who apply themselves.</summary>
    public Task<List<EmployeeLookup>> EmployeeLookupAsync(string? term, CancellationToken ct = default)
    {
        if (!CanManage && !current.Can(Permissions.InterviewSetupManage)) throw new ForbiddenException();
        var pattern = ListQuery.ToPattern(term);
        return pattern is null ? Task.FromResult(new List<EmployeeLookup>()) : database.QueryAsync<EmployeeLookup>("""
            SELECT e.employee_id AS id, e.employee_name || ' (' || e.employee_code || ')' AS name, concat_ws(' · ', g.designation_name, d.department_name) AS detail
            FROM employee_master e JOIN designation_master g USING (designation_id) JOIN department_master d USING (department_id)
            WHERE e.company_id = @CompanyId AND e.is_active AND concat_ws(' ', e.employee_code, e.employee_name) ILIKE @pattern ORDER BY e.employee_name LIMIT 10
            """, new { current.CompanyId, pattern }, ct);
    }

    /// <summary>Registers or changes a candidate, with an optional resume, consent and first application.</summary>
    public async Task<int> SaveAsync(CandidateForm form, UploadedFile? resume)
    {
        current.Demand(Permissions.CandidatesManage, current.CompanyId);
        if (form.CandidateId != 0) await DemandVisibleAsync(form.CandidateId, Permissions.CandidatesManage);
        Guid? added = null;
        try
        {
            return await DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
            {
                var id = form.CandidateId == 0 ? (await RegisterAsync(tx, form)).CandidateId : await UpdateAsync(tx, form);
                if (resume is not null) added = await AddResumeAsync(tx, id, resume);
                if (form.CandidateId == 0 && form.JobId is { } jobId)
                    await starter.StartAsync(tx, new NewApplication(jobId, id, form.SourceId!.Value, form.SourceEmployeeId));
                return id;
            }));
        }
        catch
        {
            files.Delete(added);
            throw;
        }
    }

    /// <summary>
    /// People with this email or mobile. The two values stay locked until the caller commits, so two
    /// recruiters who register the same person at the same moment cannot both pass the check.
    /// </summary>
    internal async Task<List<DuplicateMatch>> FindMatchesAsync(NpgsqlTransaction tx, string? emailKey, string? mobileKey, int exceptId = 0)
    {
        var db = tx.Connection!;
        foreach (var key in new[] { emailKey, mobileKey }.OfType<string>().Order(StringComparer.Ordinal))
            await db.ExecuteAsync("SELECT pg_advisory_xact_lock(hashtextextended('candidate:' || @key, 0))", new { key }, tx);
        return (await db.QueryAsync<DuplicateMatch>("""
            SELECT c.candidate_id, c.candidate_no, c.full_name, coalesce(c.email_key = @emailKey, false) AS same_email, coalesce(c.mobile_key = @mobileKey, false) AS same_mobile,
                   EXISTS (SELECT 1 FROM candidate_profile p WHERE p.candidate_id = c.candidate_id AND p.company_id = @CompanyId) AS is_here
            FROM candidate c WHERE c.merged_into_id IS NULL AND c.candidate_id <> @exceptId AND (c.email_key = @emailKey OR c.mobile_key = @mobileKey)
            ORDER BY is_here DESC, same_email DESC, c.candidate_id
            """, new { emailKey, mobileKey, exceptId, current.CompanyId }, tx)).AsList();
    }

    /// <summary>Creates the person, or links the one who exists already. Also used by the import and by referrals.</summary>
    internal async Task<(int CandidateId, bool WasKnown)> RegisterAsync(NpgsqlTransaction tx, CandidateForm form)
    {
        var db = tx.Connection!;
        var (email, emailKey, mobile, mobileKey) = ContactRules.Check(form.Email, form.Mobile);
        var name = TextRules.Clean(form.FullName) ?? throw new BusinessRuleException("Enter the full name.", nameof(form.FullName));
        var matches = await FindMatchesAsync(tx, emailKey, mobileKey);
        var reason = CheckDuplicates(form, matches);

        // Only somebody another company knows can be taken over; a person of this company is opened instead.
        var elsewhere = reason is null ? matches.FirstOrDefault(m => !m.IsHere) : null;
        var id = elsewhere?.CandidateId ?? await db.QuerySingleAsync<int>("""
            INSERT INTO candidate (full_name, email, email_key, mobile, mobile_key, created_by_user_id) VALUES (@name, @email, @emailKey, @mobile, @mobileKey, @UserId) RETURNING candidate_id
            """, new { name, email, emailKey, mobile, mobileKey, current.UserId }, tx);
        if (elsewhere is not null) // Contact details that were missing are filled in; existing ones are not overwritten.
            await db.ExecuteAsync("""
                UPDATE candidate SET email = coalesce(email, @email), email_key = coalesce(email_key, @emailKey), mobile = coalesce(mobile, @mobile), mobile_key = coalesce(mobile_key, @mobileKey),
                       updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1
                WHERE candidate_id = @id
                """, new { id, email, emailKey, mobile, mobileKey, current.UserId }, tx);

        await CheckProfileAsync(tx, form, null, []);
        await db.ExecuteAsync("""
            INSERT INTO candidate_profile (candidate_id, company_id, current_company, current_designation, total_experience, relevant_experience, education, qualification, current_location, preferred_location,
                                           current_ctc, expected_ctc, notice_days, available_from, recruitment_source_id, source_employee_id, created_by_user_id)
            VALUES (@id, @CompanyId, @CurrentCompany, @CurrentDesignation, @TotalExperience, @RelevantExperience, @Education, @Qualification, @CurrentLocation, @PreferredLocation,
                    @CurrentCtc, @ExpectedCtc, @NoticeDays, @AvailableFrom, @SourceId, @SourceEmployeeId, @UserId)
            """, ProfileArgs(id, form), tx);
        await SaveSkillsAsync(tx, id, form.Skills);

        var title = await TitleAsync(tx, id);
        await audit.WriteAsync(tx, AuditActions.Created, Entity, id, title, current.CompanyId, []);
        await CandidateTimeline.WriteAsync(tx, current.UserId, id, current.CompanyId, null, CandidateTimeline.Candidate, elsewhere is null ? "Candidate registered" : "Candidate added from the group's records");
        if (reason is not null) await ReportDuplicatesAsync(tx, id, matches, reason);
        if (form.ConsentMethod is not null) await WriteConsentAsync(tx, id, form.ConsentMethod, form.ConsentDate ?? IndianTimeZone.Today);
        return (id, elsewhere is not null);
    }

    /// <summary>Returns the reason for a separate record, or null when there is nothing to keep apart.</summary>
    private static string? CheckDuplicates(CandidateForm form, List<DuplicateMatch> matches)
    {
        if (matches.Count == 0) return null;
        if (form.DuplicateChoice == "Separate")
            return TextRules.Clean(form.SeparateReason) ?? throw new DuplicateReasonException(matches);
        if (form.DuplicateChoice == "Use" && form.CandidateId == 0 && !matches.Any(m => m.IsHere)) return null;
        throw new DuplicateFoundException(matches);
    }

    private async Task ReportDuplicatesAsync(NpgsqlTransaction tx, int id, List<DuplicateMatch> matches, string reason)
    {
        foreach (var match in matches)
            await tx.Connection!.ExecuteAsync("""
                INSERT INTO candidate_duplicate (company_id, first_candidate_id, second_candidate_id, matched_on, reason, created_by_user_id)
                VALUES (@CompanyId, least(@id, @Other), greatest(@id, @Other), @MatchedOn, @reason, @UserId) ON CONFLICT DO NOTHING
                """, new { current.CompanyId, id, Other = match.CandidateId, match.MatchedOn, reason, current.UserId }, tx);
        await CandidateTimeline.WriteAsync(tx, current.UserId, id, current.CompanyId, null, CandidateTimeline.Candidate, "Kept separate from a similar record", reason);
    }

    private async Task<int> UpdateAsync(NpgsqlTransaction tx, CandidateForm form)
    {
        var db = tx.Connection!;
        var id = form.CandidateId;
        await db.ExecuteAsync("SELECT 1 FROM candidate WHERE candidate_id = @id FOR UPDATE", new { id }, tx);
        var old = await db.QuerySingleAsync<CandidateForm>(FormSql, new { id, current.CompanyId }, tx);
        if (old.RowVersion != form.RowVersion || old.ProfileVersion != form.ProfileVersion) throw new StaleRecordException();

        var (email, emailKey, mobile, mobileKey) = ContactRules.Check(form.Email, form.Mobile);
        var name = TextRules.Clean(form.FullName)!;
        var changes = new AuditChanges().Add("Name", old.FullName, name).Add("Email", old.Email, email).Add("Mobile", old.Mobile, mobile);
        // Only a new email or mobile can make this person look like somebody else.
        var newEmail = emailKey != ContactRules.EmailKey(old.Email) ? emailKey : null;
        var newMobile = mobileKey != ContactRules.MobileKey(old.Mobile) ? mobileKey : null;
        var matches = newEmail is null && newMobile is null ? [] : await FindMatchesAsync(tx, newEmail, newMobile, id);
        var reason = CheckDuplicates(form, matches);
        if (changes.Count > 0)
            await db.ExecuteAsync("""
                UPDATE candidate SET full_name = @name, email = @email, email_key = @emailKey, mobile = @mobile, mobile_key = @mobileKey, updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1
                WHERE candidate_id = @id
                """, new { id, name, email, emailKey, mobile, mobileKey, current.UserId }, tx);

        if (!CanSeeCtc) (form.CurrentCtc, form.ExpectedCtc) = (old.CurrentCtc, old.ExpectedCtc);
        await CheckProfileAsync(tx, form, old, changes);
        if (await SaveSkillsAsync(tx, id, form.Skills) is { } skills) changes.Add("Skills", old.Skills, skills);
        if (changes.Count == 0) return id;
        await db.ExecuteAsync("""
            UPDATE candidate_profile SET current_company = @CurrentCompany, current_designation = @CurrentDesignation, total_experience = @TotalExperience, relevant_experience = @RelevantExperience,
                   education = @Education, qualification = @Qualification, current_location = @CurrentLocation, preferred_location = @PreferredLocation, current_ctc = @CurrentCtc, expected_ctc = @ExpectedCtc,
                   notice_days = @NoticeDays, available_from = @AvailableFrom, recruitment_source_id = @SourceId, source_employee_id = @SourceEmployeeId,
                   updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1
            WHERE candidate_id = @id AND company_id = @CompanyId
            """, ProfileArgs(id, form), tx);
        await audit.WriteAsync(tx, AuditActions.Updated, Entity, id, await TitleAsync(tx, id), current.CompanyId, changes);
        await CandidateTimeline.WriteAsync(tx, current.UserId, id, current.CompanyId, null, CandidateTimeline.Candidate, "Details changed", string.Join(", ", changes.Select(c => c.Field)));
        if (reason is not null) await ReportDuplicatesAsync(tx, id, matches, reason);
        return id;
    }

    private object ProfileArgs(int id, CandidateForm f) => new
    {
        id, current.CompanyId, f.CurrentCompany, f.CurrentDesignation, f.TotalExperience, f.RelevantExperience, f.Education, f.Qualification, f.CurrentLocation, f.PreferredLocation,
        f.CurrentCtc, f.ExpectedCtc, f.NoticeDays, f.AvailableFrom, f.SourceId, f.SourceEmployeeId, current.UserId
    };

    /// <summary>Cleans the profile fields, checks the source and lists what changed. CTC values never reach the audit trail.</summary>
    private async Task CheckProfileAsync(NpgsqlTransaction tx, CandidateForm form, CandidateForm? old, AuditChanges changes)
    {
        (form.CurrentCompany, form.CurrentDesignation, form.Education) = (TextRules.Clean(form.CurrentCompany), TextRules.Clean(form.CurrentDesignation), TextRules.Clean(form.Education));
        (form.Qualification, form.CurrentLocation, form.PreferredLocation) = (TextRules.Clean(form.Qualification), TextRules.Clean(form.CurrentLocation), TextRules.Clean(form.PreferredLocation));
        form.SourceEmployeeId = await SourceRules.CheckAsync(tx, current.CompanyId, form.SourceId, form.SourceEmployeeId, old?.SourceId, old?.SourceEmployeeId);
        changes.Add("Current company", old?.CurrentCompany, form.CurrentCompany).Add("Current designation", old?.CurrentDesignation, form.CurrentDesignation)
            .Add("Total experience", Money.Plain(old?.TotalExperience), Money.Plain(form.TotalExperience)).Add("Relevant experience", Money.Plain(old?.RelevantExperience), Money.Plain(form.RelevantExperience))
            .Add("Education", old?.Education, form.Education).Add("Qualifications", old?.Qualification, form.Qualification)
            .Add("Current location", old?.CurrentLocation, form.CurrentLocation).Add("Preferred location", old?.PreferredLocation, form.PreferredLocation)
            .Add("Notice period", old?.NoticeDays, form.NoticeDays).Add("Available from", old?.AvailableFrom, form.AvailableFrom);
        if (old?.CurrentCtc != form.CurrentCtc) changes.Add("Current CTC", null, "Changed");
        if (old?.ExpectedCtc != form.ExpectedCtc) changes.Add("Expected CTC", null, "Changed");
        if (old?.SourceId != form.SourceId || old?.SourceEmployeeId != form.SourceEmployeeId) changes.Add("Source", null, "Changed");
    }

    /// <summary>
    /// Skills are typed as words. Known ones are reused whatever their capitals; new ones join the skill
    /// list of this company, where they can be tidied up. Returns the new text when something changed.
    /// </summary>
    private async Task<string?> SaveSkillsAsync(NpgsqlTransaction tx, int id, string? text)
    {
        var db = tx.Connection!;
        var names = (text ?? "").Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(TextRules.Clean).OfType<string>().DistinctBy(s => s.ToLowerInvariant()).ToArray();
        if (names.Length > 50) throw new BusinessRuleException("Enter at most 50 skills.", nameof(CandidateForm.Skills));
        if (names.FirstOrDefault(n => n.Length > 80) is not null) throw new BusinessRuleException("A skill can have at most 80 characters. Separate skills with commas.", nameof(CandidateForm.Skills));
        await db.ExecuteAsync("""
            INSERT INTO skill_master (company_id, skill_code, skill_name, created_by_user_id)
            SELECT @CompanyId, 'SK-' || upper(left(md5(lower(n)), 12)), n, @UserId FROM unnest(@names) n
            WHERE NOT EXISTS (SELECT 1 FROM skill_master s WHERE lower(s.skill_name) = lower(n) AND (s.company_id IS NULL OR s.company_id = @CompanyId))
            ON CONFLICT DO NOTHING
            """, new { current.CompanyId, names, current.UserId }, tx);
        var wanted = (await db.QueryAsync<int>("""
            SELECT DISTINCT ON (lower(skill_name)) skill_id FROM skill_master
            WHERE lower(skill_name) = ANY(@Lower) AND (company_id IS NULL OR company_id = @CompanyId) ORDER BY lower(skill_name), company_id NULLS FIRST
            """, new { Lower = names.Select(n => n.ToLowerInvariant()).ToArray(), current.CompanyId }, tx)).ToArray();
        var changed = await db.ExecuteAsync("DELETE FROM candidate_skill WHERE candidate_id = @id AND company_id = @CompanyId AND skill_id <> ALL(@wanted)", new { id, current.CompanyId, wanted }, tx)
            + await db.ExecuteAsync("INSERT INTO candidate_skill (candidate_id, company_id, skill_id) SELECT @id, @CompanyId, unnest(@wanted) ON CONFLICT DO NOTHING", new { id, current.CompanyId, wanted }, tx);
        return changed > 0 ? string.Join(", ", names.Order(StringComparer.OrdinalIgnoreCase)) : null;
    }

    private static Task<string> TitleAsync(NpgsqlTransaction tx, int id) => tx.Connection!.QuerySingleAsync<string>("SELECT candidate_no || ' · ' || full_name FROM candidate WHERE candidate_id = @id", new { id }, tx);

    // ---------------------------------------------------------------- resumes
    /// <summary>Adds a new version. Earlier versions are kept, because decisions were made on them.</summary>
    public async Task UploadResumeAsync(int id, UploadedFile file)
    {
        await DemandVisibleAsync(id, Permissions.CandidatesManage);
        Guid? added = null;
        try { await database.InTransactionAsync(async tx => { added = await AddResumeAsync(tx, id, file); }); }
        catch
        {
            files.Delete(added);
            throw;
        }
    }

    internal async Task<Guid> AddResumeAsync(NpgsqlTransaction tx, int id, UploadedFile file)
    {
        var db = tx.Connection!;
        await db.ExecuteAsync("SELECT 1 FROM candidate_profile WHERE candidate_id = @id AND company_id = @CompanyId FOR UPDATE", new { id, current.CompanyId }, tx); // One upload at a time gets the next number.
        var fileId = await files.SaveAsync(tx, current.CompanyId, file);
        try
        {
            string? text;
            var type = await db.QuerySingleAsync<string>("SELECT content_type FROM stored_file WHERE file_id = @fileId", new { fileId }, tx);
            await using (var content = files.Open(fileId)) text = ResumeText.Extract(content, type);
            await db.ExecuteAsync("UPDATE candidate_resume SET is_current = false WHERE candidate_id = @id AND company_id = @CompanyId AND is_current", new { id, current.CompanyId }, tx);
            var version = await db.QuerySingleAsync<int>("""
                INSERT INTO candidate_resume (candidate_id, company_id, version_no, file_id, extracted_text, uploaded_by_user_id)
                VALUES (@id, @CompanyId, (SELECT coalesce(max(version_no), 0) + 1 FROM candidate_resume WHERE candidate_id = @id AND company_id = @CompanyId), @fileId, @text, @UserId) RETURNING version_no
                """, new { id, current.CompanyId, fileId, text, current.UserId }, tx);
            await CandidateTimeline.WriteAsync(tx, current.UserId, id, current.CompanyId, null, CandidateTimeline.Resume, version == 1 ? "Resume uploaded" : $"Resume version {version} uploaded", file.FileName);
            await audit.WriteAsync(tx, AuditActions.Updated, Entity, id, await TitleAsync(tx, id), current.CompanyId, new AuditChanges().Add("Resume", null, $"Version {version}"));
            return fileId;
        }
        catch
        {
            files.Delete(fileId); // The caller never learns the id when this fails.
            throw;
        }
    }

    public async Task<(Stream Content, StoredFile File)> OpenResumeAsync(int id, int resumeId, CancellationToken ct = default)
    {
        await DemandVisibleAsync(id, Permissions.CandidatesView, ct);
        return await OpenResumeAsync(id, current.CompanyId, resumeId, ct);
    }

    /// <summary>The caller has checked access to the candidate or to an application of theirs.</summary>
    internal async Task<(Stream Content, StoredFile File)> OpenResumeAsync(int id, int companyId, int? resumeId, CancellationToken ct)
    {
        var file = await database.QuerySingleOrDefaultAsync<StoredFile>("""
            SELECT f.* FROM candidate_resume r JOIN stored_file f USING (file_id) WHERE r.candidate_id = @id AND r.company_id = @companyId AND (r.resume_id = @resumeId OR (@resumeId::int IS NULL AND r.is_current))
            """, new { id, companyId, resumeId }, ct) ?? throw new RecordNotFoundException();
        return (files.Open(file.FileId), file);
    }

    /// <summary>The words of a Word resume, which a browser cannot show itself.</summary>
    public async Task<string?> ResumeTextAsync(int id, int resumeId, CancellationToken ct = default)
    {
        await DemandVisibleAsync(id, Permissions.CandidatesView, ct);
        return await ResumeTextAsync(id, current.CompanyId, resumeId, ct);
    }

    internal Task<string?> ResumeTextAsync(int id, int companyId, int resumeId, CancellationToken ct) => database.QuerySingleOrDefaultAsync<string?>(
        "SELECT extracted_text FROM candidate_resume WHERE candidate_id = @id AND company_id = @companyId AND resume_id = @resumeId", new { id, companyId, resumeId }, ct);

    // ---------------------------------------------------------------- consent and notes
    public async Task RecordConsentAsync(ConsentForm form)
    {
        await DemandVisibleAsync(form.CandidateId, Permissions.CandidatesManage);
        await DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx => { await WriteConsentAsync(tx, form.CandidateId, form.Method!, form.GivenOn!.Value); return true; }));
    }

    private async Task WriteConsentAsync(NpgsqlTransaction tx, int id, string method, DateOnly givenOn)
    {
        if (!ConsentMethods.Labels.TryGetValue(method, out var label)) throw new BusinessRuleException("Choose how the consent was received.", "Method");
        if (givenOn > IndianTimeZone.Today) throw new BusinessRuleException("The date cannot be in the future.", "GivenOn");
        var version = await tx.Connection!.QuerySingleAsync<int>("""
            WITH n AS (SELECT notice_id, version_no FROM privacy_notice ORDER BY version_no DESC LIMIT 1),
                 c AS (INSERT INTO candidate_consent (candidate_id, company_id, notice_id, method, given_on, recorded_by_user_id) SELECT @id, @CompanyId, notice_id, @method, @givenOn, @UserId FROM n)
            SELECT version_no FROM n
            """, new { id, current.CompanyId, method, givenOn, current.UserId }, tx);
        await CandidateTimeline.WriteAsync(tx, current.UserId, id, current.CompanyId, null, CandidateTimeline.Consent, "Consent recorded", $"{label}, {givenOn:dd MMM yyyy}, privacy notice version {version}");
        await audit.WriteAsync(tx, AuditActions.Updated, Entity, id, await TitleAsync(tx, id), current.CompanyId, new AuditChanges().Add("Consent", null, label));
    }

    public async Task WithdrawConsentAsync(int id, string? reason)
    {
        await DemandVisibleAsync(id, Permissions.CandidatesManage);
        var why = TextRules.Clean(reason) ?? throw new BusinessRuleException("Enter the reason.", "Reason");
        await database.InTransactionAsync(async tx =>
        {
            var changed = await tx.Connection!.ExecuteAsync("""
                UPDATE candidate_consent SET withdrawn_on = now(), withdrawn_reason = @why, withdrawn_by_user_id = @UserId WHERE candidate_id = @id AND company_id = @CompanyId AND withdrawn_on IS NULL
                """, new { id, current.CompanyId, why, current.UserId }, tx);
            if (changed == 0) throw new BusinessRuleException("There is no consent to withdraw. Reload the page.");
            await CandidateTimeline.WriteAsync(tx, current.UserId, id, current.CompanyId, null, CandidateTimeline.Consent, "Consent withdrawn", why);
            await audit.WriteAsync(tx, AuditActions.Updated, Entity, id, await TitleAsync(tx, id), current.CompanyId, new AuditChanges().Add("Consent", "Given", "Withdrawn"));
        });
    }

    public async Task AddNoteAsync(int id, string? note)
    {
        await DemandVisibleAsync(id, Permissions.CandidatesManage);
        var text = TextRules.Multiline(note) ?? throw new BusinessRuleException("Write the note.", "Note");
        if (text.Length > 2000) throw new BusinessRuleException("Use at most 2,000 characters.", "Note");
        await database.InTransactionAsync(tx => CandidateTimeline.WriteAsync(tx, current.UserId, id, current.CompanyId, null, CandidateTimeline.Note, "Note", text));
    }
}

/// <summary>Someone chose "different person" but gave no reason. The choices are shown again with the message on the field.</summary>
public sealed class DuplicateReasonException(IReadOnlyList<DuplicateMatch> matches) : BusinessRuleException("Explain why this is a different person.", "SeparateReason")
{
    public IReadOnlyList<DuplicateMatch> Matches { get; } = matches;
}

public static class SourceRules
{
    /// <summary>
    /// The source must be usable by the company. A referral and an internal candidate need the employee;
    /// for any other source an employee makes no sense and is dropped. Returns the employee to store.
    /// </summary>
    public static async Task<int?> CheckAsync(NpgsqlTransaction tx, int companyId, int? sourceId, int? employeeId, int? oldSourceId = null, int? oldEmployeeId = null)
    {
        var db = tx.Connection!;
        var source = await db.QuerySingleOrDefaultAsync<(string Code, bool IsActive)?>("""
            SELECT recruitment_source_code, is_active FROM recruitment_source_master WHERE recruitment_source_id = @sourceId AND (company_id IS NULL OR company_id = @companyId)
            """, new { sourceId, companyId }, tx);
        if (source is null || (!source.Value.IsActive && sourceId != oldSourceId)) throw new BusinessRuleException("Choose an active source.", "SourceId");
        if (source.Value.Code is not (SourceCodes.Referral or SourceCodes.Internal)) return null;
        if (employeeId is null) throw new BusinessRuleException(source.Value.Code == SourceCodes.Referral ? "Choose who referred this person." : "Choose the employee who applies.", "SourceEmployeeId");
        if (employeeId != oldEmployeeId && !await db.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM employee_master WHERE employee_id = @employeeId AND company_id = @companyId AND is_active)", new { employeeId, companyId }, tx))
            throw new BusinessRuleException("Choose an active employee of this company.", "SourceEmployeeId");
        return employeeId;
    }
}
