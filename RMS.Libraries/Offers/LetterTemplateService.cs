using Dapper;
using Microsoft.Extensions.Options;
using RMS.Dapper;
using RMS.Libraries.Audit;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Libraries.Shared.Time;

namespace RMS.Libraries.Offers;

/// <summary>Templates of LOI and offer letters. A change never touches letters that already exist: they are PDF files.</summary>
public sealed class LetterTemplateService(DapperRepository database, AuditService audit, IOptions<LetterSettings> settings, CurrentUser current)
{
    public bool CanManage => current.Can(Permissions.LetterTemplatesManage);

    /// <summary>A shared template changes every company, so it needs group-wide access.</summary>
    public bool CanEdit(int? companyId) => CanManage && (companyId is not null || current.Access.HasGroupWide(Permissions.LetterTemplatesManage));

    public Task<List<LetterTemplateRow>> ListAsync(CancellationToken ct = default)
    {
        current.Demand(Permissions.LetterTemplatesView, current.CompanyId);
        return database.QueryAsync<LetterTemplateRow>("""
            SELECT t.*, (SELECT count(*) FROM offer_letter_version v WHERE v.template_id = t.template_id AND v.company_id = @CompanyId)::int AS letters
            FROM letter_template t WHERE t.company_id IS NULL OR t.company_id = @CompanyId ORDER BY t.is_active DESC, t.letter_type, t.company_id NULLS LAST, lower(t.template_name)
            """, new { current.CompanyId }, ct);
    }

    public async Task<LetterTemplateForm> GetAsync(int id, CancellationToken ct = default)
    {
        current.Demand(id == 0 ? Permissions.LetterTemplatesManage : Permissions.LetterTemplatesView, current.CompanyId);
        return id == 0 ? new LetterTemplateForm { CompanyId = current.CompanyId } : await FindAsync(id, ct);
    }

    private async Task<LetterTemplateForm> FindAsync(int id, CancellationToken ct) =>
        await database.QuerySingleOrDefaultAsync<LetterTemplateForm>("SELECT * FROM letter_template WHERE template_id = @id AND (company_id IS NULL OR company_id = @CompanyId)", new { id, current.CompanyId }, ct) ?? throw new RecordNotFoundException();

    /// <summary>The template as a letter with fictional data.</summary>
    public async Task<byte[]> SampleAsync(int id, CancellationToken ct = default)
    {
        current.Demand(Permissions.LetterTemplatesView, current.CompanyId);
        var t = await FindAsync(id, ct);
        return LetterPdf.Create(t.Body!, LetterData.Sample(current.Company!.CompanyCode, current.Company.CompanyName, IndianTimeZone.Today), t.SignatoryName!, t.SignatoryTitle!, settings.Value.LogoFolder);
    }

    public Task<int> SaveAsync(LetterTemplateForm form)
    {
        current.Demand(Permissions.LetterTemplatesManage, current.CompanyId);
        var (name, signatory, title) = (TextRules.Clean(form.TemplateName), TextRules.Clean(form.SignatoryName), TextRules.Clean(form.SignatoryTitle));
        if (name is null) throw new BusinessRuleException("Enter a name.", nameof(form.TemplateName));
        if (signatory is null) throw new BusinessRuleException("Enter who signs.", nameof(form.SignatoryName));
        if (title is null) throw new BusinessRuleException("Enter the title.", nameof(form.SignatoryTitle));
        var body = TextRules.Multiline(form.Body) ?? throw new BusinessRuleException("Write the letter.", nameof(form.Body));
        return DatabaseErrors.TranslateAsync(() => database.InTransactionAsync(async tx =>
        {
            var db = tx.Connection!;
            var old = form.TemplateId == 0 ? null : await db.QuerySingleOrDefaultAsync<LetterTemplateForm>("SELECT * FROM letter_template WHERE template_id = @TemplateId AND (company_id IS NULL OR company_id = @CompanyId) FOR UPDATE", new { form.TemplateId, current.CompanyId }, tx) ?? throw new RecordNotFoundException();
            var companyId = old is null ? current.CompanyId : old.CompanyId;
            if (!CanEdit(companyId)) throw new ForbiddenException("This template is shared by all companies. Create one for your company instead.");
            if (old is not null && old.RowVersion != form.RowVersion) throw new StaleRecordException();
            var type = old?.LetterType ?? form.LetterType; // An LOI never becomes an offer letter.
            if (type is null || !LetterTypes.Names.ContainsKey(type)) throw new BusinessRuleException("Choose the letter.", nameof(form.LetterType));
            if (LetterText.Problem(body, type) is { } problem) throw new BusinessRuleException(problem, nameof(form.Body));

            var changes = new AuditChanges().Add("Letter", old is null ? null : LetterTypes.Names[type], LetterTypes.Names[type]).Add("Name", old?.TemplateName, name).Add("Signed by", old?.SignatoryName, signatory).Add("Title", old?.SignatoryTitle, title).Add("Active", old?.IsActive, form.IsActive);
            if (old is not null && old.Body != body) changes.Add(new AuditChange("Text", $"{old.Body!.Length:N0} characters", $"Changed, {body.Length:N0} characters"));
            if (old is not null && changes.Count == 0) return old.TemplateId;
            var id = await db.QuerySingleAsync<int>(old is null
                ? "INSERT INTO letter_template (company_id, letter_type, template_name, body, signatory_name, signatory_title, is_active, created_by_user_id) VALUES (@companyId, @type, @name, @body, @signatory, @title, @IsActive, @UserId) RETURNING template_id"
                : "UPDATE letter_template SET template_name = @name, body = @body, signatory_name = @signatory, signatory_title = @title, is_active = @IsActive, updated_on = now(), updated_by_user_id = @UserId, row_version = row_version + 1 WHERE template_id = @TemplateId RETURNING template_id",
                new { form.TemplateId, companyId, type, name, body, signatory, title, form.IsActive, current.UserId }, tx);
            await audit.WriteAsync(tx, old is null ? AuditActions.Created : AuditActions.Updated, "Letter template", id, name, companyId, changes);
            return id;
        }));
    }
}
