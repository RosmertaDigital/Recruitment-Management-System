using System.IO.Compression;
using System.Text;
using System.Xml;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace RMS.Libraries.Candidates;

/// <summary>
/// Reads the words of a resume so it can be searched. It never fills in the candidate form: guessing
/// names and salaries from free layouts is unreliable, so people type those. A better parser, or a
/// text recognizer for scans, would replace this one method.
/// </summary>
public static class ResumeText
{
    private const int MaxCharacters = 200_000;
    private const int MaxPages = 40;
    private const int MaxXmlCharacters = 20_000_000; // A small Word file can unpack into a very large one.

    /// <summary>The text, or null when there is none, for example in a scanned PDF.</summary>
    public static string? Extract(Stream content, string contentType)
    {
        try
        {
            var text = contentType == "application/pdf" ? FromPdf(content) : FromWord(content);
            text = new string(text.Where(c => c is '\n' || !char.IsControl(c)).ToArray()).Trim();
            return text.Length == 0 ? null : text.Length > MaxCharacters ? text[..MaxCharacters] : text;
        }
        // A file can be readable for people and still confuse a parser. The upload is kept, only not searchable.
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    private static string FromPdf(Stream content)
    {
        using var pdf = PdfDocument.Open(content);
        var text = new StringBuilder();
        foreach (var page in pdf.GetPages().Take(MaxPages))
        {
            text.Append(ContentOrderTextExtractor.GetText(page)).Append('\n');
            if (text.Length > MaxCharacters) break;
        }
        return text.ToString();
    }

    private static string FromWord(Stream content)
    {
        using var zip = new ZipArchive(content, ZipArchiveMode.Read);
        using var xml = zip.GetEntry("word/document.xml")!.Open();
        using var reader = XmlReader.Create(xml, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxXmlCharacters });
        var text = new StringBuilder();
        while (reader.Read() && text.Length <= MaxCharacters)
        {
            if (reader.NodeType == XmlNodeType.Element && reader.LocalName is "tab") text.Append(' ');
            else if (reader.NodeType == XmlNodeType.Element && reader.LocalName is "br") text.Append('\n');
            else if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName is "p") text.Append('\n');
            else if (reader.NodeType is XmlNodeType.Text or XmlNodeType.SignificantWhitespace) text.Append(reader.Value);
        }
        return text.ToString();
    }
}
