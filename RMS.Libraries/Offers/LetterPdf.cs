using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using PdfSharp.Fonts;
using RMS.Libraries.OrganizationMaster;
using RMS.Libraries.Shared;

namespace RMS.Libraries.Offers;

/// <summary>Set at start-up: where the company logos are.</summary>
public sealed class LetterSettings
{
    /// <summary>A company with a file such as rtl-logo.png in this folder gets it on its letters. The others get their name.</summary>
    public string? LogoFolder { get; set; }
}

/// <summary>
/// Draws a letter. In a template a line that starts with "# " is a heading and one with "- " a bullet; an empty line
/// starts a new paragraph.
/// </summary>
public static class LetterPdf
{
    static LetterPdf() => GlobalFontSettings.UseWindowsFontsUnderWindows = true; // The server is Windows with IIS.

    public static byte[] Create(string body, LetterData data, string signatoryName, string signatoryTitle, string? logoFolder)
    {
        var document = new Document { Info = { Title = data.LetterNo, Author = data.CompanyName } };
        var normal = document.Styles[StyleNames.Normal]!;
        (normal.Font.Name, normal.Font.Size, normal.ParagraphFormat.SpaceAfter, normal.ParagraphFormat.LineSpacingRule, normal.ParagraphFormat.LineSpacing) = ("Arial", 10, 6, LineSpacingRule.Multiple, 1.15);

        var section = document.AddSection();
        var page = section.PageSetup = document.DefaultPageSetup.Clone();
        (page.PageFormat, page.TopMargin, page.BottomMargin, page.LeftMargin, page.RightMargin) = (PageFormat.A4, "4.4cm", "2.4cm", "2.4cm", "2.4cm");
        Letterhead(section, data, logoFolder);

        foreach (var block in LetterText.Fill(body, data).Split('\n'))
        {
            var line = block.Trim();
            if (line.Length == 0) continue;
            if (line == LetterText.SalaryTable) Salary(section, data);
            else if (line.StartsWith("# ")) Heading(section, line[2..]);
            else if (line.StartsWith("- "))
            {
                var bullet = section.AddParagraph(line[2..]);
                (bullet.Format.ListInfo.ListType, bullet.Format.LeftIndent, bullet.Format.FirstLineIndent, bullet.Format.SpaceAfter) = (ListType.BulletList1, "0.6cm", "-0.4cm", 3);
            }
            else section.AddParagraph(line);
        }
        Signatures(section, data, signatoryName, signatoryTitle);

        var renderer = new PdfDocumentRenderer { Document = document };
        renderer.RenderDocument();
        using var output = new MemoryStream();
        renderer.PdfDocument.Save(output);
        return output.ToArray();
    }

    private static void Letterhead(Section section, LetterData data, string? logoFolder)
    {
        var header = section.Headers.Primary;
        var logo = logoFolder is null ? null : Path.Combine(logoFolder, $"{data.CompanyCode.ToLowerInvariant()}-logo.png");
        if (logo is not null && data.CompanyCode.All(char.IsLetterOrDigit) && File.Exists(logo))
        {
            var image = header.AddParagraph().AddImage(logo);
            (image.LockAspectRatio, image.Height) = (true, "1.3cm");
        }
        var name = header.AddParagraph(data.CompanyName);
        (name.Format.Font.Bold, name.Format.Font.Size, name.Format.Borders.Bottom.Width, name.Format.Borders.DistanceFromBottom) = (true, 11, 0.5, 3);

        var footer = section.Footers.Primary.AddParagraph();
        (footer.Format.Font.Size, footer.Format.Alignment) = (8, ParagraphAlignment.Center);
        footer.AddText($"{data.LetterNo}   ·   Page ");
        footer.AddPageField();
        footer.AddText(" of ");
        footer.AddNumPagesField();
    }

    private static void Heading(Section section, string text)
    {
        var heading = section.AddParagraph(text);
        (heading.Format.Font.Bold, heading.Format.Font.Size, heading.Format.SpaceBefore, heading.Format.KeepWithNext) = (true, 12, 8, true);
    }

    private static void Salary(Section section, LetterData data)
    {
        var table = section.AddTable();
        (table.Borders.Width, table.Borders.Color, table.Format.SpaceAfter, table.TopPadding, table.BottomPadding) = (0.5, Colors.Gray, 0, 2, 2);
        table.AddColumn("8.6cm");
        foreach (var width in new[] { "3.8cm", "3.8cm" }) table.AddColumn(width).Format.Alignment = ParagraphAlignment.Right;
        var head = table.AddRow();
        (head.HeadingFormat, head.Format.Font.Bold, head.Shading.Color) = (true, true, Colors.WhiteSmoke);
        Cells(head, "Component", "A month (₹)", "A year (₹)");
        foreach (var kind in data.Lines.GroupBy(l => l.ComponentKind))
        {
            var group = table.AddRow();
            (group.Cells[0].MergeRight, group.Format.Font.Italic, group.KeepWith) = (2, true, 1);
            group.Cells[0].AddParagraph(SalaryComponentNames.Kinds.GetValueOrDefault(kind.Key, kind.Key));
            foreach (var line in kind) Cells(table.AddRow(), line.ComponentName, Figure(Math.Round(line.AnnualAmount / 12, 0, MidpointRounding.AwayFromZero)), Figure(line.AnnualAmount));
        }
        var total = table.AddRow();
        total.Format.Font.Bold = true;
        Cells(total, "Annual cost to company", "", Figure(data.ProposedCtc));
        section.AddParagraph().Format.SpaceAfter = 2;

        static void Cells(Row row, params string[] texts)
        {
            for (var i = 0; i < texts.Length; i++) row.Cells[i].AddParagraph(texts[i]);
        }
        static string Figure(decimal amount) => Money.Format(amount)[1..];
    }

    private static void Signatures(Section section, LetterData data, string signatoryName, string signatoryTitle)
    {
        var table = section.AddTable();
        table.AddColumn("8.1cm");
        table.AddColumn("8.1cm");
        var row = table.AddRow();
        row.TopPadding = 14;
        foreach (var (cell, lines) in new[]
                 {
                     (row.Cells[0], new[] { $"For {data.CompanyName}", "", "", signatoryName, signatoryTitle }),
                     (row.Cells[1], ["I accept.", "", "", data.CandidateName, "Signature and date"])
                 })
            foreach (var line in lines) cell.AddParagraph(line).Format.SpaceAfter = 2;
    }
}
