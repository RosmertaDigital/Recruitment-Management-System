using RMS.Libraries.Applications;
using RMS.Libraries.Shared.Security;

namespace RMS.Libraries.Reports;

/// <summary>
/// Every report of the MIS. A report is its columns and one query; the page, the chart, the totals and the Excel file are the same for all.
/// @Since and @Until are moments, @From and @To are days in India. @Companies are those the reader asked for and may see;
/// in @WholeCompanies all departments count, in the others only @Departments.
/// </summary>
public static class ReportDefinitions
{
    internal const string Requisitions = "r.company_id = ANY(@Companies) AND (r.company_id = ANY(@WholeCompanies) OR r.department_id = ANY(@Departments))";
    // Two companies may have a department with the same name.
    private const string Department = "CASE WHEN cardinality(@Companies) > 1 THEN (SELECT k.company_code FROM company_master k WHERE k.company_id = d.company_id) || ', ' || d.department_name ELSE d.department_name END";
    private const string ApplicationJoin = "FROM application a JOIN job j ON j.job_id = a.job_id JOIN requisition r ON r.requisition_id = j.requisition_id";
    private const string AppliedInPeriod = $"{Requisitions} AND a.applied_on >= @Since AND a.applied_on < @Until";
    private const string IndiaDay = "AT TIME ZONE 'Asia/Kolkata')::date";
    private const string CostScope = "x.company_id = ANY(@Companies) AND x.removed_on IS NULL AND x.cost_date BETWEEN @From AND @To AND (x.company_id = ANY(@WholeCompanies) OR r.department_id = ANY(@Departments))";

    private static readonly IReadOnlyDictionary<string, string> StageNames = ApplicationStatus.Display.ToDictionary(d => d.Key, d => d.Value.Text);
    private static readonly IReadOnlyDictionary<string, string> Bands = new Dictionary<string, string> { ["E"] = "E band", ["M"] = "M band", ["-"] = "No band" };
    private static ReportColumn Text(string name, IReadOnlyDictionary<string, string>? names = null) => new(name, ColumnKind.Text, Names: names);
    private static ReportColumn Count(string name) => new(name, HasTotal: true);
    private static ReportColumn Amount(string name) => new(name, ColumnKind.Money, HasTotal: true);
    private static ReportColumn Share(string name, string part, string whole) => new(name, ColumnKind.Percent, Of: (part, whole));

