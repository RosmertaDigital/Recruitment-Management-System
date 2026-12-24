using Microsoft.Extensions.DependencyInjection;
using RMS.Libraries.Applications;
using RMS.Libraries.Approvals;
using RMS.Libraries.CandidateDocuments;
using RMS.Libraries.Compensation;
using RMS.Libraries.Joining;
using RMS.Libraries.Offers;
using RMS.Libraries.Reports;
using RMS.Libraries.Shared.Time;
using RMS.Libraries.Verification;

namespace RMS.Tests;

/// <summary>An AtsScene that continues after the selection. The HR Manager proposes, the HR Head and management decide.</summary>
public sealed class OfferScene
{
    public required AtsScene Ats { get; init; }
    public required TestUser HrHead { get; init; }
    public RmsApp App => Ats.App;
    public TestUser Hr => Ats.Hiring.Hr;
    public TestUser Management => Ats.Hiring.Management;
    public static DateOnly Today => IndianTimeZone.Today;

    public static async Task<OfferScene> CreateAsync(RmsApp app, string company = "RTL", int vacancies = 1) =>
        new() { Ats = await AtsScene.CreateAsync(app, company, vacancies), HrHead = await app.CreateUserAsync("HR_HEAD", company) };

    public async Task<int> SelectedAsync()
    {
        var id = await Ats.ToFinalSelectionAsync();
        await Ats.ActAsync(id, ApplicationAction.Recommend, Ats.Hiring.Requester.User, "Best fit for the team", recommendation: "Selected");
        await Ats.ActAsync(id, ApplicationAction.Decide, Hr, decision: "Confirm");
        return id;
    }

    public Task<T> AsAsync<TService, T>(TestUser user, Func<TService, Task<T>> action) where TService : notnull => Ats.AsAsync(user, s => action(s.GetRequiredService<TService>()));
    public Task AsAsync<TService>(TestUser user, Func<TService, Task> action) where TService : notnull => Ats.AsAsync(user, s => action(s.GetRequiredService<TService>()));
    public async Task<string> PipelineAsync(int id) => (await Ats.DetailAsync(id)).Pipeline;

    // ---------------------------------------------------------------- salary and hire
    public Task<CompensationPage> SalaryPageAsync(int id, TestUser? user = null) => AsAsync<SalaryService, CompensationPage>(user ?? Hr, s => s.PageAsync(id));

    /// <summary>A complete form with the breakdown that Calculate makes.</summary>
    public Task<SalaryForm> SalaryFormAsync(int id, decimal ctc = 1_000_000, decimal? buyout = null) => AsAsync<SalaryService, SalaryForm>(Hr, async s =>
    {
        var form = await s.FormAsync(id);
        (form.ProposedCtc, form.BuyoutAmount, form.BuyoutDays, form.JoiningDate, form.Justification) = (ctc, buyout, buyout is null ? null : 15, Today.AddDays(40), "In line with the team");
        await s.CalculateAsync(form);
        return form;
    });

    public Task<bool> SubmitSalaryAsync(SalaryForm form, TestUser? user = null) => AsAsync<SalaryService, bool>(user ?? Hr, s => s.SubmitAsync(form));
    public async Task<bool> ProposeAsync(int id, decimal ctc = 1_000_000, decimal? buyout = null) => await SubmitSalaryAsync(await SalaryFormAsync(id, ctc, buyout));

    private Task DecideAsync(TestUser user, Func<IServiceProvider, Task<int?>> task, ApprovalDecision decision, string? comments) => Ats.AsAsync(user, async s =>
    {
        var id = await task(s);
        Assert.NotNull(id);
        await s.GetRequiredService<ApprovalService>().DecideAsync(id.Value, decision, comments);
    });

    public Task DecideSalaryAsync(TestUser user, int id, ApprovalDecision decision = ApprovalDecision.Approve, string? comments = null) =>
        DecideAsync(user, async s => (await s.GetRequiredService<SalaryService>().PageAsync(id)).SalaryTaskId, decision, comments);

    public async Task ApproveSalaryAsync(int id, decimal ctc = 1_000_000, decimal? buyout = null)
    {
        Assert.True(await ProposeAsync(id, ctc, buyout));
        await DecideSalaryAsync(HrHead, id);
        await DecideSalaryAsync(Management, id);
    }

