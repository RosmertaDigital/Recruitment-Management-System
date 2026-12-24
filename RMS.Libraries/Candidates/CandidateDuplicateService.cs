using Dapper;
using Npgsql;
using RMS.Dapper;
using RMS.Libraries.Audit;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;

namespace RMS.Libraries.Candidates;

/// <summary>Records that share an email or mobile and were kept apart, until an authorized person decides about them.</summary>
public sealed class CandidateDuplicateService(DapperRepository database, AuditService audit, CurrentUser current)
{
    public Task<int> OpenCountAsync(CancellationToken ct = default) => !current.Can(Permissions.CandidatesResolve) ? Task.FromResult(0)
        : database.QuerySingleOrDefaultAsync<int>("SELECT count(*) FROM candidate_duplicate WHERE company_id = @CompanyId AND status = 'Open'", new { current.CompanyId }, ct);

    public async Task<List<DuplicateRow>> ListAsync(CancellationToken ct = default)
    {
        current.Demand(Permissions.CandidatesResolve, current.CompanyId);
        var rows = await database.QueryAsync<DuplicateRow>("""
            SELECT d.*, u.full_name AS reported_by FROM candidate_duplicate d JOIN user_master u ON u.user_id = d.created_by_user_id WHERE d.company_id = @CompanyId AND d.status = 'Open' ORDER BY d.duplicate_id LIMIT 100
            """, new { current.CompanyId }, ct);
        // The profile and the application count are this company's own. About the other companies only the person is shown.
        var people = (await database.QueryAsync<DuplicatePerson>("""
            SELECT c.candidate_id, c.candidate_no, c.full_name, c.email, c.mobile, c.created_on, p.current_company, p.current_designation, p.candidate_id IS NOT NULL AS is_here,
                   (SELECT count(*) FROM application a WHERE a.candidate_id = c.candidate_id AND a.company_id = @CompanyId)::int AS applications
            FROM candidate c LEFT JOIN candidate_profile p ON p.candidate_id = c.candidate_id AND p.company_id = @CompanyId WHERE c.candidate_id = ANY(@Ids)
            """, new { current.CompanyId, Ids = rows.SelectMany(r => new[] { r.FirstCandidateId, r.SecondCandidateId }).Distinct().ToArray() }, ct)).ToDictionary(p => p.CandidateId);
        foreach (var row in rows) (row.First, row.Second) = (people[row.FirstCandidateId], people[row.SecondCandidateId]);
        return rows;
    }

    public Task DecideAsync(DuplicateDecisionForm form)
    {
        current.Demand(Permissions.CandidatesResolve, current.CompanyId);
        var note = TextRules.Clean(form.Note);
        return database.InTransactionAsync(async tx =>
        {
            var db = tx.Connection!;
            var pair = await db.QuerySingleOrDefaultAsync<(int First, int Second, string Status)?>(
                "SELECT first_candidate_id, second_candidate_id, status FROM candidate_duplicate WHERE duplicate_id = @DuplicateId AND company_id = @CompanyId FOR UPDATE", new { form.DuplicateId, current.CompanyId }, tx) ?? throw new RecordNotFoundException();
            if (pair.Status != "Open") throw new BusinessRuleException("Someone else has already decided this. Reload the page.");
            if (form.KeepCandidateId is { } keep)
            {
                if (keep != pair.First && keep != pair.Second) throw new RecordNotFoundException();
                await MergeAsync(tx, keep, keep == pair.First ? pair.Second : pair.First);
            }
            await db.ExecuteAsync("UPDATE candidate_duplicate SET status = @Status, decided_on = now(), decided_by_user_id = @UserId, decision_note = @note WHERE duplicate_id = @DuplicateId",
                new { Status = form.KeepCandidateId is null ? "Different" : "Merged", current.UserId, note, form.DuplicateId }, tx);
        });
    }

