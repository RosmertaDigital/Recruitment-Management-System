using System.ComponentModel.DataAnnotations;
using RMS.Libraries.Shared;

namespace RMS.Libraries.OrganizationMaster;

public sealed class MasterRow
{
    public int Id { get; set; }
    public int? CompanyId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsActive { get; set; }
    public int RowVersion { get; set; }
    public int UsageCount { get; set; }

    /// <summary>Display text of the extra fields, by column name.</summary>
    public Dictionary<string, string?> Display { get; set; } = [];
}

public sealed class MasterForm
{
    public int Id { get; set; }
    public int RowVersion { get; set; }

    [Display(Name = "Code"), Required(ErrorMessage = "Enter a code."), StringLength(20, ErrorMessage = "Use at most 20 characters.")]
    [RegularExpression(TextRules.CodePattern, ErrorMessage = TextRules.CodeMessage)]
    public string? Code { get; set; }

    [Display(Name = "Name"), Required(ErrorMessage = "Enter a name."), StringLength(150, ErrorMessage = "Use at most 150 characters.")]
    public string? Name { get; set; }

    [Display(Name = "Active")]
    public bool IsActive { get; set; } = true;

    /// <summary>Available to every company. Fixed once the record exists, because other companies may use it.</summary>
    [Display(Name = "Share with all companies")]
    public bool IsShared { get; set; }

    /// <summary>Raw values of the extra fields, by column name.</summary>
    public Dictionary<string, string?> Values { get; set; } = [];

    /// <summary>Current label for a picked employee, so the picker can show a name.</summary>
    public Dictionary<string, string?> Labels { get; set; } = [];
}