    public Task SendHireAsync(int id) => AsAsync<HiringApprovalService>(Hr, s => s.SubmitAsync(new HiringForm { ApplicationId = id, Project = "Fleet platform", Justification = "Best of three candidates" }));
    public Task DecideHireAsync(int id, ApprovalDecision decision = ApprovalDecision.Approve, string? comments = null) =>
        DecideAsync(Management, async s => (await s.GetRequiredService<SalaryService>().PageAsync(id)).HiringTaskId, decision, comments);

    /// <summary>Everything a letter needs.</summary>
    public async Task<int> ApprovedAsync(decimal ctc = 1_000_000)
    {
        var id = await SelectedAsync();
        await ApproveSalaryAsync(id, ctc);
        await SendHireAsync(id);
        await DecideHireAsync(id);
        return id;
    }

    // ---------------------------------------------------------------- letters
    public Task<OfferPage> OffersAsync(int id, TestUser? user = null) => AsAsync<OfferService, OfferPage>(user ?? Hr, s => s.PageAsync(id));
    public async Task<LetterRow> LetterAsync(int id, string type = LetterTypes.Loi) => (await OffersAsync(id)).Letters.First(l => l.LetterType == type);

    public Task<LetterForm> LetterFormAsync(int id, int letterId = 0) => AsAsync<OfferService, LetterForm>(Hr, async s =>
    {
        var form = await s.FormAsync(id, letterId);
        form.TemplateId = (await s.TemplatesAsync(id, form.LetterType))[0].Id;
        if (letterId != 0) form.ChangeNote = "New terms";
        return form;
    });

    public async Task PrepareAsync(int id, int letterId = 0)
    {
        var form = await LetterFormAsync(id, letterId);
        await AsAsync<OfferService>(Hr, s => s.PrepareAsync(form, null));
    }

    private static LetterActionForm Action(int id, LetterRow l, string? reason = null) => new() { ApplicationId = id, LetterId = l.LetterId, RowVersion = l.RowVersion, Reason = reason };
    public async Task SubmitLetterAsync(int id, string type = LetterTypes.Loi) { var l = await LetterAsync(id, type); await AsAsync<OfferService>(Hr, s => s.SubmitAsync(Action(id, l))); }
    public async Task ReleaseAsync(int id, string type = LetterTypes.Loi) { var l = await LetterAsync(id, type); await AsAsync<OfferService>(Hr, s => s.ReleaseAsync(Action(id, l))); }
    public async Task WithdrawAsync(int id, string type = LetterTypes.Loi, string? reason = "Position changed") { var l = await LetterAsync(id, type); await AsAsync<OfferService>(Hr, s => s.WithdrawAsync(Action(id, l, reason))); }
    public Task DecideLetterAsync(int id, ApprovalDecision decision = ApprovalDecision.Approve, string? comments = null) =>
        DecideAsync(HrHead, async s => (await s.GetRequiredService<OfferService>().PageAsync(id)).Letters.FirstOrDefault(l => l.TaskId is not null)?.TaskId, decision, comments);

    public async Task AnswerAsync(int id, string response, string type = LetterTypes.Loi, string? note = "Told by phone")
    {
        var l = await LetterAsync(id, type);
        await AsAsync<OfferService>(Hr, s => s.AnswerAsync(new LetterAnswerForm { ApplicationId = id, LetterId = l.LetterId, RowVersion = l.RowVersion, Response = response, RespondedOn = Today, Note = note }, null));
    }

    /// <summary>The next letter: prepared, authorized and released.</summary>
    public async Task ReleasedAsync(int id, string type = LetterTypes.Loi)
    {
        await PrepareAsync(id);
        await SubmitLetterAsync(id, type);
        await DecideLetterAsync(id);
        await ReleaseAsync(id, type);
    }

    // ---------------------------------------------------------------- joining
    public async Task AcceptLettersAsync(int id)
    {
        foreach (var type in new[] { LetterTypes.Loi, LetterTypes.Offer })
        {
            await ReleasedAsync(id, type);
            await AnswerAsync(id, LetterStatus.Accepted, type);
        }
    }

    /// <summary>The candidate accepted the offer letter; joining is agreed in 40 days.</summary>
    public async Task<int> AcceptedAsync()
    {
        var id = await ApprovedAsync();
        await AcceptLettersAsync(id);
        return id;
    }

    public Task<JoiningPage> JoiningAsync(int id, TestUser? user = null) => AsAsync<JoiningService, JoiningPage>(user ?? Hr, s => s.PageAsync(id));

