using System.Text;
using FluentAssertions;
using Xunit;
using Xunit.Abstractions;

namespace Narratum.Web.Tests.Bench;

/// <summary>
/// The bench (design « conception-prompts », étape 0), on the « Cabinet Delorme » run of 30/11/2026.
/// <para>
/// Scripted (always): the frozen run is replayed through the real application without a model;
/// every request of every page, and the metrics, must match the references in
/// <c>Bench/Delorme/reference</c>. A refactoring that keeps the prompts keeps the references; a
/// change meant to alter them is approved with <c>NARRATUM_BENCH_APPROVE=1</c>, and the diff is
/// reviewed like code.
/// </para>
/// <para>
/// Live (never by default): <c>NARRATUM_BENCH_LIVE=1</c> sends the scenario to the real models
/// (LM Studio must have the universe's model loaded) and writes the pages and the metrics to
/// <c>Docs/test-coherence/bench-runs</c>. It costs a generation: only with the author's agreement.
/// </para>
/// </summary>
[Collection(BenchCollection.Name)]
public sealed class DelormeBenchTests
{
    private const string Scenario = "Delorme";
    private readonly ITestOutputHelper _output;

    public DelormeBenchTests(ITestOutputHelper output) => this._output = output;

    private static bool Approve => Environment.GetEnvironmentVariable("NARRATUM_BENCH_APPROVE") == "1";

    private static string ReferenceFolder => Path.Combine(BenchPaths.BenchFolder(), Scenario, "reference");

    [Fact]
    public async Task ScriptedRun_PromptsAndMetricsMatchTheReference()
    {
        var run = await BenchRunner.RunAsync(BenchScenario.Load(Scenario));

        run.Pages.Should().HaveCount(10);
        run.Pages.Should().OnlyContain(p => p.Calls.Count > 0);

        var mismatches = new List<string>();
        foreach (var page in run.Pages)
            Compare($"page-{page.Page.Index:00}.md", BenchReport.Prompts(page), mismatches);
        Compare("metrics.md", BenchReport.Metrics(run), mismatches);

        mismatches.Should().BeEmpty(
            "the prompts and metrics must stay those of the reference; if the change is wanted, rerun with NARRATUM_BENCH_APPROVE=1 and review the diff");
    }

    [Fact]
    public async Task LiveRun_WritesPagesAndMetrics()
    {
        if (Environment.GetEnvironmentVariable("NARRATUM_BENCH_LIVE") != "1")
        {
            this._output.WriteLine("Skipped: set NARRATUM_BENCH_LIVE=1 to send the scenario to the real models.");
            return;
        }

        var folder = Path.Combine(BenchPaths.RepositoryRoot(), "Docs", "test-coherence", "bench-runs", $"{DateTime.Now:yyyyMMdd-HHmm}-{Scenario}");
        Directory.CreateDirectory(folder);
        var run = await BenchRunner.RunAsync(BenchScenario.Load(Scenario), live: true, keepDatabaseAs: Path.Combine(folder, "run.db"));

        var pages = new StringBuilder();
        foreach (var page in run.Pages)
            pages.Append("## Page ").Append(page.Page.Index).Append("\n\nIntention : ").Append(page.Intent)
                 .Append("\n\nConsigne : ").Append(page.Page.Directive ?? "(aucune)").Append("\n\n").Append(page.Text).Append("\n\n");
        await File.WriteAllTextAsync(Path.Combine(folder, "pages.md"), pages.ToString());
        await File.WriteAllTextAsync(Path.Combine(folder, "metrics.md"), BenchReport.Metrics(run));
        this._output.WriteLine($"Written to {folder} (slot {run.Slot}).");
    }

    private void Compare(string file, string actual, List<string> mismatches)
    {
        var path = Path.Combine(ReferenceFolder, file);
        if (Approve)
        {
            Directory.CreateDirectory(ReferenceFolder);
            File.WriteAllText(path, actual, new UTF8Encoding(false));
            this._output.WriteLine($"Approved {file}");
            return;
        }

        if (!File.Exists(path))
        {
            mismatches.Add($"{file}: no reference yet");
            return;
        }

        var expected = File.ReadAllText(path);
        if (string.Equals(actual, expected, StringComparison.Ordinal))
            return;

        var i = 0;
        while (i < actual.Length && i < expected.Length && actual[i] == expected[i])
            i++;
        var line = expected[..Math.Min(i, expected.Length)].Count(c => c == '\n') + 1;
        string Around(string s) => s.Substring(Math.Max(0, i - 40), Math.Min(s.Length - Math.Max(0, i - 40), 80)).Replace("\n", "\\n");
        mismatches.Add($"{file}, line {line}: expected «{Around(expected)}» got «{Around(actual)}»");
    }
}

/// <summary>The bench boots the whole application: its tests run one at a time.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class BenchCollection
{
    public const string Name = "Bench";
}
