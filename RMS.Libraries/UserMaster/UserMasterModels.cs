using System.ComponentModel.DataAnnotations;
using RMS.Libraries.Shared;

namespace RMS.Libraries.UserMaster;

public sealed class UserQuery : ListQuery
{
    public int? RoleId { get; set; }
}

public sealed class UserRow
{
    public int UserId { get; set; }
    public string UserName { get; set; } = "";
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public string? Roles { get; set; }
    public DateTime? LastLoginOn { get; set; }
    public bool IsLocked { get; set; }
    public bool IsActive { get; set; }
}

public sealed class UserDetail
{
    public int UserId { get; set; }
    public string UserName { get; set; } = "";
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public int? EmployeeId { get; set; }
    public string? EmployeeLabel { get; set; }
    public bool IsActive { get; set; }
    public bool IsLocked { get; set; }
    public bool MustChangePassword { get; set; }
    public DateTime? LastLoginOn { get; set; }
    public DateTime CreatedOn { get; set; }
    public int RowVersion { get; set; }
    public List<AssignmentRow> Assignments { get; set; } = [];

    /// <summary>The signed-in user may edit this account, reset its password or deactivate it.</summary>
    public bool CanAdminister { get; set; }
    public bool IsSelf { get; set; }
}

public sealed class AssignmentRow
{
    public int AssignmentId { get; set; }
    public int UserId { get; set; }
    public int? CompanyId { get; set; }
    public string? CompanyCode { get; set; }
    public string? CompanyName { get; set; }
    public string RoleName { get; set; } = "";
    public bool AllDepartments { get; set; }
    public string? Departments { get; set; }
    public string[] Permissions { get; set; } = [];
    public bool CanRemove { get; set; }
}

public sealed class UserForm
{
    public int UserId { get; set; }
    public int RowVersion { get; set; }

    [Display(Name = "Full name"), Required(ErrorMessage = "Enter the person's name."), StringLength(150)]
    public string? FullName { get; set; }

    [Display(Name = "User name"), Required(ErrorMessage = "Enter a user name."), StringLength(100, MinimumLength = 3, ErrorMessage = "Use 3 to 100 characters.")]
    [RegularExpression(@"^[A-Za-z0-9][A-Za-z0-9._@\-]*$", ErrorMessage = "Use letters, numbers and . _ - @ only.")]
    public string? UserName { get; set; }

    [Display(Name = "Email"), Required(ErrorMessage = "Enter an email address."), EmailAddress(ErrorMessage = "Enter a valid email address."), StringLength(200)]
    public string? Email { get; set; }

    [Display(Name = "Linked employee")] public int? EmployeeId { get; set; }
    public string? EmployeeLabel { get; set; }

    /// <summary>First role in the selected company. Only used when adding a user.</summary>
    [Display(Name = "Role")] public int? RoleId { get; set; }
}

public sealed class AssignmentForm
{
    public int UserId { get; set; }

    /// <summary>0 means every company.</summary>
    [Display(Name = "Company"), Required(ErrorMessage = "Choose a company.")] public int? CompanyId { get; set; }
    [Display(Name = "Role"), Required(ErrorMessage = "Choose a role.")] public int? RoleId { get; set; }
    [Display(Name = "All departments")] public bool AllDepartments { get; set; } = true;
    public int[] DepartmentIds { get; set; } = [];
}

public sealed class DepartmentOption
{
    public int CompanyId { get; set; }
    public int DepartmentId { get; set; }
    public string DepartmentName { get; set; } = "";
}

/// <summary>Shown to the administrator once. It is never stored or logged.</summary>
public sealed record TemporaryPassword(int UserId, string UserName, string Password);
