using Dapper;
using Npgsql;
using RMS.Libraries.Audit;
using RMS.Libraries.Shared;

namespace RMS.Libraries.OrganizationMaster;

public static class MasterLinks
{
    /// <summary>
    /// The linked record must be usable by this company, and active unless it was already selected.
    /// Prefix is a constant such as "department", never a value from a request.
    /// </summary>
    public static async Task CheckAsync(NpgsqlTransaction tx, int companyId, AuditChanges changes, string label, string prefix, int? oldId, int? newId, string property)
    {
        if (oldId == newId) return;
        var names = (await tx.Connection!.QueryAsync<(int Id, string Name, bool Usable)>($"""
            SELECT {prefix}_id, {prefix}_name, is_active AND (company_id = @companyId OR company_id IS NULL)
            FROM {prefix}_master WHERE {prefix}_id = ANY(@Ids)
            """, new { companyId, Ids = new[] { oldId ?? 0, newId ?? 0 } }, tx)).ToDictionary(x => x.Id);
        if (newId is { } id && !(names.TryGetValue(id, out var picked) && picked.Usable))
            throw new BusinessRuleException($"Choose an active {label.ToLowerInvariant()} of this company.", property);
        changes.Add(label, oldId is { } o ? names.GetValueOrDefault(o).Name : null, newId is { } n ? names[n].Name : null);
    }
}