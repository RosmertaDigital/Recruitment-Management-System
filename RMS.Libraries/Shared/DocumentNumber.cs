using Dapper;
using Npgsql;
using RMS.Libraries.Shared.Time;

namespace RMS.Libraries.Shared;

/// <summary>Readable numbers such as RTL-REQ-2026-0001, counted per company, series and calendar year.</summary>
public static class DocumentNumber
{
    public const string Requisition = "REQ";
    public const string Job = "JOB";
    public const string Application = "APP";
    public const string LetterOfIntent = "LOI";
    public const string OfferLetter = "OFR";

    /// <summary>
    /// The counter row stays locked until the caller commits, so two users can never receive the same
    /// number, and a rolled back save does not use one up.
    /// </summary>
    public static async Task<string> NextAsync(NpgsqlTransaction tx, int companyId, string series)
    {
        var year = IndianTimeZone.Today.Year;
        var number = await tx.Connection!.QuerySingleAsync<int>("""
            INSERT INTO document_counter (company_id, series, series_year, last_number) VALUES (@companyId, @series, @year, 1)
            ON CONFLICT (company_id, series, series_year) DO UPDATE SET last_number = document_counter.last_number + 1 RETURNING last_number
            """, new { companyId, series, year }, tx);
        var company = await tx.Connection!.QuerySingleAsync<string>("SELECT company_code FROM company_master WHERE company_id = @companyId", new { companyId }, tx);
        return $"{company}-{series}-{year}-{number:0000}";
    }
}
