using System.IO.Compression;
using System.Text;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using RMS.Libraries.Applications;
using RMS.Libraries.Candidates;
using RMS.Libraries.Files;
using RMS.Libraries.Interviews;
using RMS.Libraries.Shared.Time;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace RMS.Tests;

/// <summary>A HiringScene with an open job, its recruiter and interviewers.</summary>
public sealed class AtsScene
{
    public required RmsApp App { get; init; }
    public required HiringScene Hiring { get; init; }
    public TestUser Recruiter { get; private set; } = null!;
    public int JobId { get; private set; }
    public string Company => Hiring.Company;

    public static async Task<AtsScene> CreateAsync(RmsApp app, string company = "RTL", int vacancies = 1)
    {
        var scene = new AtsScene { App = app, Hiring = await HiringScene.CreateAsync(app, company) };
        scene.Recruiter = await app.CreateUserAsync("RECRUITER", company);
        scene.JobId = await scene.Hiring.JobAsync(await scene.Hiring.ApprovedAsync(vacancies), scene.Recruiter);
        await scene.Hiring.MoveJobAsync(scene.JobId, "Open");
        return scene;
    }

    public Task<T> AsAsync<T>(TestUser user, Func<IServiceProvider, Task<T>> action) => App.AsAsync(user, Company, action);
    public Task AsAsync(TestUser user, Func<IServiceProvider, Task> action) => App.AsAsync(user, Company, action);

    // ---------------------------------------------------------------- candidates
    public Task<int> SourceAsync(string code = "NAUKRI") => App.ScalarAsync<int>("SELECT recruitment_source_id FROM recruitment_source_master WHERE recruitment_source_code = @code", new { code });

    public async Task<CandidateForm> FormAsync(bool consent = true)
    {
        var name = RmsApp.Unique("Person");
        return new CandidateForm
        {
            FullName = name, Email = name.ToLowerInvariant() + "@mail.test", Mobile = "98" + Random.Shared.NextInt64(10_000_000, 99_999_999), CurrentCompany = "Acme", CurrentDesignation = "Developer", TotalExperience = 4, RelevantExperience = 3,
            Education = "B.Tech", Skills = "C#, SQL", CurrentLocation = "Gurugram", CurrentCtc = 800_000, ExpectedCtc = 1_000_000, NoticeDays = 30, SourceId = await SourceAsync(), ConsentMethod = consent ? "Email" : null
        };
    }

    public Task<int> SaveAsync(TestUser user, CandidateForm form, UploadedFile? resume = null) => AsAsync(user, s => s.GetRequiredService<CandidateService>().SaveAsync(form, resume));
    public async Task<int> CandidateAsync(bool consent = true) => await SaveAsync(Recruiter, await FormAsync(consent));
    public Task<CandidateDetail> CandidateDetailAsync(TestUser user, int id) => AsAsync(user, s => s.GetRequiredService<CandidateService>().DetailAsync(id));

    // ---------------------------------------------------------------- applications
    public async Task<int> ApplyAsync(int? candidateId = null, bool consent = true, TestUser? by = null, string? earlyReason = null, int? jobId = null)
    {
        var form = new AddApplicationForm { CandidateId = candidateId ?? await CandidateAsync(consent), JobId = jobId ?? JobId, SourceId = await SourceAsync(), EarlyReason = earlyReason };
        return await AsAsync(by ?? Recruiter, s => s.GetRequiredService<ApplicationService>().AddAsync(form));
    }

    public Task<ApplicationDetail> DetailAsync(int id, TestUser? user = null) => AsAsync(user ?? Recruiter, s => s.GetRequiredService<ApplicationService>().DetailAsync(id));
    public Task<string> StatusAsync(int id) => App.ScalarAsync<string>("SELECT status FROM application WHERE application_id = @id", new { id });
    private Task<int> VersionAsync(int id) => App.ScalarAsync<int>("SELECT row_version FROM application WHERE application_id = @id", new { id });
    public Task<int> ReasonAsync(string code) => App.ScalarAsync<int>("SELECT closing_reason_id FROM closing_reason_master WHERE closing_reason_code = @code", new { code });

    public async Task ActAsync(int id, string action, TestUser? user = null, string? comments = null, string? reason = null, string? recommendation = null, string? decision = null, bool isOverride = false, int? version = null)
    {
        var form = new ApplicationActionForm
        {
            ApplicationId = id, RowVersion = version ?? await VersionAsync(id), Action = action, Comments = comments, ReasonId = reason is null ? null : await ReasonAsync(reason), Recommendation = recommendation, Decision = decision, Override = isOverride
        };
        await AsAsync(user ?? Recruiter, s => s.GetRequiredService<ApplicationFlowService>().ActAsync(form));
    }

    public async Task ScreenAsync(int id, string type, string outcome = "Passed", TestUser? user = null, string? reason = null)
    {
        var form = new ScreeningForm
        {
            ApplicationId = id, RowVersion = await VersionAsync(id), Type = type, Outcome = outcome, EducationFit = "Yes", ExperienceFit = "Yes", SkillsFit = "Partly", TechnicalRating = 4, CommunicationRating = 4, NoticeDays = 15, Comments = "Looks right",
            ReasonId = reason is null ? null : await ReasonAsync(reason)
        };
        await AsAsync(user ?? Recruiter, s => s.GetRequiredService<ApplicationFlowService>().ScreenAsync(form));
    }

