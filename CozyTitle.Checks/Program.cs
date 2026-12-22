using CozyTitle.Checks;

// Automated checks for everything that doesn't need the game. Run with: dotnet run --project CozyTitle.Checks
// Each line prints PASS or FAIL, and the program ends with an error code if anything failed, so a build can stop on it.
// The groups don't share anything (each server group has its own server and database), so they run at the same time.
var groups = new (string Name, Func<Report, Task> Run)[]
{
    ("Titles and gradients", r => { TitleChecks.Run(r); return Task.CompletedTask; }),
    ("Identity", ServerChecks.Identity),
    ("Permissions", ServerChecks.Permissions),
    ("Titles on the server", ServerChecks.Titles),
    ("Blocking", ServerChecks.Blocking),
    ("Waiting for changes", ServerChecks.WaitingForChanges),
    ("Limits", ServerChecks.LimitsHold),
    ("Deleting, expiry and backups", ServerChecks.Upkeep),
    ("Many at once", ServerChecks.ManyAtOnce),
    ("The plugin connecting", ClientChecks.Connecting),
    ("The plugin asking and answering", ClientChecks.Friendship),
    ("The plugin sending", ClientChecks.Sending),
    ("The plugin receiving", ClientChecks.Receiving),
    ("Keeping a title on", ClientChecks.Keeping),
};
var reports = await Task.WhenAll(groups.Select(g => Task.Run(async () =>
{
    var report = new Report();
    try { await g.Run(report); }
    catch (Exception ex) { report.Check($"{g.Name} stopped early: {ex.GetType().Name}: {ex.Message} {ex.StackTrace?.Split('\n').LastOrDefault(l => l.Contains("Checks."))?.Trim()}", false); }
    return (g.Name, Report: report);
})));
foreach (var (name, report) in reports) Console.WriteLine($"\n{name}\n{report.Text}");
var failed = reports.Sum(r => r.Report.Failed);
Console.WriteLine(failed == 0 ? $"All {reports.Sum(r => r.Report.Count)} checks passed." : $"{failed} failed.");
return failed == 0 ? 0 : 1;

namespace CozyTitle.Checks
{
    sealed class Report
    {
        private readonly System.Text.StringBuilder text = new();
        public int Failed { get; private set; }
        public int Count { get; private set; }
        public string Text => text.ToString();

        public void Check(string what, bool ok)
        {
            Count++;
            if (!ok) Failed++;
            text.AppendLine($"  {(ok ? "PASS" : "FAIL")}  {what}");
        }
    }
}
