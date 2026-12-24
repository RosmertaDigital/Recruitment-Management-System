namespace RMS.Dapper;

/// <summary>Bound to the "ConnectionStrings" section, as in HRMS.</summary>
public sealed class ConnectionString
{
    /// <summary>Used by the running application. Needs data access only.</summary>
    public string PrimaryDatabase { get; set; } = "";

    /// <summary>Optional schema-owner account for --migrate. Falls back to PrimaryDatabase.</summary>
    public string MigrationDatabase { get; set; } = "";
}