    public async Task<int> ToInterviewAsync(int? candidateId = null)
    {
        var id = await ApplyAsync(candidateId);
        await ActAsync(id, ApplicationAction.Start);
        await ScreenAsync(id, "Resume");
        await ScreenAsync(id, "HR");
        return id;
    }

    // ---------------------------------------------------------------- interviews
    /// <summary>An employee with a login who takes every kind of round.</summary>
    public async Task<(TestUser User, int InterviewerId)> InterviewerAsync(string role = "INTERVIEWER")
    {
        var (user, employee) = await Hiring.PersonAsync(role);
        return (user, await AddInterviewerAsync(employee));
    }

    public async Task<int> AddInterviewerAsync(int employee) => await App.ScalarAsync<int>("""
        INSERT INTO interviewer (company_id, employee_id, takes_technical, takes_managerial, takes_hr, created_by_user_id) VALUES (@Id, @employee, true, true, true, @UserId) RETURNING interviewer_id
        """, new { Id = await App.CompanyIdAsync(Company), employee, Hiring.Hr.UserId });

    public async Task<ScheduleForm> ScheduleFormAsync(int id, int round, params int[] interviewers) => new()
    {
        ApplicationId = id, RoundId = (await DetailAsync(id)).Rounds[round].RoundId, Date = IndianTimeZone.Today.AddDays(2), StartTime = new TimeOnly(10, 0).AddHours(round), DurationMinutes = 45,
        Mode = "Online", Place = "https://meet.test/abc", InterviewerIds = interviewers
    };

    public Task<int> ScheduleAsync(ScheduleForm form, TestUser? user = null) => AsAsync(user ?? Recruiter, s => s.GetRequiredService<InterviewService>().ScheduleAsync(form));
    public async Task<int> ScheduleAsync(int id, int round, params int[] interviewers) => await ScheduleAsync(await ScheduleFormAsync(id, round, interviewers));

    /// <summary>Moves an interview into the past, as if the time had come.</summary>
    public Task HoldAsync(int interviewId, int hoursAgo = 2) => App.ExecuteAsync("UPDATE interview SET starts_at = now() - make_interval(hours => @hoursAgo), ends_at = now() - make_interval(hours => @hoursAgo) + interval '45 minutes' WHERE interview_id = @interviewId", new { interviewId, hoursAgo });

    public async Task FeedbackAsync(TestUser user, int interviewId, string recommendation = "Yes", int rating = 4) => await AsAsync(user, async s =>
    {
        var service = s.GetRequiredService<InterviewService>();
        var page = await service.FeedbackPageAsync(interviewId);
        await service.SubmitAsync(new FeedbackForm { InterviewId = interviewId, Ratings = page.Criteria.ToDictionary(c => c.Id, _ => (int?)rating), Recommendation = recommendation, Comments = "Clear answers" });
    });

    /// <summary>Both mandatory rounds of the standard template held, with feedback.</summary>
    public async Task<int> ToFinalSelectionAsync(int? candidateId = null, int rating = 4)
    {
        var id = await ToInterviewAsync(candidateId);
        for (var round = 0; round < 2; round++)
        {
            var (user, interviewer) = await InterviewerAsync();
            var interview = await ScheduleAsync(id, round, interviewer);
            await HoldAsync(interview, 5 - round);
            await FeedbackAsync(user, interview, rating: rating);
        }
        await ActAsync(id, ApplicationAction.Finalise);
        return id;
    }

    /// <summary>
    /// Runs actions at the same moment and says which succeeded. Writing to the table is held back until all of them have
    /// come as far as they can, so a check without a lock is passed by everybody and the test does not depend on timing.
    /// </summary>
    public async Task<bool[]> RaceAsync(string table, params Func<Task>[] actions)
    {
        await using var db = new NpgsqlConnection(App.ConnectionString);
        await db.OpenAsync();
        await using var gate = await db.BeginTransactionAsync();
        await db.ExecuteAsync($"LOCK TABLE {table} IN SHARE MODE", transaction: gate);
        var running = actions.Select(async action =>
        {
            try { await action(); return true; }
            catch (Libraries.Shared.BusinessRuleException) { return false; }
        }).ToArray();
        for (var i = 0; i < 100 && await App.ScalarAsync<int>("SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'") < actions.Length; i++) await Task.Delay(50);
        await gate.CommitAsync();
        return await Task.WhenAll(running);
    }

    // ---------------------------------------------------------------- files
    public static UploadedFile Pdf(string text, string name = "resume.pdf")
    {
        var builder = new PdfDocumentBuilder();
        var page = builder.AddPage(595, 842);
        page.AddText(text, 12, new PdfPoint(50, 750), builder.AddStandard14Font(Standard14Font.Helvetica));
        return Upload(name, builder.Build());
    }

    public static UploadedFile Docx(string text, string name = "resume.docx")
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            void Add(string path, string content) { using var writer = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false)); writer.Write(content); }
            Add("[Content_Types].xml", "<?xml version=\"1.0\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>");
            Add("word/document.xml", $"<?xml version=\"1.0\"?><w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>{text}</w:t></w:r></w:p></w:body></w:document>");
        }
        return Upload(name, stream.ToArray());
    }

    public static UploadedFile Upload(string name, byte[] bytes) => new(name, bytes.Length, () => new MemoryStream(bytes));
}