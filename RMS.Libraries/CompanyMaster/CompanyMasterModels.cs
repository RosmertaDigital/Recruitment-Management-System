using System.ComponentModel.DataAnnotations;
using RMS.Libraries.Shared;

namespace RMS.Libraries.CompanyMaster;

public sealed class CompanyRow
{
    public int CompanyId { get; set; }
    public string CompanyCode { get; set; } = "";
    public string CompanyName { get; set; } = "";
    public bool IsActive { get; set; }
    public int RowVersion { get; set; }
    public int DepartmentCount { get; set; }
    public int EmployeeCount { get; set; }
    public int UserCount { get; set; }
}

public sealed class CompanyForm
{
    public int Id { get; set; }
    public int RowVersion { get; set; }

    [Display(Name = "Company code"), Required(ErrorMessage = "Enter a company code."), StringLength(20)]
    [RegularExpression(TextRules.CodePattern, ErrorMessage = TextRules.CodeMessage)]
    public string? Code { get; set; }

    [Display(Name = "Company name"), Required(ErrorMessage = "Enter the company name."), StringLength(250)]
    public string? Name { get; set; }

    [Display(Name = "Active")]
    public bool IsActive { get; set; } = true;
}
