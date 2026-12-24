using RMS.Dapper;

namespace RMS.Libraries.Interviews;

/// <summary>Loads rounds with interviews, panels and feedback. Callers have checked access to the applications.</summary>
public static class InterviewReader
{
    private const string InterviewSql = "SELECT i.*, r.round_name, r.round_type FROM interview i JOIN application_round r USING (round_id)";

    /// <summary>
    /// readerEmployeeId: feedback of other panel members stays hidden from an interviewer who has not given
    /// their own yet, so opinions are formed independently.
    /// </summary>
    public static async Task<ILookup<int, RoundRow>> RoundsAsync(DapperRepository database, int[] applicationIds, int? readerEmployeeId, CancellationToken ct)
    {
        var rounds = await database.QueryAsync<RoundRow>("SELECT * FROM application_round WHERE application_id = ANY(@applicationIds) ORDER BY application_id, line_no", new { applicationIds }, ct);
        var interviews = await database.QueryAsync<InterviewRow>(InterviewSql + " WHERE i.application_id = ANY(@applicationIds) ORDER BY i.interview_id DESC", new { applicationIds }, ct);
        await FillAsync(database, interviews, readerEmployeeId, ct);
        var byRound = interviews.ToLookup(i => i.RoundId);
        foreach (var round in rounds) round.Interviews = [.. byRound[round.RoundId]];
        return rounds.ToLookup(r => r.ApplicationId);
    }

    public static async Task FillAsync(DapperRepository database, IReadOnlyList<InterviewRow> interviews, int? readerEmployeeId, CancellationToken ct)
    {
        var ids = interviews.Select(i => i.InterviewId).ToArray();
        if (ids.Length == 0) return;
        var panel = await database.QueryAsync<PanelRow>("""
            SELECT p.interview_id, p.interviewer_id, p.is_mandatory, w.employee_id, e.employee_name, f.feedback_id, f.recommendation, f.strengths, f.concerns, f.comments, f.submitted_on
            FROM interview_panel p JOIN interviewer w USING (interviewer_id) JOIN employee_master e USING (employee_id) LEFT JOIN interview_feedback f ON f.interview_id = p.interview_id AND f.interviewer_id = p.interviewer_id
            WHERE p.interview_id = ANY(@ids) ORDER BY e.employee_name
            """, new { ids }, ct);
        var scores = (await database.QueryAsync<ScoreRow>("SELECT * FROM interview_feedback_score WHERE feedback_id = ANY(@Ids) ORDER BY evaluation_criterion_id",
            new { Ids = panel.Where(p => p.FeedbackId is not null).Select(p => p.FeedbackId!.Value).ToArray() }, ct)).ToLookup(s => s.FeedbackId);
        var changes = (await database.QueryAsync<InterviewChangeRow>("SELECT c.*, u.full_name AS user_name FROM interview_change c JOIN user_master u ON u.user_id = c.created_by_user_id WHERE c.interview_id = ANY(@ids) ORDER BY c.change_id DESC", new { ids }, ct)).ToLookup(c => c.InterviewId);
        var byInterview = panel.ToLookup(p => p.InterviewId);
        foreach (var interview in interviews)
        {
            interview.Changes = [.. changes[interview.InterviewId]];
            interview.Panel = [.. byInterview[interview.InterviewId]];
            var owes = interview.Status == "Scheduled" && readerEmployeeId is not null && interview.Panel.Any(p => p.EmployeeId == readerEmployeeId && p.FeedbackId is null);
            foreach (var member in interview.Panel.Where(p => p.FeedbackId is not null))
            {
                if (owes) (member.IsHidden, member.Recommendation, member.Strengths, member.Concerns, member.Comments) = (true, null, null, null, null);
                else member.Scores = [.. scores[member.FeedbackId!.Value]];
            }
        }
    }
}
