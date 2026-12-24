using Microsoft.AspNetCore.Html;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Razor.TagHelpers;

namespace RMS.TagHelpers;

/// <summary>
/// One form field: label, input, hint and validation message, wired together for screen readers.
/// &lt;field asp-for="Form.Name" hint="..." /&gt;. Kind: text (default), password, date, time, textarea, select, switch.
/// Label text, "required" and maximum length come from the model's annotations.
/// </summary>
[HtmlTargetElement("field", TagStructure = TagStructure.WithoutEndTag)]
public sealed class FieldTagHelper(IHtmlGenerator generator) : TagHelper
{
    [HtmlAttributeName("asp-for")] public ModelExpression For { get; set; } = null!;
    public string Kind { get; set; } = "text";
    public string? Label { get; set; }
    public string? Hint { get; set; }
    public string? Placeholder { get; set; }
    public string? Autocomplete { get; set; }
    public bool Autofocus { get; set; }
    public bool Wide { get; set; }
    /// <summary>Height of a textarea.</summary>
    public int Rows { get; set; } = 3;
    /// <summary>For a value the service requires only on this form. Otherwise [Required] decides.</summary>
    public bool Required { get; set; }
    public IEnumerable<SelectListItem>? Items { get; set; }
    /// <summary>First, empty choice of a select. An empty text leaves it out.</summary>
    public string EmptyText { get; set; } = "Select";
    [ViewContext, HtmlAttributeNotBound] public ViewContext ViewContext { get; set; } = null!;

    public override void Process(TagHelperContext context, TagHelperOutput output)
    {
        var name = For.Name;
        var fullName = ViewContext.ViewData.TemplateInfo.GetFullHtmlFieldName(name);
        var id = TagBuilder.CreateSanitizedId(fullName, "_");
        var isRequired = Required || Kind != "switch" && For.Metadata.ValidatorMetadata.OfType<System.ComponentModel.DataAnnotations.RequiredAttribute>().Any();
        var maxLength = For.Metadata.ValidatorMetadata.OfType<System.ComponentModel.DataAnnotations.StringLengthAttribute>().FirstOrDefault()?.MaximumLength;

        var attributes = new Dictionary<string, object?>
        {
            ["class"] = Kind switch { "select" => "form-select", "switch" => "form-check-input", _ => "form-control" },
            ["aria-describedby"] = Hint is null ? $"{id}-error" : $"{id}-hint {id}-error"
        };
        if (isRequired) attributes["aria-required"] = "true";
        if (ViewContext.ViewData.ModelState.GetFieldValidationState(fullName) == ModelValidationState.Invalid) attributes["aria-invalid"] = "true";
        if (maxLength is not null && Kind is "text" or "textarea") attributes["maxlength"] = maxLength;
        if (Placeholder is not null) attributes["placeholder"] = Placeholder;
        if (Autocomplete is not null) attributes["autocomplete"] = Autocomplete;
        if (Autofocus) attributes["autofocus"] = "autofocus";

        IHtmlContent input = Kind switch
        {
            "password" => generator.GeneratePassword(ViewContext, For.ModelExplorer, name, null, attributes),
            "date" => generator.GenerateTextBox(ViewContext, For.ModelExplorer, name, For.Model is DateOnly d ? d.ToString("yyyy-MM-dd") : null, null, With(attributes, "type", "date")),
            "time" => generator.GenerateTextBox(ViewContext, For.ModelExplorer, name, For.Model is TimeOnly t ? t.ToString("HH:mm") : null, null, With(attributes, "type", "time")),
            "textarea" => generator.GenerateTextArea(ViewContext, For.ModelExplorer, name, Rows, 0, attributes),
            "select" => generator.GenerateSelect(ViewContext, For.ModelExplorer, EmptyText.Length > 0 ? EmptyText : null, name, Items ?? [], false, attributes),
            "switch" => generator.GenerateCheckBox(ViewContext, For.ModelExplorer, name, For.Model as bool?, With(attributes, "role", "switch")),
            _ => generator.GenerateTextBox(ViewContext, For.ModelExplorer, name, For.Model, null, attributes)
        };

        output.TagName = "div";
        output.TagMode = TagMode.StartTagAndEndTag;
        output.Attributes.SetAttribute("class", "field" + (Wide ? " field-wide" : "") + (Kind == "switch" ? " field-switch" : ""));

        var label = new TagBuilder("label");
        label.Attributes["for"] = id;
        label.InnerHtml.Append(Label ?? For.Metadata.DisplayName ?? For.Metadata.PropertyName ?? name);
        if (isRequired) label.InnerHtml.AppendHtml("<span class=\"required\" aria-hidden=\"true\">*</span>");

        if (Kind == "switch")
        {
            output.Content.AppendHtml(input).AppendHtml(label);
            output.Content.AppendHtml(generator.GenerateHiddenForCheckbox(ViewContext, For.ModelExplorer, name));
        }
        else if (Kind == "password")
        {
            output.Content.AppendHtml(label).AppendHtml("<div class=\"password-box\">").AppendHtml(input)
                .AppendHtml($"<button type=\"button\" class=\"password-toggle\" data-password-toggle aria-label=\"Show password\"><svg class=\"icon\" aria-hidden=\"true\"><use href=\"{ViewContext.HttpContext.Request.PathBase}/lib/lucide/sprite.svg#eye\"></use></svg></button></div>");
        }
        else output.Content.AppendHtml(label).AppendHtml(input);

        if (Hint is not null)
        {
            var hint = new TagBuilder("div");
            hint.Attributes["id"] = $"{id}-hint";
            hint.AddCssClass("field-hint");
            hint.InnerHtml.Append(Hint);
            output.Content.AppendHtml(hint);
        }
        var error = generator.GenerateValidationMessage(ViewContext, For.ModelExplorer, name, null, "div", new { id = $"{id}-error", @class = "field-error" });
        output.Content.AppendHtml(error);
    }

    private static Dictionary<string, object?> With(Dictionary<string, object?> attributes, string key, object value)
    {
        attributes[key] = value;
        return attributes;
    }
}
