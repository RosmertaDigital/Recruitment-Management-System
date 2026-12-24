using Dapper;
using Npgsql;
using RMS.Dapper;

namespace RMS.Libraries.Candidates;

/// <summary>
/// The activity history of a candidate and of each application. Everybody who may open the record reads
/// it, so it never contains CTC, findings of a verification or what an interviewer wrote. User 0 is the candidate, or RMS itself.
/// </summary>
public static class CandidateTimeline
{
    public const string Candidate = "Candidate";
    public const string Resume = "Resume";
    public const string Consent = "Consent";
    public const string Note = "Note";
    public const string Stage = "Stage";
    public const string Screening = "Screening";
    public const string Interview = "Interview";
    public const string Feedback = "Feedback";
    public const string Selection = "Selection";
    public const string Override = "Override";
    public const string Assignment = "Assignment";
    public const string Document = "Document";
    public const string Salary = "Salary";
    public const string Hiring = "Hiring";
    public const string Offer = "Offer";
    public const string Verification = "Verification";
    public const string Joining = "Joining";

    public static Task WriteAsync(NpgsqlTransaction tx, int userId, int candidateId, int companyId, int? applicationId, string type, string title, string? detail = null, string? from = null, string? to = null) =>
        tx.Connection!.ExecuteAsync("""
            INSERT INTO candidate_event (candidate_id, company_id, application_id, event_type, title, detail, from_status, to_status, created_by_user_id)
            VALUES (@candidateId, @companyId, @applicationId, @type, @title, @detail, @from, @to, @userId)
            """, new { candidateId, companyId, applicationId, type, title, detail, from, to, userId = userId == 0 ? (int?)null : userId }, tx);

    private const string Columns = """
        SELECT e.event_id, e.event_type, e.title, e.detail, e.created_on, coalesce(u.full_name, CASE e.event_type WHEN 'Document' THEN 'Candidate' ELSE 'RMS' END) AS user_name, a.application_no
        FROM candidate_event e LEFT JOIN user_master u ON u.user_id = e.created_by_user_id LEFT JOIN application a ON a.application_id = e.application_id
        """;

    /// <summary>What happened to the person, and to the given applications only.</summary>
    public static Task<List<TimelineEvent>> ForCandidateAsync(DapperRepository database, int candidateId, int companyId, int[] applicationIds, CancellationToken ct) =>
        database.QueryAsync<TimelineEvent>(Columns + """

            WHERE e.candidate_id = @candidateId AND e.company_id = @companyId AND (e.application_id IS NULL OR e.application_id = ANY(@applicationIds)) ORDER BY e.event_id DESC LIMIT 200
            """, new { candidateId, companyId, applicationIds }, ct);

    /// <summary>The application itself, and resumes and consent of the person behind it.</summary>
    public static Task<List<TimelineEvent>> ForApplicationAsync(DapperRepository database, int applicationId, CancellationToken ct) =>
        database.QueryAsync<TimelineEvent>(Columns + """

            JOIN application x ON x.application_id = @applicationId
            WHERE e.application_id = x.application_id OR (e.candidate_id = x.candidate_id AND e.company_id = x.company_id AND e.application_id IS NULL AND e.event_type IN ('Candidate', 'Resume', 'Consent'))
            ORDER BY e.event_id DESC LIMIT 300
            """, new { applicationId }, ct);
}
