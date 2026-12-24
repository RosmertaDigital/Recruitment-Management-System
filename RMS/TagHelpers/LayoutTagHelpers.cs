using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.TagHelpers;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;
using RMS.Pages;
using RMS.Security;

namespace RMS.TagHelpers;

/// <summary>&lt;icon name="users" /&gt; - a Lucide icon from the local sprite. Decorative, so hidden from screen readers.</summary>
[HtmlTargetElement("icon", TagStructure = TagStructure.WithoutEndTag)]
public sealed class IconTagHelper : TagHelper
{
    public string Name { get; set; } = "";
    [ViewContext, HtmlAttributeNotBound] public ViewContext ViewContext { get; set; } = null!;

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        output.TagName = "svg";
        output.TagMode = TagMode.StartTagAndEndTag;
        output.AddClass("icon", HtmlEncoder.Default);
        output.Attributes.SetAttribute("aria-hidden", "true");
        output.Content.SetHtmlContent($"<use href=\"{ViewContext.HttpContext.Request.PathBase}/lib/lucide/sprite.svg#{HtmlEncoder.Default.Encode(Name)}\"></use>");
    }
}

/// <summary>&lt;page-header title="" subtitle=""&gt;action buttons&lt;/page-header&gt;</summary>
[HtmlTargetElement("page-header")]
public sealed class PageHeaderTagHelper : TagHelper
{
    public string Title { get; set; } = "";
    public string? Subtitle { get; set; }

    public override async Task ProcessAsync(TagHelperContext context, TagHelperOutput output)
    {
        var actions = await output.GetChildContentAsync();
        output.TagName = "header";
        output.TagMode = TagMode.StartTagAndEndTag; // Pages without buttons write <page-header />.
        output.Attributes.SetAttribute("class", "page-header");
        var text = new TagBuilder("div");
        var heading = new TagBuilder("h1");
        heading.InnerHtml.Append(Title);
        text.InnerHtml.AppendHtml(heading);
        if (Subtitle is not null)
        {
            var line = new TagBuilder("p");
            line.InnerHtml.Append(Subtitle);
            text.InnerHtml.AppendHtml(line);
        }
        output.Content.SetHtmlContent(text);
        if (!actions.IsEmptyOrWhiteSpace)
        {
            output.Content.AppendHtml("<div class=\"page-actions\">");
            output.Content.AppendHtml(actions);
            output.Content.AppendHtml("</div>");
        }
    }
}

/// <summary>&lt;status active="true" /&gt; or &lt;status kind="warning" text="Locked" /&gt;</summary>
[HtmlTargetElement("status", TagStructure = TagStructure.WithoutEndTag)]
public sealed class StatusTagHelper : TagHelper
{
    public bool? Active { get; set; }
    public string? Kind { get; set; }
    public string? Text { get; set; }

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        output.TagName = "span";
        output.TagMode = TagMode.StartTagAndEndTag;
        output.Attributes.SetAttribute("class", $"status status-{Kind ?? (Active == true ? "success" : "neutral")}");
        output.Content.SetContent(Text ?? (Active == true ? "Active" : "Inactive"));
    }
}

/// <summary>&lt;th sort="name" by="Model.Query"&gt;Name&lt;/th&gt; - a header link that sorts on the server.</summary>
[HtmlTargetElement("th", Attributes = "sort")]
public sealed class SortHeaderTagHelper : TagHelper
{
    public string Sort { get; set; } = "";
    public ListQuery By { get; set; } = null!;
    /// <summary>Marks the column used when the address has no sort.</summary>
    public bool Default { get; set; }
    [ViewContext, HtmlAttributeNotBound] public ViewContext ViewContext { get; set; } = null!;

    public override async Task ProcessAsync(TagHelperContext context, TagHelperOutput output)
    {
        var label = await output.GetChildContentAsync();
        var isCurrent = By.Sort == Sort || (Default && string.IsNullOrEmpty(By.Sort));
        output.Attributes.SetAttribute("aria-sort", !isCurrent ? "none" : By.Desc ? "descending" : "ascending");
        var url = ViewContext.HttpContext.Request.With(("Sort", Sort), ("Desc", isCurrent && !By.Desc ? "true" : null), ("PageNumber", null));
        var icon = !isCurrent ? "arrow-up-down" : By.Desc ? "arrow-down" : "arrow-up";
        output.Content.SetHtmlContent($"<a href=\"{HtmlEncoder.Default.Encode(url)}\">");
        output.Content.AppendHtml(label);
        output.Content.AppendHtml($"<svg class=\"icon\" aria-hidden=\"true\"><use href=\"{ViewContext.HttpContext.Request.PathBase}/lib/lucide/sprite.svg#{icon}\"></use></svg></a>");
    }
}

/// <summary>Adds the selected company to every POST form. PageGuardFilter compares it when the form is submitted.</summary>
[HtmlTargetElement("form", Attributes = "method")]
public sealed class CompanyFormTagHelper(CurrentUser current) : TagHelper
{
    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        var isPost = string.Equals(context.AllAttributes["method"]?.Value?.ToString(), "post", StringComparison.OrdinalIgnoreCase);
        if (isPost && current.Company is { } company)
            output.PostContent.AppendHtml($"<input type=\"hidden\" name=\"{PageGuardFilter.CompanyField}\" value=\"{company.CompanyId}\" />");
    }
}
