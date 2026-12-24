using System.IO.Compression;
using System.Security.Cryptography;
using Dapper;
using Microsoft.Extensions.Options;
using Npgsql;
using RMS.Libraries.Shared;
using RMS.Libraries.Shared.Security;

namespace RMS.Libraries.Files;

/// <summary>The "Storage" section.</summary>
public sealed class StorageSettings
{
    /// <summary>Folder for uploaded documents. Must be outside the web folder.</summary>
    public string FilesPath { get; set; } = "";
}

/// <summary>What may be uploaded where.</summary>
public enum FileKind
{
    /// <summary>PDF or Word: resumes and job descriptions.</summary>
    Text,
    /// <summary>PDF or a photo: what candidates photograph or scan.</summary>
    Scan,
    /// <summary>PDF only: letters.</summary>
    Pdf
}

/// <summary>A file as received. The name and type come from the browser and are not trusted.</summary>
public sealed record UploadedFile(string FileName, long Length, Func<Stream> Open);

public sealed class StoredFile
{
    public Guid FileId { get; set; }
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public long SizeBytes { get; set; }
}

/// <summary>
/// Documents on disk, outside wwwroot, named only by their id. There is no address that leads to a
/// file: a page checks access to the record first and then streams it.
/// </summary>
public sealed class FileStore(IOptions<StorageSettings> settings, CurrentUser current)
{
    public const long MaxBytes = 5 * 1024 * 1024;
    private const string Field = "File";

    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".png"] = "image/png"
    };

    private static (string[] Extensions, string Text) Accepted(FileKind kind) => kind switch
    {
        FileKind.Scan => ([".pdf", ".jpg", ".jpeg", ".png"], "PDF, JPG or PNG"), FileKind.Pdf => ([".pdf"], "PDF"), _ => ([".pdf", ".docx"], "PDF or Word (.docx)")
    };

    private string PathOf(Guid id) => Path.Combine(settings.Value.FilesPath, id.ToString("N"));

    /// <summary>Checks and stores an uploaded file. If the caller's transaction fails, it must call Delete, or use KeepAsync.</summary>
    public async Task<Guid> SaveAsync(NpgsqlTransaction tx, int companyId, UploadedFile file, FileKind kind = FileKind.Text)
    {
        if (string.IsNullOrWhiteSpace(settings.Value.FilesPath)) throw new BusinessRuleException("File upload is not set up on this server. Ask your administrator.", Field);
        var name = CleanName(file.FileName);
        var accepted = Accepted(kind);
        if (!accepted.Extensions.Contains(Path.GetExtension(name).ToLowerInvariant())) throw new BusinessRuleException($"Upload a {accepted.Text} file.", Field);
        if (file.Length is 0 or > MaxBytes) throw new BusinessRuleException(file.Length == 0 ? "This file is empty." : "The file is larger than 5 MB.", Field);

        using var content = new MemoryStream();
        await using (var source = file.Open()) await source.CopyToAsync(content);
        if (content.Length > MaxBytes) throw new BusinessRuleException("The file is larger than 5 MB.", Field);
        var bytes = content.ToArray();
        if (!IsGenuine(Path.GetExtension(name), bytes)) throw new BusinessRuleException($"This file is damaged, or is not really a {accepted.Text} file.", Field);
        return await StoreAsync(tx, companyId, name, bytes);
    }

    /// <summary>Stores a file that RMS made itself.</summary>
    public Task<Guid> SaveOwnAsync(NpgsqlTransaction tx, int companyId, string fileName, byte[] bytes) => string.IsNullOrWhiteSpace(settings.Value.FilesPath)
        ? throw new BusinessRuleException("File storage is not set up on this server. Ask your administrator.") : StoreAsync(tx, companyId, CleanName(fileName), bytes);

    /// <summary>Runs a save that adds the ids of new files to a list. When it fails, those files are removed again.</summary>
    public async Task<T> KeepAsync<T>(Func<List<Guid>, Task<T>> save)
    {
        var added = new List<Guid>();
        try { return await save(added); }
        catch
        {
            foreach (var id in added) Delete(id);
            throw;
        }
    }

    private async Task<Guid> StoreAsync(NpgsqlTransaction tx, int companyId, string name, byte[] bytes)
    {
        var type = Types[Path.GetExtension(name)];
        var id = Guid.NewGuid();
        Directory.CreateDirectory(settings.Value.FilesPath);
        await File.WriteAllBytesAsync(PathOf(id), bytes);
        await tx.Connection!.ExecuteAsync("""
            INSERT INTO stored_file (file_id, company_id, file_name, content_type, size_bytes, sha256, uploaded_by_user_id)
            VALUES (@id, @companyId, @name, @type, @Size, @Hash, @UserId)
            """, new { id, companyId, name, type, Size = bytes.LongLength, Hash = Convert.ToHexString(SHA256.HashData(bytes)), UserId = current.IsAuthenticated ? current.UserId : (int?)null }, tx);
        return id;
    }

    public Stream Open(Guid id)
    {
        var path = PathOf(id);
        return File.Exists(path) ? File.OpenRead(path) : throw new RecordNotFoundException("The file is missing from the server. Tell your administrator.");
    }

    public void Delete(Guid? id)
    {
        if (id is { } value) File.Delete(PathOf(value));
    }

    /// <summary>The extension alone proves nothing, so the content must match it.</summary>
    public static bool IsGenuine(string extension, byte[] bytes)
    {
        switch (extension.ToLowerInvariant())
        {
            case ".pdf": return bytes.AsSpan().StartsWith("%PDF-"u8);
            case ".jpg" or ".jpeg": return bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]);
            case ".png": return bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        }
        try
        {
            using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            return zip.GetEntry("word/document.xml") is not null && !zip.Entries.Any(e => e.Name.Equals("vbaProject.bin", StringComparison.OrdinalIgnoreCase));
        }
        catch (InvalidDataException) { return false; }
    }

    private static string CleanName(string name)
    {
        name = name[(name.LastIndexOfAny(['/', '\\']) + 1)..];
        name = new string(name.Where(c => !char.IsControl(c) && !"\"<>|:*?".Contains(c)).ToArray()).Trim();
        var extension = Path.GetExtension(name);
        var stem = Path.GetFileNameWithoutExtension(name);
        return (stem.Length > 150 ? stem[..150] : stem.Length == 0 ? "document" : stem) + extension;
    }
}
