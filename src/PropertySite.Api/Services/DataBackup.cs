using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PropertySite.Api.Data;

namespace PropertySite.Api.Services;

/// <summary>
/// Consistent backups of everything that is not re-creatable: the SQLite databases (via SQLite's online backup API, safe while the app is running),
/// the downloaded listing images, the Data Protection key ring and the raw feed archive / outbox.
/// </summary>
public static class DataBackup
{
    public static readonly string[] Databases = ["propertysite.db", "schools.db"];
    public static readonly string[] Folders = ["images", "keys", "archive", "outbox"];
    private const string PreUpgradeFolder = "backups";
    private const int KeepPreUpgradeSnapshots = 5;

    /// <summary>Copies a live SQLite database into a new file, consistently (including anything still in the WAL).</summary>
    public static void BackupDatabase(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
        if (File.Exists(destination)) File.Delete(destination);
        using var src = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = source, Pooling = false }.ToString());
        using var dst = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = destination, Pooling = false }.ToString());
        src.Open();
        dst.Open();
        src.BackupDatabase(dst);
    }

    /// <summary>Writes a timestamped backup folder under <paramref name="destinationParent"/> and returns its path.</summary>
    public static string CreateFullBackup(string dataRoot, string destinationParent, DateTime? now = null)
    {
        var root = Path.GetFullPath(dataRoot);
        var target = Path.Combine(Path.GetFullPath(destinationParent), $"propertysite-backup-{(now ?? DateTime.Now):yyyyMMdd-HHmmss}");
        if (Directory.Exists(target)) throw new IOException($"Backup folder already exists: {target}");
        Directory.CreateDirectory(target);

        foreach (var db in Databases)
            if (File.Exists(Path.Combine(root, db))) BackupDatabase(Path.Combine(root, db), Path.Combine(target, db));
        foreach (var folder in Folders)
            if (Directory.Exists(Path.Combine(root, folder))) CopyDirectory(Path.Combine(root, folder), Path.Combine(target, folder));
        return target;
    }

    /// <summary>
    /// Runs the additive schema upgrade, first taking a copy of the database when the code's schema differs from the one this database was last
    /// upgraded with. The upgrader never drops or rewrites data, so this is a safety net for a bad deploy, not a migration step.
    /// </summary>
    public static void UpgradeWithSnapshot(DbContext db, string dataRoot, string databaseFile, ILogger? log = null)
    {
        var path = Path.Combine(dataRoot, databaseFile);
        var stampPath = path + ".schema";
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(db.Database.GenerateCreateScript())));
        var hasData = File.Exists(path) && new FileInfo(path).Length > 0;
        var stamp = File.Exists(stampPath) ? File.ReadAllText(stampPath).Trim() : "";

        if (hasData && stamp != fingerprint)
        {
            var dir = Path.Combine(dataRoot, PreUpgradeFolder, $"pre-upgrade-{DateTime.UtcNow:yyyyMMdd-HHmmss}");
            BackupDatabase(path, Path.Combine(dir, databaseFile));
            log?.LogInformation("Schema of {Db} changed (or first run of this version): saved a copy to {Dir} before upgrading.", databaseFile, dir);
            PrunePreUpgradeSnapshots(Path.Combine(dataRoot, PreUpgradeFolder));
        }

        SchemaUpgrader.Upgrade(db);
        File.WriteAllText(stampPath, fingerprint);
    }

    private static void PrunePreUpgradeSnapshots(string folder)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var old in Directory.GetDirectories(folder, "pre-upgrade-*").OrderByDescending(d => d, StringComparer.Ordinal).Skip(KeepPreUpgradeSnapshots))
            try { Directory.Delete(old, true); } catch { /* best effort */ }
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source)) File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), true);
        foreach (var dir in Directory.GetDirectories(source)) CopyDirectory(dir, Path.Combine(destination, Path.GetFileName(dir)));
    }
}
