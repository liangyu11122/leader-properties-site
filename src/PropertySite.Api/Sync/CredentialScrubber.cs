using System.Text;
using System.Text.RegularExpressions;

namespace PropertySite.Api.Sync;

/// <summary>
/// Reapit writes the feed account's SFTP username and password as plain-text attributes on the root &lt;propertyList&gt; element of every file.
/// Nothing reads them; this also blanks them in the copy kept in App_Data/archive so they are not persisted there either.
/// </summary>
public static partial class CredentialScrubber
{
    public static byte[] Scrub(string fileName, byte[] content)
    {
        if (!fileName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) return content;
        var head = Encoding.UTF8.GetString(content, 0, Math.Min(content.Length, 8192));
        var root = RootTag().Match(head);
        if (!root.Success) return content;
        var scrubbed = Credential().Replace(root.Value, "$1\"\"");
        if (scrubbed == root.Value) return content;
        // only the ASCII tag differs, so splice it in at the byte level and leave the rest of the file untouched
        var before = Encoding.UTF8.GetByteCount(head[..root.Index]);
        var oldLen = Encoding.UTF8.GetByteCount(root.Value);
        var tag = Encoding.UTF8.GetBytes(scrubbed);
        var result = new byte[content.Length - oldLen + tag.Length];
        Buffer.BlockCopy(content, 0, result, 0, before);
        Buffer.BlockCopy(tag, 0, result, before, tag.Length);
        Buffer.BlockCopy(content, before + oldLen, result, before + tag.Length, content.Length - before - oldLen);
        return result;
    }

    [GeneratedRegex(@"<propertyList\b[^>]*>", RegexOptions.IgnoreCase)] private static partial Regex RootTag();
    [GeneratedRegex(@"(\b(?:username|password)\s*=\s*)(?:""[^""]*""|'[^']*')", RegexOptions.IgnoreCase)] private static partial Regex Credential();
}
