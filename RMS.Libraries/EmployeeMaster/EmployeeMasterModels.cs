using System.ComponentModel.DataAnnotations;
using RMS.Libraries.Shared;

namespace RMS.Libraries.EmployeeMaster;

public sealed class EmployeeQuery : ListQuery
{
    public int? DepartmentId { get; set; }
    public int? LocationId { get; set; }

    /// <summary>"no-manager", "inactive-manager" or null.</summary>
    public string? Issue { get; set; }
}

public sealed class EmployeeRow
{
    public int EmployeeId { get; set; }
    public string EmployeeCode { get; set; } = "";
    public string EmployeeName { get; set; } = "";
    public string? WorkEmail { get; set; }
    public string DepartmentName { get; set; } = "";
    public string DesignationName { get; set; } = "";
    public string? LocationName { get; set; }
    public string? GradeCode { get; set; }
    public string? ManagerName { get; set; }
    public bool? IsManagerActive { get; set; }
    public bool IsActive { get; set; }
}

public sealed class EmployeeForm : IValidatableObject
{
    public int EmployeeId { get; set; }
    public int RowVersion { get; set; }
    /// <summary>The joining this new employee comes from.</summary>
    public int? JoiningId { get; set; }

    [Display(Name = "Employee code"), Required(ErrorMessage = "Enter the employee code."), StringLength(30)]
    [RegularExpression(TextRules.CodePattern, ErrorMessage = TextRules.CodeMessage)]
    public string? Code { get; set; }

    [Display(Name = "Full name"), Required(ErrorMessage = "Enter the employee's name."), StringLength(150)]
    public string? Name { get; set; }

    [Display(Name = "Work email"), EmailAddress(ErrorMessage = "Enter a valid email address."), StringLength(200)]
    public string? Email { get; set; }

    [Display(Name = "Mobile number"), RegularExpression(@"^\+?[0-9 \-]{10,18}$", ErrorMessage = "Enter a valid mobile number."), StringLength(20)]
    public string? Mobile { get; set; }

    [Display(Name = "Department"), Required(ErrorMessage = "Choose a department.")]
    public int? DepartmentId { get; set; }

    [Display(Name = "Designation"), Required(ErrorMessage = "Choose a designation.")]
    public int? DesignationId { get; set; }

    [Display(Name = "Grade")] public int? GradeId { get; set; }
    [Display(Name = "Location")] public int? LocationId { get; set; }
    [Display(Name = "Employment type")] public int? EmploymentTypeId { get; set; }
    [Display(Name = "Business unit")] public int? BusinessUnitId { get; set; }
    [Display(Name = "Cost centre")] public int? CostCentreId { get; set; }

    [Display(Name = "Reporting manager")] public int? ReportingManagerId { get; set; }
    public string? ReportingManagerLabel { get; set; }

    [Display(Name = "Date of joining")] public DateOnly? DateOfJoining { get; set; }
    [Display(Name = "Last working date")] public DateOnly? LastWorkingDate { get; set; }
    [Display(Name = "Active")] public bool IsActive { get; set; } = true;

    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (LastWorkingDate < DateOfJoining)
            yield return new ValidationResult("The last working date cannot be before the date of joining.", [nameof(LastWorkingDate)]);
        if (!IsActive && LastWorkingDate is null)
            yield return new ValidationResult("Enter the last working date of an inactive employee.", [nameof(LastWorkingDate)]);
    }
}

public sealed class HierarchyNode
{
    public int EmployeeId { get; set; }
    public string EmployeeCode { get; set; } = "";
    public string EmployeeName { get; set; } = "";
    public string DesignationName { get; set; } = "";
    public string DepartmentName { get; set; } = "";
    public string CompanyCode { get; set; } = "";
    public int ReportCount { get; set; }
}

public sealed class EmployeeLookup
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Detail { get; set; } = "";
}
