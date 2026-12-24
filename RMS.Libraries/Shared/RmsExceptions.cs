using Npgsql;

namespace RMS.Libraries.Shared;

/// <summary>A rule the user can act on. The message is written for them and safe to display.</summary>
public class BusinessRuleException(string message, string? field = null) : Exception(message)
{
    /// <summary>Form property the message belongs to, when there is one.</summary>
    public string? Field { get; } = field;
}

/// <summary>The record changed after the user opened it.</summary>
public sealed class StaleRecordException()
    : BusinessRuleException("Someone else changed this record while you were editing. Close this form and open it again to see the latest version.");

/// <summary>Several fields are still empty. A page shows every message, not only the first.</summary>
public sealed class IncompleteException(IReadOnlyList<(string Field, string Message)> missing)
    : BusinessRuleException(missing[0].Message, missing[0].Field)
{
    public IReadOnlyList<(string Field, string Message)> Missing { get; } = missing;
}

public sealed class RecordNotFoundException(string message = "This record does not exist, or you do not have access to it.") : Exception(message);

public sealed class ForbiddenException(string message = "You do not have permission to do this.") : Exception(message);

public static class DatabaseErrors
{
    /// <summary>
    /// Unique indexes are the final word on duplicates, because two people can save at the same moment.
    /// This turns their error into a message on the right field.
    /// </summary>
    public static async Task<T> TranslateAsync<T>(Func<Task<T>> save)
    {
        try { return await save(); }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            var index = ex.ConstraintName ?? "";
            if (index.EndsWith("_email")) throw new BusinessRuleException("This email address is already in use.", "Email");
            if (index.EndsWith("_user_name")) throw new BusinessRuleException("This user name is already taken.", "UserName");
            if (index == "ux_user_master_employee") throw new BusinessRuleException("This employee is already linked to another user.", "EmployeeId");
            if (index == "ux_requisition_replaced") throw new BusinessRuleException("Another requisition already replaces this employee.", "ReplacedEmployeeId");
            if (index == "ux_job_requisition") throw new BusinessRuleException("This requisition already has a job.");
            if (index == "ux_requisition_amendment_live") throw new BusinessRuleException("This requisition already has an amendment in progress.");
            if (index == "ux_application_job_candidate") throw new BusinessRuleException("This person has already applied for this job.", "JobId");
            if (index == "ux_candidate_consent_live") throw new BusinessRuleException("Consent is already recorded.");
            if (index == "ux_interview_round_live") throw new BusinessRuleException("This round already has an interview. Reload the page.");
            if (index == "ux_application_selection_pending") throw new BusinessRuleException("A recommendation is already waiting for HR. Reload the page.");
            if (index == "uq_interviewer_employee") throw new BusinessRuleException("This employee is already an interviewer.", "EmployeeId");
            if (index == "ux_interview_template_scope") throw new BusinessRuleException("Another active template already covers this designation and grade.", "DesignationId");
            if (index == "uq_interview_feedback") throw new BusinessRuleException("You have already submitted your feedback.");
            if (index == "ux_salary_proposal_pending") throw new BusinessRuleException("A salary proposal is already waiting for approval. Reload the page.");
            if (index == "ux_hiring_approval_live") throw new BusinessRuleException("The hire is already approved or waiting for approval. Reload the page.");
            if (index == "ux_offer_letter_live") throw new BusinessRuleException("This letter already exists. Reload the page.");
            if (index == "ux_upload_link_live") throw new BusinessRuleException("Somebody else just made a link for this candidate. Reload the page.");
            if (index == "uq_application_document_type") throw new BusinessRuleException("This document is already on the list.", "DocumentTypeId");
            if (index is "uq_document_submission_no" or "ux_document_submission_current") throw new BusinessRuleException("This document was uploaded at the same moment by somebody else. Reload the page.");
            if (index == "uq_background_check_application") throw new BusinessRuleException("The background verification has already started. Reload the page.");
            if (index == "uq_background_check_item") throw new BusinessRuleException("This check is already on the list.", "CheckId");
            if (index == "ux_letter_template_name") throw new BusinessRuleException("Another template of this kind has the same name.", "TemplateName");
            if (index.EndsWith("_code")) throw new BusinessRuleException("This code is already in use. Enter a different one.", "Code");
            if (index.EndsWith("_name")) throw new BusinessRuleException("This name is already in use. Enter a different one.", "Name");
            throw new BusinessRuleException("This record already exists.");
        }
    }
}