    /// <summary>
    /// Everything of the second record moves to the first, in every company. The second keeps its own
    /// profile rows as a trace, but is no longer found anywhere.
    /// </summary>
    private async Task MergeAsync(NpgsqlTransaction tx, int keep, int drop)
    {
        var db = tx.Connection!;
        var people = (await db.QueryAsync<(int Id, string Title, int? Merged)>("SELECT candidate_id, candidate_no || ' · ' || full_name, merged_into_id FROM candidate WHERE candidate_id = ANY(@Ids) ORDER BY candidate_id FOR UPDATE", new { Ids = new[] { keep, drop } }, tx)).ToDictionary(p => p.Id);
        if (people.Values.Any(p => p.Merged is not null)) throw new BusinessRuleException("One of these records was already merged. Reload the page.");
        var both = await db.QuerySingleOrDefaultAsync<string?>("""
            SELECT j.job_no || ' · ' || j.job_title FROM application a JOIN application b ON b.job_id = a.job_id AND b.candidate_id = @drop JOIN job j ON j.job_id = a.job_id WHERE a.candidate_id = @keep LIMIT 1
            """, new { keep, drop }, tx);
        if (both is not null) throw new BusinessRuleException($"Both records have applied for {both}. A job holds each person once, so they cannot be merged. Choose Different people and explain it in the note.");

        var args = new { keep, drop, current.UserId };
        // A company that knew only the second record now knows the first; where both exist, gaps are filled.
        await db.ExecuteAsync("""
            INSERT INTO candidate_profile (candidate_id, company_id, current_company, current_designation, total_experience, relevant_experience, education, qualification, current_location, preferred_location,
                                           current_ctc, expected_ctc, notice_days, available_from, recruitment_source_id, source_employee_id, created_on, created_by_user_id)
            SELECT @keep, company_id, current_company, current_designation, total_experience, relevant_experience, education, qualification, current_location, preferred_location,
                   current_ctc, expected_ctc, notice_days, available_from, recruitment_source_id, source_employee_id, created_on, created_by_user_id
            FROM candidate_profile WHERE candidate_id = @drop
            ON CONFLICT (candidate_id, company_id) DO UPDATE SET
                current_company = coalesce(candidate_profile.current_company, excluded.current_company), current_designation = coalesce(candidate_profile.current_designation, excluded.current_designation),
                total_experience = coalesce(candidate_profile.total_experience, excluded.total_experience),
                relevant_experience = CASE WHEN candidate_profile.total_experience IS NULL THEN excluded.relevant_experience ELSE candidate_profile.relevant_experience END,
                education = coalesce(candidate_profile.education, excluded.education), qualification = coalesce(candidate_profile.qualification, excluded.qualification),
                current_location = coalesce(candidate_profile.current_location, excluded.current_location), preferred_location = coalesce(candidate_profile.preferred_location, excluded.preferred_location),
                current_ctc = coalesce(candidate_profile.current_ctc, excluded.current_ctc), expected_ctc = coalesce(candidate_profile.expected_ctc, excluded.expected_ctc),
                notice_days = coalesce(candidate_profile.notice_days, excluded.notice_days), available_from = coalesce(candidate_profile.available_from, excluded.available_from),
                updated_on = now(), updated_by_user_id = @UserId, row_version = candidate_profile.row_version + 1;
            INSERT INTO candidate_skill (candidate_id, company_id, skill_id) SELECT @keep, company_id, skill_id FROM candidate_skill WHERE candidate_id = @drop ON CONFLICT DO NOTHING;
            UPDATE application SET candidate_id = @keep WHERE candidate_id = @drop;
            UPDATE candidate_event SET candidate_id = @keep WHERE candidate_id = @drop;
            UPDATE candidate_resume r SET candidate_id = @keep, version_no = r.version_no + coalesce((SELECT max(k.version_no) FROM candidate_resume k WHERE k.candidate_id = @keep AND k.company_id = r.company_id), 0),
                   is_current = r.is_current AND NOT EXISTS (SELECT 1 FROM candidate_resume k WHERE k.candidate_id = @keep AND k.company_id = r.company_id AND k.is_current)
            WHERE r.candidate_id = @drop;
            UPDATE candidate_consent n SET candidate_id = @keep WHERE n.candidate_id = @drop
               AND (n.withdrawn_on IS NOT NULL OR NOT EXISTS (SELECT 1 FROM candidate_consent k WHERE k.candidate_id = @keep AND k.company_id = n.company_id AND k.withdrawn_on IS NULL));
            """, args, tx);
        await db.ExecuteAsync("""
            UPDATE candidate SET merged_into_id = @keep, updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1 WHERE candidate_id = @drop OR merged_into_id = @drop;
            UPDATE candidate k SET email = coalesce(k.email, d.email), email_key = coalesce(k.email_key, d.email_key), mobile = coalesce(k.mobile, d.mobile), mobile_key = coalesce(k.mobile_key, d.mobile_key),
                   updated_on = now(), updated_by_user_id = @UserId, row_version = k.row_version + 1 FROM candidate d WHERE k.candidate_id = @keep AND d.candidate_id = @drop;
            INSERT INTO candidate_duplicate (company_id, first_candidate_id, second_candidate_id, matched_on, reason, created_by_user_id)
            SELECT o.company_id, least(@keep, o.other), greatest(@keep, o.other), o.matched_on, o.reason, o.created_by_user_id
            FROM (SELECT x.*, CASE WHEN x.first_candidate_id = @drop THEN x.second_candidate_id ELSE x.first_candidate_id END AS other FROM candidate_duplicate x WHERE x.status = 'Open' AND @drop IN (x.first_candidate_id, x.second_candidate_id)) o
            WHERE o.other <> @keep ON CONFLICT DO NOTHING;
            UPDATE candidate_duplicate SET status = 'Merged', decided_on = now(), decided_by_user_id = @UserId, decision_note = 'Settled by another merge' WHERE status = 'Open' AND @drop IN (first_candidate_id, second_candidate_id);
            """, args, tx);
        var companies = await db.QueryAsync<int>("SELECT company_id FROM candidate_profile WHERE candidate_id = @keep", new { keep }, tx);
        foreach (var companyId in companies)
        {
            await CandidateTimeline.WriteAsync(tx, current.UserId, keep, companyId, null, CandidateTimeline.Candidate, "Merged with a duplicate record", people[drop].Title.Split(" · ")[0]);
            await audit.WriteAsync(tx, "Merged", CandidateService.Entity, keep, people[keep].Title, companyId, new AuditChanges().Add("Duplicate record", people[drop].Title, null));
        }
    }
}
