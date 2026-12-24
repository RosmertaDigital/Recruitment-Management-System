using RMS.Libraries.Shared;

namespace RMS.Pages.Shared;

/// <summary>Model of _Pager.</summary>
public sealed record PagerModel(long Total, long From, long To, int PageNumber, int PageCount)
{
    public static PagerModel For<T>(PageResult<T> page) => new(page.Total, page.From, page.To, page.PageNumber, page.PageCount);
}

/// <summary>Model of _Empty.</summary>
public sealed record EmptyModel(string Icon, string Title, string Text);

/// <summary>Model of _EmployeePicker: a type-ahead that stores an employee id in a hidden field.</summary>
public sealed record EmployeePickerModel(string FieldName, string Label, int? Value, string? ValueLabel, string? Hint = null, string? LookupUrl = null, bool Required = false);

/// <summary>Model of _Stages: where a record is in its lifecycle. State: done, current, todo or stopped.</summary>
public sealed record Stage(string Name, string State, string? Note = null);

/// <summary>Model of _ResumePreview. A browser shows a PDF itself; for Word the extracted text is shown.</summary>
public sealed record ResumePreviewModel(string? FrameUrl, string DownloadUrl, string FileName, string? Text);

/// <summary>Model of _FilePreview: a PDF or a photo in the drawer.</summary>
public sealed record FilePreviewModel(string InlineUrl, string DownloadUrl, string FileName, bool IsImage);

/// <summary>Model of _DecisionPanel. The page needs a Decide handler. What: "this salary".</summary>
public sealed record DecisionPanelModel(int TaskId, string What, string RejectText);

/// <summary>Model of _SelectionToolbar: search and one filter above a list of selected candidates.</summary>
public sealed record SelectionToolbarModel(RMS.Libraries.Offers.SelectionQuery Query, RMS.Libraries.Offers.SelectionList List);

/// <summary>Model of _Timeline.</summary>
public sealed record TimelineModel(IReadOnlyList<RMS.Libraries.Candidates.TimelineEvent> Events, bool ShowApplication = false);

/// <summary>Model of _Rating: 1 to 5 as buttons.</summary>
public sealed record RatingModel(string FieldName, string Label, int? Value, bool Required = true);

/// <summary>Model of _ReasonForm: a drawer that asks for a reason, and for a number of vacancies when Vacancies is set.</summary>
public sealed record ReasonDrawerModel(string Handler, string Text, string Button, string Kind = "primary", int? Vacancies = null, string? To = null, string? Reason = null, int? VacanciesValue = null);