    public static readonly ReportDefinition[] All =
    [
        new(Companies, "Companies side by side", "Approved positions of each company: filled, offered and still open.",
            [Text("Company"), Count("Approved"), Count("Joined"), Count("Offer accepted"), Count("Open"), Count("Closed"), Share("Filled", "Joined", "Approved")],
            $"""
            SELECT k.company_name, count(*), count(*) FILTER (WHERE v.status = 'Filled'), count(*) FILTER (WHERE v.status = 'Reserved'), count(*) FILTER (WHERE v.status = 'Open'), count(*) FILTER (WHERE v.status = 'Closed')
            FROM vacancy v JOIN requisition r ON r.requisition_id = v.requisition_id JOIN company_master k ON k.company_id = r.company_id
            WHERE {Requisitions} AND r.approved_on >= @Since AND r.approved_on < @Until GROUP BY k.company_id, k.company_name ORDER BY 2 DESC, 1
            """)
        {
            Period = "Requisitions approved", Note = "Closed means that the position is no longer needed.",
            Chart = r => new("Positions by company", r.Labels("Company"), [r.Series("Joined"), r.Series("Offer accepted"), r.Series("Open"), r.Series("Closed")], Stacked: true)
        },

        new("vacancies", "Vacancies", "Approved positions by department: filled, offered and still open.",
            [Text("Department"), Count("Approved"), Count("Joined"), Count("Offer accepted"), Count("Open"), Count("Closed"), Share("Filled", "Joined", "Approved")],
            $"""
            SELECT {Department}, count(*), count(*) FILTER (WHERE v.status = 'Filled'), count(*) FILTER (WHERE v.status = 'Reserved'), count(*) FILTER (WHERE v.status = 'Open'), count(*) FILTER (WHERE v.status = 'Closed')
            FROM vacancy v JOIN requisition r ON r.requisition_id = v.requisition_id JOIN department_master d ON d.department_id = r.department_id
            WHERE {Requisitions} AND r.approved_on >= @Since AND r.approved_on < @Until GROUP BY d.department_id, d.department_name ORDER BY 2 DESC, 1
            """)
        {
            Period = "Requisitions approved", Note = "Closed means that the position is no longer needed.",
            Chart = r => new("Positions by department", r.Labels("Department"), [r.Series("Joined"), r.Series("Offer accepted"), r.Series("Open"), r.Series("Closed")], Stacked: true)
        },

        new("ageing", "Requisition ageing", "Approved requisitions with open positions, the oldest first.",
            [Text("Requisition"), Text("Position"), Text("Department"), Text("Grade"), new("Approved", ColumnKind.Date), new("Age in days"), Count("Open"), Count("Offer accepted"), Count("Active applications")],
            $"""
            SELECT r.requisition_no, s.designation_name, {Department}, g.grade_code, (r.approved_on {IndiaDay}, @Today - (r.approved_on {IndiaDay}, x.open, x.reserved,
                   (SELECT count(*) FROM job j JOIN application a USING (job_id) WHERE j.requisition_id = r.requisition_id AND a.status NOT IN ('Rejected', 'Withdrawn', 'Joined'))
            FROM requisition r JOIN designation_master s ON s.designation_id = r.designation_id JOIN department_master d ON d.department_id = r.department_id LEFT JOIN grade_master g ON g.grade_id = r.grade_id
            CROSS JOIN LATERAL (SELECT count(*) FILTER (WHERE v.status = 'Open') AS open, count(*) FILTER (WHERE v.status = 'Reserved') AS reserved FROM vacancy v WHERE v.requisition_id = r.requisition_id) x
            WHERE {Requisitions} AND r.status IN ('Approved', 'PartlyClosed') AND x.open > 0 ORDER BY r.approved_on, r.requisition_id
            """)
        {
            Note = "The age counts from the final approval of the requisition until today.",
            Chart = r =>
            {
                var limits = r.AgeingDays;
                var labels = limits.Select((to, i) => $"{(i == 0 ? 0 : limits[i - 1] + 1)} to {to} days").Append($"Over {limits[^1]} days").ToList();
                var open = new decimal[labels.Count];
                foreach (var row in r.Items) open[Array.FindIndex(limits, l => r.Number(row, "Age in days") <= l) is var i and >= 0 ? i : limits.Length] += r.Number(row, "Open");
                return new("Open positions by age", labels, [new("Open positions", open)]);
            }
        },

        new("grades", "Closure by grade", "How many positions of each grade are filled, and how long that took.",
            [Text("Band", Bands), Text("Grade"), Count("Approved"), Count("Joined"), Count("Offer accepted"), Count("Open"), Count("Closed"), Share("Filled", "Joined", "Approved"), new("Days to fill", ColumnKind.Days)],
            $"""
            SELECT coalesce(g.grade_band, '-'), coalesce(g.grade_code, 'No grade'), count(*), count(*) FILTER (WHERE v.status = 'Filled'), count(*) FILTER (WHERE v.status = 'Reserved'), count(*) FILTER (WHERE v.status = 'Open'), count(*) FILTER (WHERE v.status = 'Closed'),
                   avg(n.joined_on - (r.approved_on {IndiaDay})
            FROM vacancy v JOIN requisition r ON r.requisition_id = v.requisition_id LEFT JOIN grade_master g ON g.grade_id = r.grade_id
            LEFT JOIN application a ON a.vacancy_id = v.vacancy_id AND a.status = 'Joined' LEFT JOIN joining n ON n.application_id = a.application_id AND n.status = 'Joined'
            WHERE {Requisitions} AND r.approved_on >= @Since AND r.approved_on < @Until GROUP BY g.grade_band, g.grade_code ORDER BY g.grade_band NULLS LAST, g.grade_code NULLS LAST
            """)
        {
            Period = "Requisitions approved", Note = "Days to fill is the average time from the approval of the requisition to the first working day.",
            Chart = r =>
            {
                var bands = r.Items.GroupBy(x => r.Text(x, "Band")).ToList();
                ChartSeries Sum(string name) => new(name, bands.Select(b => b.Sum(x => r.Number(x, name))).ToList());
                return new("Positions by grade band", bands.Select(b => b.Key).ToList(), [Sum("Joined"), Sum("Offer accepted"), Sum("Open"), Sum("Closed")], Stacked: true);
            }
        },

        new("stages", "Candidates by stage", "Where the applications stand today.",
            [Text("Stage", StageNames), Count("Applications"), Count("In this stage over 14 days"), new("Average days in stage", ColumnKind.Days)],
            $"""
            SELECT x.pipeline, count(*), count(*) FILTER (WHERE x.status_on < now() - interval '14 days' AND x.pipeline NOT IN ('Joined', 'Rejected', 'Withdrawn')), CASE WHEN x.pipeline NOT IN ('Joined', 'Rejected', 'Withdrawn') THEN avg(extract(epoch FROM now() - x.status_on) / 86400) END
            FROM (SELECT {ApplicationStatus.PipelineSql} AS pipeline, a.status_on {ApplicationJoin} WHERE {AppliedInPeriod}) x GROUP BY x.pipeline ORDER BY array_position(@Stages, x.pipeline)
            """)
        {
            Period = "Applied", Note = "Documents, salary, letters and joining are parts of one stage, so their days count from the selection of the candidate.",
            Chart = r => new("Applications by stage", r.Labels("Stage"), [r.Series("Applications")])
        },

        new("funnel", "Recruitment funnel", "How many applications reached each stage, including those that ended later.",
            [Text("Stage"), new("Applications"), new("Of all applications", ColumnKind.Percent), new("Of the stage before", ColumnKind.Percent)],
            $"""
            WITH furthest AS (
                SELECT a.application_id, max(CASE e.to_status WHEN 'Applied' THEN 1 WHEN 'ResumeScreening' THEN 2 WHEN 'Clarification' THEN 2 WHEN 'HrScreening' THEN 3 WHEN 'Interview' THEN 4 WHEN 'FinalSelection' THEN 5 WHEN 'Backup' THEN 5 WHEN 'Selected' THEN 6 WHEN 'Joined' THEN 8 END) AS step,
                       EXISTS (SELECT 1 FROM offer_letter l JOIN offer_letter_version v USING (letter_id) WHERE l.application_id = a.application_id AND l.letter_type = 'Offer' AND v.response = 'Accepted') AS accepted
                {ApplicationJoin} JOIN candidate_event e ON e.application_id = a.application_id WHERE {AppliedInPeriod} GROUP BY a.application_id),
            reached AS (SELECT n, (SELECT count(*) FROM furthest f WHERE CASE WHEN n = 7 THEN f.accepted OR f.step = 8 ELSE f.step >= n END) AS total FROM generate_series(1, 8) n)
            SELECT (ARRAY['Applied', 'Resume screening', 'HR screening', 'Interviews', 'Final selection', 'Selected', 'Offer accepted', 'Joined'])[n], total, total::numeric / nullif(first_value(total) OVER (ORDER BY n), 0), total::numeric / nullif(lag(total) OVER (ORDER BY n), 0) FROM reached ORDER BY n
            """)
        {
            Period = "Applied", Note = "Applications of the last weeks are still on their way, so the later stages grow over time.",
            Chart = r => new("Applications that reached each stage", r.Labels("Stage"), [r.Series("Applications")])
        },

        new("turnaround", "Turnaround time", "How long each step takes, from the requisition to the first working day.",
            [Text("Step"), new("Completed"), new("Average days", ColumnKind.Days), new("Median days", ColumnKind.Days), new("Longest", ColumnKind.Days)],
            $"""
            WITH spans AS (
                SELECT e.to_status AS stage, e.created_on AS started, lead(e.created_on) OVER (PARTITION BY e.application_id ORDER BY e.event_id) AS ended
                {ApplicationJoin} JOIN candidate_event e ON e.application_id = a.application_id WHERE {Requisitions} AND e.to_status IS NOT NULL),
            letters AS (
                SELECT l.letter_type, (v.released_on {IndiaDay} AS released, v.responded_on
                {ApplicationJoin} JOIN offer_letter l ON l.application_id = a.application_id JOIN offer_letter_version v ON v.letter_id = l.letter_id WHERE {Requisitions} AND v.responded_on BETWEEN @From AND @To),
            joiners AS (
                SELECT g.joined_on, (r.approved_on {IndiaDay} AS approved, (a.applied_on {IndiaDay} AS applied, (SELECT max(v.responded_on) FROM offer_letter_version v WHERE v.letter_id = g.letter_id AND v.response = 'Accepted') AS accepted
                {ApplicationJoin} JOIN joining g ON g.application_id = a.application_id AND g.status = 'Joined' WHERE {Requisitions} AND g.joined_on BETWEEN @From AND @To),
            steps(line, step, days) AS (
                SELECT 1, 'Requisition approval', extract(epoch FROM r.approved_on - r.first_submitted_on) / 86400 FROM requisition r WHERE {Requisitions} AND r.approved_on >= @Since AND r.approved_on < @Until
                UNION ALL SELECT 2 + array_position(ARRAY['Applied', 'ResumeScreening', 'Clarification', 'HrScreening', 'Interview', 'FinalSelection', 'Backup', 'OnHold'], stage),
                       (ARRAY['Waiting for screening', 'Resume screening', 'Waiting for information', 'HR screening', 'Interviews', 'Final selection', 'On the backup list', 'On hold'])[array_position(ARRAY['Applied', 'ResumeScreening', 'Clarification', 'HrScreening', 'Interview', 'FinalSelection', 'Backup', 'OnHold'], stage)],
                       extract(epoch FROM ended - started) / 86400 FROM spans WHERE stage NOT IN ('Selected', 'Joined', 'Rejected', 'Withdrawn') AND ended >= @Since AND ended < @Until
                UNION ALL SELECT 20, 'Salary approval', extract(epoch FROM p.completed_on - p.created_on) / 86400 {ApplicationJoin} JOIN salary_proposal p ON p.application_id = a.application_id WHERE {Requisitions} AND p.completed_on >= @Since AND p.completed_on < @Until
                UNION ALL SELECT 21, 'Approval of the hire', extract(epoch FROM h.completed_on - h.created_on) / 86400 {ApplicationJoin} JOIN hiring_approval h ON h.application_id = a.application_id WHERE {Requisitions} AND h.completed_on >= @Since AND h.completed_on < @Until
                UNION ALL SELECT CASE letter_type WHEN 'LOI' THEN 22 ELSE 23 END, CASE letter_type WHEN 'LOI' THEN 'Answer to the LOI' ELSE 'Answer to the offer letter' END, responded_on - released FROM letters
                UNION ALL SELECT 24, 'Offer accepted to first working day', joined_on - accepted FROM joiners
                UNION ALL SELECT 25, 'Application to first working day', joined_on - applied FROM joiners
                UNION ALL SELECT 26, 'Requisition approved to first working day', joined_on - approved FROM joiners)
            SELECT step, count(*), avg(days), percentile_cont(0.5) WITHIN GROUP (ORDER BY days), max(days) FROM steps GROUP BY line, step ORDER BY line
            """)
        {
            Period = "Step completed", Note = "Calendar days. An application that visits a stage twice counts twice. The median is less affected by single long cases than the average.",
            Chart = r => new("Average days for each step", r.Labels("Step"), [r.Series("Average days")], Unit: "days")
        },

        new("sources", "Source effectiveness", "What came of the applications from each source.",
            [Text("Source"), Count("Applications"), Count("Interviewed"), Count("Selected"), Count("Offer accepted"), Count("Joined"), Share("Interviewed of applications", "Interviewed", "Applications"), Share("Joined of applications", "Joined", "Applications")],
            $"""
            WITH x AS (
                SELECT a.recruitment_source_id, a.status, EXISTS (SELECT 1 FROM candidate_event e WHERE e.application_id = a.application_id AND e.to_status = 'Interview') AS interviewed,
                       EXISTS (SELECT 1 FROM candidate_event e WHERE e.application_id = a.application_id AND e.to_status = 'Selected') AS selected,
                       EXISTS (SELECT 1 FROM offer_letter l JOIN offer_letter_version v USING (letter_id) WHERE l.application_id = a.application_id AND l.letter_type = 'Offer' AND v.response = 'Accepted') AS accepted
                {ApplicationJoin} WHERE {AppliedInPeriod})
            SELECT s.recruitment_source_name, count(*), count(*) FILTER (WHERE x.interviewed), count(*) FILTER (WHERE x.selected), count(*) FILTER (WHERE x.accepted), count(*) FILTER (WHERE x.status = 'Joined')
            FROM x JOIN recruitment_source_master s USING (recruitment_source_id) GROUP BY s.recruitment_source_id, s.recruitment_source_name ORDER BY 2 DESC, 1
            """)
        {
            Period = "Applied", Chart = r => new("Applications and joiners by source", r.Labels("Source"), [r.Series("Applications"), r.Series("Joined")])
        },

        new("recruiters", "Recruiter performance", "What each recruiter moved in the period.",
            [Text("Recruiter"), new("Open jobs now"), Count("Applications received"), Count("Moved to interviews"), Count("Selected"), Count("Offers accepted"), Count("Joined"), new("Days to join", ColumnKind.Days)],
            $"""
            WITH facts AS (
                SELECT a.recruiter_user_id, a.application_id, 'Applied' AS fact, NULL::integer AS days {ApplicationJoin} WHERE {AppliedInPeriod}
                UNION SELECT a.recruiter_user_id, a.application_id, e.to_status, NULL {ApplicationJoin} JOIN candidate_event e ON e.application_id = a.application_id WHERE {Requisitions} AND e.to_status IN ('Interview', 'Selected') AND e.created_on >= @Since AND e.created_on < @Until
                UNION SELECT a.recruiter_user_id, a.application_id, 'Accepted', NULL {ApplicationJoin} JOIN offer_letter l ON l.application_id = a.application_id JOIN offer_letter_version v ON v.letter_id = l.letter_id
                      WHERE {Requisitions} AND l.letter_type = 'Offer' AND v.response = 'Accepted' AND v.responded_on BETWEEN @From AND @To
                UNION SELECT a.recruiter_user_id, a.application_id, 'Joined', g.joined_on - (a.applied_on {IndiaDay} {ApplicationJoin} JOIN joining g ON g.application_id = a.application_id WHERE {Requisitions} AND g.status = 'Joined' AND g.joined_on BETWEEN @From AND @To)
            SELECT coalesce(u.full_name, 'No recruiter'), (SELECT count(*) FROM job_recruiter x JOIN job j USING (job_id) JOIN requisition r USING (requisition_id) WHERE x.user_id = u.user_id AND j.status = 'Open' AND {Requisitions}),
                   count(*) FILTER (WHERE f.fact = 'Applied'), count(*) FILTER (WHERE f.fact = 'Interview'), count(*) FILTER (WHERE f.fact = 'Selected'), count(*) FILTER (WHERE f.fact = 'Accepted'), count(*) FILTER (WHERE f.fact = 'Joined'), avg(f.days)
            FROM facts f LEFT JOIN user_master u ON u.user_id = f.recruiter_user_id GROUP BY u.user_id, u.full_name ORDER BY 7 DESC, 3 DESC, 1
            """)
        {
            Period = "Activity", Note = "An application counts for the recruiter it is assigned to now. Jobs differ in difficulty, so read the figures together with the jobs behind them.",
            Chart = r => new("Selected and joined by recruiter", r.Labels("Recruiter"), [r.Series("Selected"), r.Series("Joined")])
        },

        new("offers", "Offer acceptance and joining", "How many released offer letters were accepted, and how many candidates came.",
            [Text("Department"), Count("Offers released"), Count("Accepted"), Count("Declined"), Count("Waiting for an answer"), Count("Ended without an answer"), Count("Joined"), Share("Offer acceptance", "Accepted", "Offers released"), Share("Offer to joining", "Joined", "Offers released")],
            $"""
            WITH x AS (
                SELECT a.application_id, a.status, r.department_id, bool_or(v.response = 'Accepted') IS TRUE AS accepted, bool_or(v.response = 'Declined') IS TRUE AS declined, bool_or(l.status IN ('Released', 'Negotiation', 'Draft', 'PendingApproval', 'Approved', 'Expired')) AS is_live
                {ApplicationJoin} JOIN offer_letter l ON l.application_id = a.application_id JOIN offer_letter_version v ON v.letter_id = l.letter_id
                WHERE {Requisitions} AND l.letter_type = 'Offer' AND v.released_on IS NOT NULL GROUP BY a.application_id, a.status, r.department_id HAVING min(v.released_on) >= @Since AND min(v.released_on) < @Until)
            SELECT {Department}, count(*), count(*) FILTER (WHERE accepted), count(*) FILTER (WHERE declined AND NOT accepted), count(*) FILTER (WHERE NOT accepted AND NOT declined AND is_live), count(*) FILTER (WHERE NOT accepted AND NOT declined AND NOT is_live), count(*) FILTER (WHERE x.status = 'Joined')
            FROM x JOIN department_master d USING (department_id) GROUP BY d.department_id, d.department_name ORDER BY 2 DESC, 1
            """)
        {
            Period = "Offer first released", Note = "Offer acceptance is accepted divided by released offer letters. Offer to joining is joined divided by released. Each candidate counts once, whatever number of versions the letter had.",
            Chart = r => new("Offers by department", r.Labels("Department"), [r.Series("Offers released"), r.Series("Accepted"), r.Series("Joined")])
        },

        new("backouts", "Backout analysis", "Why selected candidates did not join, and how far they had come.",
            [Text("Reason"), Count("Before an offer letter"), Count("With an offer letter"), Count("After accepting"), Count("Did not come"), Count("Total")],
            $"""
            WITH x AS (
                SELECT m.closing_reason_name AS reason, EXISTS (SELECT 1 FROM joining g WHERE g.application_id = a.application_id AND g.status = 'NoShow') AS no_show,
                       EXISTS (SELECT 1 FROM offer_letter l JOIN offer_letter_version v USING (letter_id) WHERE l.application_id = a.application_id AND l.letter_type = 'Offer' AND v.response = 'Accepted') AS accepted,
                       EXISTS (SELECT 1 FROM offer_letter l JOIN offer_letter_version v USING (letter_id) WHERE l.application_id = a.application_id AND l.letter_type = 'Offer' AND v.released_on IS NOT NULL) AS offered
                {ApplicationJoin} JOIN closing_reason_master m ON m.closing_reason_id = a.closing_reason_id WHERE {Requisitions} AND a.status = 'Withdrawn' AND a.paused_from = 'Selected' AND a.status_on >= @Since AND a.status_on < @Until)
            SELECT reason, count(*) FILTER (WHERE NOT offered AND NOT no_show), count(*) FILTER (WHERE offered AND NOT accepted AND NOT no_show), count(*) FILTER (WHERE accepted AND NOT no_show), count(*) FILTER (WHERE no_show), count(*) FROM x GROUP BY reason ORDER BY 6 DESC, 1
            """)
        {
            Period = "Backed out", Note = "Candidates who withdrew after their selection. Those rejected by us are not part of it.",
            Chart = r => new("Backouts by reason", r.Labels("Reason"), [r.Series("Total")])
        },

        new("ctc", "Offered CTC against budget", "Accepted offers compared with the budget approved for one position.",
            [Text("Application"), Text("Candidate"), Text("Position"), Text("Department"), Text("Grade"), Amount("Budget"), Amount("Offered"), Amount("Difference"), Share("Of budget", "Offered", "Budget")],
            $"""
            SELECT a.application_no, c.full_name, s.designation_name, {Department}, g.grade_code, coalesce(p.budget_ctc, r.budget_ctc), p.proposed_ctc, p.proposed_ctc - coalesce(p.budget_ctc, r.budget_ctc)
            {ApplicationJoin} JOIN candidate c ON c.candidate_id = a.candidate_id JOIN designation_master s ON s.designation_id = r.designation_id JOIN department_master d ON d.department_id = r.department_id LEFT JOIN grade_master g ON g.grade_id = r.grade_id
            JOIN LATERAL (SELECT v.proposal_id, v.responded_on FROM offer_letter l JOIN offer_letter_version v USING (letter_id) WHERE l.application_id = a.application_id AND l.letter_type = 'Offer' AND v.response = 'Accepted' ORDER BY v.responded_on DESC, v.letter_id DESC LIMIT 1) o ON true
            JOIN salary_proposal p ON p.proposal_id = o.proposal_id
            WHERE {Requisitions} AND o.responded_on BETWEEN @From AND @To ORDER BY d.department_name, c.full_name
            """)
        {
            Period = "Offer accepted", Permission = Permissions.CompensationView, Note = "Yearly CTC without buyouts. The budget is the one that was approved when the salary was proposed.",
            Chart = r =>
            {
                var departments = r.Items.GroupBy(x => r.Text(x, "Department")).ToList();
                ChartSeries Sum(string name) => new(name, departments.Select(d => d.Sum(x => r.Number(x, name))).ToList());
                return new("Budget and offered CTC by department", departments.Select(d => d.Key).ToList(), [Sum("Budget"), Sum("Offered")], Unit: "₹");
            }
        },

        new("joiners", "Joiners", "Everybody who joined, with the source and the time it took.",
            [Text("Candidate"), Text("Application"), Text("Employee code"), Text("Position"), Text("Department"), Text("Grade"), Text("Location"), new("Joined", ColumnKind.Date), Text("Source"), Text("Recruiter"), new("Days from application")],
            $"""
            SELECT c.full_name, a.application_no, e.employee_code, s.designation_name, {Department}, y.grade_code, l.location_name, g.joined_on, o.recruitment_source_name, u.full_name, g.joined_on - (a.applied_on {IndiaDay}
            {ApplicationJoin} JOIN joining g ON g.application_id = a.application_id JOIN candidate c ON c.candidate_id = a.candidate_id JOIN designation_master s ON s.designation_id = r.designation_id JOIN department_master d ON d.department_id = r.department_id
            JOIN recruitment_source_master o ON o.recruitment_source_id = a.recruitment_source_id LEFT JOIN employee_master e ON e.employee_id = g.employee_id LEFT JOIN grade_master y ON y.grade_id = r.grade_id LEFT JOIN location_master l ON l.location_id = r.location_id LEFT JOIN user_master u ON u.user_id = a.recruiter_user_id
            WHERE {Requisitions} AND g.status = 'Joined' AND g.joined_on BETWEEN @From AND @To ORDER BY g.joined_on DESC, c.full_name
            """)
        {
            Period = "Joined",
            Chart = r =>
            {
                var days = r.Items.Select(x => r.Value<DateOnly>(x, "Joined")).ToList();
                if (days.Count == 0) return new("Joiners by month", [], []);
                var (first, last) = (days.Min(), days.Max());
                var months = Enumerable.Range(0, (last.Year - first.Year) * 12 + last.Month - first.Month + 1).Select(n => new DateOnly(first.Year, first.Month, 1).AddMonths(n)).ToList();
                return new("Joiners by month", months.Select(m => m.ToString("MMM yyyy")).ToList(), [new("Joiners", months.Select(m => (decimal)days.Count(d => d.Year == m.Year && d.Month == m.Month)).ToList())], Upright: true);
            }
        },

        new("costs", "Recruitment costs by type", "What recruiting cost, by kind of cost.",
            [Text("Type of cost"), Count("Entries"), Amount("For jobs"), Amount("For the whole company"), Amount("Total")],
            $"""
            SELECT t.cost_type_name, count(*), sum(x.amount) FILTER (WHERE x.job_id IS NOT NULL), sum(x.amount) FILTER (WHERE x.job_id IS NULL), sum(x.amount)
            FROM recruitment_cost x JOIN cost_type_master t USING (cost_type_id) LEFT JOIN job j ON j.job_id = x.job_id LEFT JOIN requisition r ON r.requisition_id = j.requisition_id
            WHERE {CostScope} GROUP BY t.cost_type_id, t.cost_type_name ORDER BY 5 DESC, 1
            """)
        {
            Period = "Date of the cost", Permission = Permissions.CostsView, Chart = r => new("Costs by type", r.Labels("Type of cost"), [r.Series("Total")], Unit: "₹")
        },

        new("cost-per-joiner", "Cost per joiner", "Recruitment costs and joiners of each department.",
            [Text("Department"), Amount("Costs"), Count("Joiners"), new("Cost per joiner", ColumnKind.Money, Of: ("Costs", "Joiners"))],
            $"""
            WITH spent AS (
                SELECT r.department_id, sum(x.amount) AS amount FROM recruitment_cost x LEFT JOIN job j ON j.job_id = x.job_id LEFT JOIN requisition r ON r.requisition_id = j.requisition_id WHERE {CostScope} GROUP BY r.department_id),
            arrived AS (
                SELECT r.department_id, count(*) AS joiners {ApplicationJoin} JOIN joining g ON g.application_id = a.application_id WHERE {Requisitions} AND g.status = 'Joined' AND g.joined_on BETWEEN @From AND @To GROUP BY r.department_id)
            SELECT coalesce({Department}, 'Company as a whole'), spent.amount, arrived.joiners FROM spent FULL JOIN arrived ON arrived.department_id = spent.department_id
            LEFT JOIN department_master d ON d.department_id = coalesce(spent.department_id, arrived.department_id) ORDER BY d.department_name IS NULL, 1
            """)
        {
            Period = "Cost or joining", Permission = Permissions.CostsView, Note = "The total spreads every cost, including those of the company as a whole, over all joiners of the period.",
            Chart = r => new("Costs by department", r.Labels("Department"), [r.Series("Costs")], Unit: "₹")
        },

        new("cost-jobs", "Costs by job", "Costs that were recorded for one job.",
            [Text("Job"), Text("Title"), Text("Department"), Amount("Costs"), Count("Joiners"), new("Cost per joiner", ColumnKind.Money, Of: ("Costs", "Joiners"))],
            $"""
            SELECT j.job_no, j.job_title, {Department}, sum(x.amount), (SELECT count(*) FROM application a WHERE a.job_id = j.job_id AND a.status = 'Joined')
            FROM recruitment_cost x JOIN job j ON j.job_id = x.job_id JOIN requisition r ON r.requisition_id = j.requisition_id JOIN department_master d ON d.department_id = r.department_id
            WHERE {CostScope} GROUP BY j.job_id, j.job_no, j.job_title, d.department_id, d.department_name ORDER BY 4 DESC, j.job_id
            """)
        {
            Period = "Date of the cost", Permission = Permissions.CostsView, Note = "Joiners are all who joined for the job so far, whatever the period.",
            Chart = r => new("Costs by job", r.Labels("Job"), [r.Series("Costs")], Unit: "₹")
        }
    ];

    /// <summary>Listed only for readers of more than one company.</summary>
    public const string Companies = "companies";

    public static ReportDefinition? Find(string? slug) => All.FirstOrDefault(r => r.Slug == slug);
}
