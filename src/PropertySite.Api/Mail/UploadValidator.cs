using System.Security.Cryptography;
using System.Text;
using PropertySite.Api.Options;

namespace PropertySite.Api.Mail;

public record ValidatedUpload(string SafeName, string ContentType, byte[] Content, string Sha256);

/// <summary>Server-side checks for application documents: extension allow-list, size limits and magic bytes (Content-Type is never trusted).</summary>
public static class UploadValidator
{
    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".png"] = "image/png"
    };

    public static string SafeFileName(string? original)
    {
        var name = Path.GetFileName((original ?? "").Replace('\\', '/'));
        var ext = Path.GetExtension(name).ToLowerInvariant();
        var stem = Path.GetFileNameWithoutExtension(name);
        var sb = new StringBuilder();
        foreach (var c in stem) sb.Append(char.IsLetterOrDigit(c) || c is '-' or '_' or '.' or ' ' or '(' or ')' ? c : '_');
        var clean = sb.ToString().Trim(' ', '.');
        if (clean.Length == 0) clean = "document";
        if (clean.Length > 80) clean = clean[..80];
        return clean + ext;
    }

    public static bool MagicMatches(string ext, ReadOnlySpan<byte> b) => ext switch
    {
        ".pdf" => b.Length >= 5 && b[0] == '%' && b[1] == 'P' && b[2] == 'D' && b[3] == 'F' && b[4] == '-',
        ".jpg" or ".jpeg" => b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF,
        ".png" => b.Length >= 8 && b[0] == 0x89 && b[1] == 'P' && b[2] == 'N' && b[3] == 'G' && b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A,
        _ => false
    };

    /// <summary>Returns the validated upload, or an error message suitable for the applicant.</summary>
    public static (ValidatedUpload? ok, string? error) Validate(string? fileName, byte[] content, ApplicationOptions o)
    {
        var ext = Path.GetExtension(fileName ?? "").ToLowerInvariant();
        var shown = SafeFileName(fileName);
        if (!Types.TryGetValue(ext, out var type)) return (null, $"'{shown}' is not allowed. Only PDF, JPG and PNG files can be uploaded.");
        if (content.Length == 0) return (null, $"'{shown}' is empty.");
        if (content.LongLength > o.MaxFileBytes) return (null, $"'{shown}' is larger than {o.MaxFileBytes / 1024 / 1024} MB.");
        if (!MagicMatches(ext, content)) return (null, $"'{shown}' does not look like a valid {ext.TrimStart('.').ToUpperInvariant()} file.");
        return (new ValidatedUpload(shown, type, content, Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant()), null);
    }
}