    /// <summary>As if the agreed day was some days ago; negative: still ahead.</summary>
    public Task DueAsync(int id, int daysAgo = 0) => App.ExecuteAsync("UPDATE joining SET joining_date = @Day WHERE application_id = @id AND status = 'Planned'", new { id, Day = Today.AddDays(-daysAgo) });
    public Task VerifyAllAsync(int id) => App.ExecuteAsync("UPDATE application_document SET status = 'Verified' WHERE application_id = @id", new { id });

    public async Task<ConfirmJoiningForm> JoinFormAsync(int id, string? reason = null, DateOnly? day = null, int? version = null) => new()
    {
        JoiningId = await App.ScalarAsync<int>("SELECT max(joining_id) FROM joining WHERE application_id = @id", new { id }), RowVersion = version ?? await App.ScalarAsync<int>("SELECT row_version FROM joining WHERE application_id = @id ORDER BY joining_id DESC LIMIT 1", new { id }),
        JoinedOn = day ?? Today, Override = reason is not null, OverrideReason = reason
    };
    public async Task JoinAsync(int id, TestUser? user = null, string? reason = null, DateOnly? day = null, int? version = null)
    {
        var form = await JoinFormAsync(id, reason, day, version);
        await AsAsync<JoiningService>(user ?? Hr, s => s.ConfirmAsync(id, form));
    }
    public async Task DeferAsync(int id, DateOnly to, string askedBy)
    {
        var joining = (await JoiningAsync(id)).Joining;
        await AsAsync<JoiningService>(Hr, s => s.DeferAsync(id, new DeferForm { JoiningId = joining.JoiningId, RowVersion = joining.RowVersion, NewDate = to, AskedBy = askedBy, Reason = "Notice period" }));
    }
    public async Task NoShowAsync(int id, string? reason = "NORESPONSE")
    {
        var joining = (await JoiningAsync(id)).Joining;
        var reasonId = reason is null ? (int?)null : await Ats.ReasonAsync(reason);
        await AsAsync<JoiningService>(Hr, s => s.NoShowAsync(id, new NoShowForm { JoiningId = joining.JoiningId, RowVersion = joining.RowVersion, ReasonId = reasonId, Note = "Phone is switched off" }));
    }
    public async Task<IReadOnlyList<SelectionRowItem>> ListAsync(TestUser user, string? show = null) =>
        (await AsAsync<AfterSelectionService, Libraries.Shared.PageResult<SelectionRowItem>>(user, s => s.ListAsync(SelectionList.Joining, new SelectionQuery { Show = show, PageSize = 100 }))).Items;
    /// <summary>States of all positions of the requisition, sorted.</summary>
    public Task<string> VacanciesAsync() => App.ScalarAsync<string>("SELECT string_agg(v.status, ' ' ORDER BY v.status) FROM vacancy v JOIN job j USING (requisition_id) WHERE j.job_id = @JobId", new { Ats.JobId });

    public async Task<int> CostAsync(decimal amount, int? jobId)
    {
        var type = await App.ScalarAsync<int>("SELECT cost_type_id FROM cost_type_master WHERE cost_type_code = 'AGENCY'");
        await AsAsync<RecruitmentCostService>(Hr, s => s.SaveAsync(new CostForm { CostTypeId = type, CostDate = Today, Amount = amount, JobId = jobId, Description = "Invoice 17" }));
        return await App.ScalarAsync<int>("SELECT max(cost_id) FROM recruitment_cost WHERE created_by_user_id = @UserId", new { Hr.UserId });
    }

    // ---------------------------------------------------------------- documents and verification
    public Task<DocumentsPage> DocumentsAsync(int id, TestUser? user = null) => AsAsync<DocumentService, DocumentsPage>(user ?? Hr, s => s.PageAsync(id));
    public async Task<DocumentRow> DocumentAsync(int id, string name, TestUser? user = null) => (await DocumentsAsync(id, user)).Documents.Single(d => d.TypeName.StartsWith(name));
    public async Task<int> UploadAsync(int id, string name, TestUser? user = null)
    {
        var document = await DocumentAsync(id, name);
        await AsAsync<DocumentService>(user ?? Ats.Recruiter, s => s.UploadAsync(id, document.ApplicationDocumentId, [AtsScene.Pdf(name, name + ".pdf")]));
        return document.ApplicationDocumentId;
    }
    public Task<string> LinkAsync(int id, TestUser? user = null) => AsAsync<DocumentService, string>(user ?? Ats.Recruiter, s => s.CreateLinkAsync(id));
    public Task<VerificationPage> VerificationAsync(int id, TestUser? user = null) => AsAsync<VerificationService, VerificationPage>(user ?? Hr, s => s.PageAsync(id));
}