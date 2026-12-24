using System.ComponentModel.DataAnnotations;

namespace RMS.Libraries.RoleMaster;

public sealed class RoleRow
{
    public int RoleId { get; set; }
    public string RoleName { get; set; } = "";
    public string? Description { get; set; }
    public bool IsSuperAdmin { get; set; }
    public bool IsActive { get; set; }
    public int PermissionCount { get; set; }
    public int UserCount { get; set; }
}

public sealed class PermissionRow
{
    public string PermissionCode { get; set; } = "";
    public string ModuleName { get; set; } = "";
    public string PermissionName { get; set; } = "";
    public string Description { get; set; } = "";
}

public sealed class RoleForm
{
    public int RoleId { get; set; }
    public int RowVersion { get; set; }
    public bool IsSuperAdmin { get; set; }

    [Display(Name = "Role name"), Required(ErrorMessage = "Enter a role name."), StringLength(100)]
    public string? Name { get; set; }

    [Display(Name = "Description"), StringLength(300)]
    public string? Description { get; set; }

    [Display(Name = "Active")] public bool IsActive { get; set; } = true;
    public string[] Permissions { get; set; } = [];
}
