using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kira.Core;

namespace Kira.Store;

/// <summary>SQLite-backed durable state for tasks, claims, grants, audit, and usage.</summary>
public sealed class Db : IDisposable
{
    private readonly string _path;
    private readonly object _lock = new();

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KIRA", "kira.db");

    public Db(string? path = null)
    {
        _path = path ?? DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA JournalMode=WAL;
            CREATE TABLE IF NOT EXISTS claims (
              Id TEXT PRIMARY KEY, Kind TEXT NOT NULL, Subject TEXT NOT NULL, Predicate TEXT NOT NULL,
              Value TEXT NOT NULL, Source TEXT NOT NULL, Confidence REAL NOT NULL, Confirmed INTEGER NOT NULL,
              CreatedAt TEXT NOT NULL, UpdatedAt TEXT NOT NULL, SupersededBy TEXT NULL);
            CREATE TABLE IF NOT EXISTS task_events (
              Seq INTEGER PRIMARY KEY AUTOINCREMENT, TaskId TEXT NOT NULL, CorrelationId TEXT NOT NULL,
              State TEXT NOT NULL, Detail TEXT NOT NULL, At TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS audit (
              Seq INTEGER PRIMARY KEY AUTOINCREMENT, Hash TEXT NOT NULL, PrevHash TEXT NOT NULL,
              CorrelationId TEXT NOT NULL, Capability TEXT NOT NULL, Target TEXT NOT NULL,
              Decision TEXT NOT NULL, Result TEXT NOT NULL, At TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS grants (
              Capability TEXT NOT NULL, Scope TEXT NOT NULL, Mode TEXT NOT NULL, ExpiresAt TEXT NULL,
              PRIMARY KEY (Capability, Scope));
            CREATE TABLE IF NOT EXISTS usage (
              Seq INTEGER PRIMARY KEY AUTOINCREMENT, Provider TEXT NOT NULL, TokensIn INTEGER NOT NULL,
              TokensOut INTEGER NOT NULL, CostInr REAL NOT NULL, At TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS ix_claims_subject ON claims(Subject);
            CREATE INDEX IF NOT EXISTS ix_task_events_task ON task_events(TaskId);
            """;
        cmd.ExecuteNonQuery();
    }

    private Microsoft.Data.Sqlite.SqliteConnection Open()
    {
        var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_path}");
        conn.Open();
        return conn;
    }

    public void SaveClaim(string id, string kind, string subject, string predicate, string value,
        string source, double confidence = 1.0, bool confirmed = true)
    {
        var now = DateTimeOffset.UtcNow.ToString("O");
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO claims(Id,Kind,Subject,Predicate,Value,Source,Confidence,Confirmed,CreatedAt,UpdatedAt,SupersededBy)
                VALUES($id,$kind,$subject,$predicate,$value,$source,$conf,$confirmed,$now,$now,NULL)
                ON CONFLICT(Id) DO UPDATE SET
                  Kind=excluded.Kind, Subject=excluded.Subject, Predicate=excluded.Predicate,
                  Value=excluded.Value, Source=excluded.Source, Confidence=excluded.Confidence,
                  Confirmed=excluded.Confirmed, UpdatedAt=excluded.UpdatedAt, SupersededBy=NULL;
                """;
            Add(cmd, "$id", id); Add(cmd, "$kind", kind); Add(cmd, "$subject", subject);
            Add(cmd, "$predicate", predicate); Add(cmd, "$value", value); Add(cmd, "$source", source);
            Add(cmd, "$conf", confidence); Add(cmd, "$confirmed", confirmed ? 1 : 0); Add(cmd, "$now", now);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Corrects a claim by superseding the old row and writing a new confirmed row.</summary>
    public string CorrectClaim(string oldId, string newValue, string source)
    {
        var newId = Guid.NewGuid().ToString("N");
        var now = DateTimeOffset.UtcNow.ToString("O");
        lock (_lock)
        {
            using var conn = Open();
            using var tx = conn.BeginTransaction();
            using (var get = conn.CreateCommand())
            {
                get.Transaction = tx;
                get.CommandText = "SELECT Kind,Subject,Predicate FROM claims WHERE Id=$id";
                Add(get, "$id", oldId);
                using var r = get.ExecuteReader();
                if (!r.Read()) { tx.Rollback(); throw new KeyNotFoundException($"Claim {oldId} not found."); }
                var kind = r.GetString(0); var subject = r.GetString(1); var predicate = r.GetString(2);
                r.Close();
                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO claims(Id,Kind,Subject,Predicate,Value,Source,Confidence,Confirmed,CreatedAt,UpdatedAt,SupersededBy)
                    VALUES($id,$kind,$subject,$predicate,$value,$source,1.0,1,$now,$now,NULL);
                    UPDATE claims SET SupersededBy=$newId, UpdatedAt=$now WHERE Id=$oldId;
                    """;
                Add(ins, "$id", newId); Add(ins, "$kind", kind); Add(ins, "$subject", subject);
                Add(ins, "$predicate", predicate); Add(ins, "$value", newValue); Add(ins, "$source", source);
                Add(ins, "$now", now); Add(ins, "$newId", newId); Add(ins, "$oldId", oldId);
                ins.ExecuteNonQuery();
            }
            tx.Commit();
        }
        return newId;
    }

    public IReadOnlyList<ClaimRecord> GetClaims(string? subject = null)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = subject is null
                ? "SELECT Id,Kind,Subject,Predicate,Value,Source,Confidence,Confirmed,CreatedAt,UpdatedAt,SupersededBy FROM claims ORDER BY UpdatedAt DESC LIMIT 500"
                : "SELECT Id,Kind,Subject,Predicate,Value,Source,Confidence,Confirmed,CreatedAt,UpdatedAt,SupersededBy FROM claims WHERE Subject=$subject ORDER BY UpdatedAt DESC LIMIT 500";
            if (subject is not null) Add(cmd, "$subject", subject);
            using var r = cmd.ExecuteReader();
            var list = new List<ClaimRecord>();
            while (r.Read())
                list.Add(new ClaimRecord(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3),
                    r.GetString(4), r.GetString(5), r.GetDouble(6), r.GetInt32(7) == 1,
                    r.GetString(8), r.GetString(9), r.IsDBNull(10) ? null : r.GetString(10)));
            return list;
        }
    }

    public void DeleteClaim(string id)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM claims WHERE Id=$id OR SupersededBy=$id";
            Add(cmd, "$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public string ExportClaims()
    {
        var payload = new { ExportedAt = DateTimeOffset.UtcNow.ToString("O"), Claims = GetClaims() };
        return JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
    }

    public void AppendTaskEvent(string taskId, string correlationId, string state, string detail)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO task_events(TaskId,CorrelationId,State,Detail,At) VALUES($t,$c,$s,$d,$at)";
            Add(cmd, "$t", taskId); Add(cmd, "$c", correlationId); Add(cmd, "$s", state);
            Add(cmd, "$d", detail); Add(cmd, "$at", DateTimeOffset.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Appends a tamper-evident audit row; returns null when the existing chain verifies.</summary>
    public string? AppendAudit(string correlationId, string capability, string target, string decision, string result)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Hash FROM audit ORDER BY Seq DESC LIMIT 1";
            var prev = cmd.ExecuteScalar() as string ?? "GENESIS";
            var at = DateTimeOffset.UtcNow.ToString("O");
            var hash = HashRow(prev, correlationId, capability, target, decision, result, at);
            using var ins = conn.CreateCommand();
            ins.CommandText = "INSERT INTO audit(Hash,PrevHash,CorrelationId,Capability,Target,Decision,Result,At) VALUES($h,$p,$c,$cap,$t,$d,$r,$at)";
            Add(ins, "$h", hash); Add(ins, "$p", prev); Add(ins, "$c", correlationId);
            Add(ins, "$cap", capability); Add(ins, "$t", target); Add(ins, "$d", decision);
            Add(ins, "$r", result); Add(ins, "$at", at);
            ins.ExecuteNonQuery();
            return VerifyLedgerLocked(conn) is null ? null : "ledger verification failed after append";
        }
    }

    public string? VerifyLedger()
    {
        lock (_lock)
        {
            using var conn = Open();
            return VerifyLedgerLocked(conn);
        }
    }

    private static string? VerifyLedgerLocked(Microsoft.Data.Sqlite.SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Hash,PrevHash,CorrelationId,Capability,Target,Decision,Result,At FROM audit ORDER BY Seq";
        using var r = cmd.ExecuteReader();
        var prev = "GENESIS";
        while (r.Read())
        {
            var expected = HashRow(prev, r.GetString(2), r.GetString(3), r.GetString(4),
                r.GetString(5), r.GetString(6), r.GetString(7));
            if (r.GetString(1) != prev || r.GetString(0) != expected)
                return $"audit chain broken at correlation {r.GetString(2)}";
            prev = r.GetString(0);
        }
        return null;
    }

    private static string HashRow(string prev, string corr, string cap, string target, string dec, string res, string at)
    {
        var text = string.Join('\u001f', prev, corr, cap, target, dec, res, at);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    public void SetGrant(string capability, string scope, string mode, DateTimeOffset? expiresAt = null)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO grants(Capability,Scope,Mode,ExpiresAt) VALUES($cap,$scope,$mode,$exp)
                ON CONFLICT(Capability,Scope) DO UPDATE SET Mode=excluded.Mode, ExpiresAt=excluded.ExpiresAt;
                """;
            Add(cmd, "$cap", capability); Add(cmd, "$scope", scope); Add(cmd, "$mode", mode);
            Add(cmd, "$exp", expiresAt?.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<GrantRecord> ListGrants()
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Capability,Scope,Mode,ExpiresAt FROM grants";
            using var r = cmd.ExecuteReader();
            var list = new List<GrantRecord>();
            while (r.Read())
                list.Add(new GrantRecord(r.GetString(0), r.GetString(1), r.GetString(2),
                    r.IsDBNull(3) ? null : DateTimeOffset.Parse(r.GetString(3))));
            return list;
        }
    }

    public void RecordUsage(string provider, int tokensIn, int tokensOut, double costInr)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO usage(Provider,TokensIn,TokensOut,CostInr,At) VALUES($p,$i,$o,$c,$at)";
            Add(cmd, "$p", provider); Add(cmd, "$i", tokensIn); Add(cmd, "$o", tokensOut);
            Add(cmd, "$c", costInr); Add(cmd, "$at", DateTimeOffset.UtcNow.ToString("O"));
            cmd.ExecuteNonQuery();
        }
    }

    public double UsageInrSince(DateTimeOffset since)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COALESCE(SUM(CostInr),0) FROM usage WHERE At >= $since";
            Add(cmd, "$since", since.ToString("O"));
            return Convert.ToDouble(cmd.ExecuteScalar());
        }
    }

    /// <summary>Totals tokens and cost since a time for the usage view.</summary>
    public (long TokensIn, long TokensOut, double CostInr) UsageTotalsSince(DateTimeOffset since)
    {
        lock (_lock)
        {
            using var conn = Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COALESCE(SUM(TokensIn),0), COALESCE(SUM(TokensOut),0), COALESCE(SUM(CostInr),0) FROM usage WHERE At >= $since";
            Add(cmd, "$since", since.ToString("O"));
            using var r = cmd.ExecuteReader();
            return r.Read() ? (r.GetInt64(0), r.GetInt64(1), r.GetDouble(2)) : (0, 0, 0);
        }
    }

    private static void Add(Microsoft.Data.Sqlite.SqliteCommand cmd, string name, object? value) =>
        cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);

    public void Dispose() { }
}

public readonly record struct ClaimRecord(string Id, string Kind, string Subject, string Predicate,
    string Value, string Source, double Confidence, bool Confirmed, string CreatedAt, string UpdatedAt, string? SupersededBy);

public readonly record struct GrantRecord(string Capability, string Scope, string Mode, DateTimeOffset? ExpiresAt);
