using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PropertySite.Api.Data;
using PropertySite.Api.Services;

namespace PropertySite.Tests;

public class DataBackupTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "propsite-backup-" + Guid.NewGuid().ToString("N"));

    public DataBackupTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { /* best effort */ }
    }

    private static int Count(string dbFile, string table)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbFile, Pooling = false, Mode = SqliteOpenMode.ReadOnly }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM {table}";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private AppDbContext Db(string file) => new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={file};Pooling=False").Options);

    [Fact]
    public void Online_backup_captures_committed_rows_that_are_still_in_the_wal_of_a_database_in_use()
    {
        var live = Path.Combine(_dir, "live.db");
        using var c = new SqliteConnection($"Data Source={live};Pooling=False");
        c.Open();
        using (var cmd = c.CreateCommand()) { cmd.CommandText = "PRAGMA journal_mode=WAL; CREATE TABLE t(x); INSERT INTO t VALUES (1),(2),(3);"; cmd.ExecuteNonQuery(); }

        var copy = Path.Combine(_dir, "out", "copy.db");
        DataBackup.BackupDatabase(live, copy);
        Assert.Equal(3, Count(copy, "t"));
    }

    [Fact]
    public void Full_backup_contains_both_databases_images_and_the_key_ring_and_leaves_the_source_untouched()
    {
        var data = Path.Combine(_dir, "data");
        Directory.CreateDirectory(Path.Combine(data, "images", "18"));
        Directory.CreateDirectory(Path.Combine(data, "keys"));
        File.WriteAllText(Path.Combine(data, "images", "18", "a.jpg"), "img");
        File.WriteAllText(Path.Combine(data, "keys", "key-1.xml"), "<key/>");
        foreach (var name in new[] { "propertysite.db", "schools.db" })
        {
            using var c = new SqliteConnection($"Data Source={Path.Combine(data, name)};Pooling=False");
            c.Open();
            using var cmd = c.CreateCommand(); cmd.CommandText = "CREATE TABLE t(x); INSERT INTO t VALUES (1);"; cmd.ExecuteNonQuery();
        }

        var result = DataBackup.CreateFullBackup(data, Path.Combine(_dir, "bk"), new DateTime(2026, 12, 10, 3, 4, 5));

        Assert.EndsWith("propertysite-backup-20261210-030405", result);
        Assert.Equal(1, Count(Path.Combine(result, "propertysite.db"), "t"));
        Assert.Equal(1, Count(Path.Combine(result, "schools.db"), "t"));
        Assert.Equal("img", File.ReadAllText(Path.Combine(result, "images", "18", "a.jpg")));
        Assert.True(File.Exists(Path.Combine(result, "keys", "key-1.xml")));
        Assert.True(File.Exists(Path.Combine(data, "images", "18", "a.jpg")));
        Assert.Throws<IOException>(() => DataBackup.CreateFullBackup(data, Path.Combine(_dir, "bk"), new DateTime(2026, 12, 10, 3, 4, 5)));
    }

    [Fact]
    public void Upgrade_copies_an_existing_database_first_only_when_its_schema_stamp_differs()
    {
        var data = Path.Combine(_dir, "data");
        Directory.CreateDirectory(data);
        var file = Path.Combine(data, "propertysite.db");
        var snapshots = Path.Combine(data, "backups");

        using (var db = Db(file)) DataBackup.UpgradeWithSnapshot(db, data, "propertysite.db"); // fresh database: nothing to protect
        Assert.False(Directory.Exists(snapshots));
        Assert.True(File.Exists(file + ".schema"));

        using (var db = Db(file))
        {
            db.SuburbProfiles.Add(new PropertySite.Api.Domain.SuburbProfile { Slug = "x-nsw-2000", Suburb = "X", State = "NSW", Postcode = "2000", Summary = "keep me" });
            db.SaveChanges();
            DataBackup.UpgradeWithSnapshot(db, data, "propertysite.db"); // same schema: still no copy
        }
        Assert.False(Directory.Exists(snapshots));

        File.WriteAllText(file + ".schema", "older-schema");
        using (var db = Db(file)) DataBackup.UpgradeWithSnapshot(db, data, "propertysite.db");

        var copy = Directory.GetFiles(snapshots, "propertysite.db", SearchOption.AllDirectories).Single();
        Assert.Equal(1, Count(copy, "SuburbProfiles"));
        Assert.NotEqual("older-schema", File.ReadAllText(file + ".schema").Trim());
    }

    [Fact]
    public void Only_the_most_recent_pre_upgrade_copies_are_kept()
    {
        var data = Path.Combine(_dir, "data");
        Directory.CreateDirectory(data);
        var file = Path.Combine(data, "propertysite.db");
        using (var db = Db(file)) DataBackup.UpgradeWithSnapshot(db, data, "propertysite.db");
        for (var i = 0; i < 8; i++)
        {
            File.WriteAllText(file + ".schema", "old-" + i);
            using var db = Db(file);
            DataBackup.UpgradeWithSnapshot(db, data, "propertysite.db");
            Thread.Sleep(1100); // snapshot folders are named to the second
        }
        Assert.Equal(5, Directory.GetDirectories(Path.Combine(data, "backups")).Length);
    }
}
