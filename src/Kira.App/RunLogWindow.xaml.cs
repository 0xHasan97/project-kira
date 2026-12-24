using System.Windows;
using Kira.Store;

namespace Kira.App;

public partial class RunLogWindow : Window
{
    private readonly Db _db;
    public RunLogWindow(Db db)
    {
        InitializeComponent();
        _db = db;
        Refresh(this, new RoutedEventArgs());
    }

    private void Refresh(object sender, RoutedEventArgs e)
    {
        Rows.Items.Clear();
        foreach (var c in _db.GetClaims().Take(20))
            Rows.Items.Add($"CLAIM   {c.UpdatedAt}  {c.Subject}.{c.Predicate} = {c.Value}{(c.SupersededBy is null ? "" : " [superseded]")}");
        foreach (var line in ReadRecent("SELECT State,Detail,At FROM task_events ORDER BY Seq DESC LIMIT 40", 3))
            Rows.Items.Add(line);
        foreach (var line in ReadRecent("SELECT Decision,Capability,Result,At FROM audit ORDER BY Seq DESC LIMIT 40", 4))
            Rows.Items.Add(line);
        LedgerText.Text = "ledger: " + (_db.VerifyLedger() ?? "intact");
    }

    private IEnumerable<string> ReadRecent(string sql, int columns)
    {
        using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Db.DefaultPath}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var values = Enumerable.Range(0, columns).Select(i => r.IsDBNull(i) ? "" : r.GetValue(i).ToString());
            yield return string.Join("  |  ", values);
        }
    }
}
