using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace PropertySite.Api.Data;

/// <summary>
/// Additive, data-preserving schema upgrade for SQLite, used instead of EnsureCreated (which never touches an existing database).
/// On startup it creates missing tables and indexes and adds missing columns to existing tables, so a dev or production DB created by an
/// earlier version upgrades in place without losing data. It never drops or alters anything. Renames/removals need a manual script.
/// </summary>
public static class SchemaUpgrader
{
    public static void Upgrade(DbContext db)
    {
        var conn = db.Database.GetDbConnection();
        var wasClosed = conn.State != System.Data.ConnectionState.Open;
        if (wasClosed) conn.Open();
        try
        {
            var existingTables = Query(conn, "SELECT name FROM sqlite_master WHERE type='table'").ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (existingTables.Count == 0)
            {
                db.Database.EnsureCreated();
                return;
            }

            // new tables and indexes: EF's own create script, made idempotent
            foreach (var raw in db.Database.GenerateCreateScript().Split(";\r\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                         .SelectMany(s => s.Split(";\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
            {
                var sql = raw.Trim().TrimEnd(';');
                if (sql.StartsWith("CREATE TABLE ", StringComparison.OrdinalIgnoreCase)) sql = "CREATE TABLE IF NOT EXISTS " + sql["CREATE TABLE ".Length..];
                else if (sql.StartsWith("CREATE UNIQUE INDEX ", StringComparison.OrdinalIgnoreCase)) sql = "CREATE UNIQUE INDEX IF NOT EXISTS " + sql["CREATE UNIQUE INDEX ".Length..];
                else if (sql.StartsWith("CREATE INDEX ", StringComparison.OrdinalIgnoreCase)) sql = "CREATE INDEX IF NOT EXISTS " + sql["CREATE INDEX ".Length..];
                else continue;
                if (sql.StartsWith("CREATE TABLE", StringComparison.OrdinalIgnoreCase) || TableExists(conn, sql)) Execute(conn, sql);
            }

            // new columns on tables that already existed
            foreach (var entity in db.GetService<IDesignTimeModel>().Model.GetEntityTypes())
            {
                var table = entity.GetTableName();
                if (table == null || !existingTables.Contains(table)) continue;
                var have = Query(conn, $"SELECT name FROM pragma_table_info('{table}')").ToHashSet(StringComparer.OrdinalIgnoreCase);
                var storeObject = StoreObjectIdentifier.Table(table, entity.GetSchema());
                foreach (var prop in entity.GetProperties())
                {
                    var column = prop.GetColumnName(storeObject);
                    if (column == null || have.Contains(column)) continue;
                    var type = prop.GetColumnType();
                    var nullable = prop.IsNullable;
                    var def = nullable ? "" : " DEFAULT " + DefaultFor(type);
                    Execute(conn, $"ALTER TABLE \"{table}\" ADD COLUMN \"{column}\" {type}{(nullable ? "" : " NOT NULL")}{def}");
                }
            }
        }
        finally { if (wasClosed) conn.Close(); }
    }

    private static string DefaultFor(string columnType) =>
        columnType.ToUpperInvariant() switch
        {
            "INTEGER" or "REAL" or "NUMERIC" => "0",
            "BLOB" => "X''",
            _ => "''"
        };

    // CREATE INDEX statements for a table that does not exist (should not happen) are skipped rather than failing startup
    private static bool TableExists(System.Data.Common.DbConnection conn, string createIndexSql)
    {
        var i = createIndexSql.IndexOf(" ON ", StringComparison.OrdinalIgnoreCase);
        if (i < 0) return true;
        var rest = createIndexSql[(i + 4)..].TrimStart();
        var name = rest.StartsWith('"') ? rest[1..rest.IndexOf('"', 1)] : rest.Split(' ', '(')[0];
        return Query(conn, $"SELECT name FROM sqlite_master WHERE type='table' AND name='{name.Replace("'", "''")}'").Any();
    }

    private static List<string> Query(System.Data.Common.DbConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        var list = new List<string>();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    private static void Execute(System.Data.Common.DbConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
