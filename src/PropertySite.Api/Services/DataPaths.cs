using Microsoft.Extensions.Options;
using PropertySite.Api.Options;

namespace PropertySite.Api.Services;

/// <summary>Resolves the writable data folder (SQLite DB, downloaded images, raw feed archive).</summary>
public class DataPaths
{
    public string Root { get; }
    public string Images => Path.Combine(Root, "images");
    public string Archive => Path.Combine(Root, "archive");
    /// <summary>ASP.NET Data Protection key ring (signs the admin cookie and antiforgery tokens). Back it up with the databases.</summary>
    public string Keys => Path.Combine(Root, "keys");

    public DataPaths(IOptions<StorageOptions> options, IHostEnvironment env)
    {
        Root = ResolveRoot(options.Value.DataPath, env.ContentRootPath);
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Images);
        Directory.CreateDirectory(Archive);
    }

    public static string ResolveRoot(string dataPath, string contentRoot) =>
        Path.GetFullPath(Path.IsPathRooted(dataPath) ? dataPath : Path.Combine(contentRoot, dataPath));

    /// <summary>Needed while the service container is still being built.</summary>
    public static string KeyRingFolder(IConfiguration configuration, string contentRoot) =>
        Path.Combine(ResolveRoot(configuration[$"{StorageOptions.Section}:{nameof(StorageOptions.DataPath)}"] ?? new StorageOptions().DataPath, contentRoot), "keys");
}
