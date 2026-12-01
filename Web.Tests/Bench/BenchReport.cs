using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Narratum.Web.Models;

namespace Narratum.Web.Tests.Bench;

/// <summary>
/// What a bench run is judged on. <see cref="Prompts"/>: every request of a page, as sent — the
/// reference the refactorings must keep identical. <see cref="Metrics"/>: deterministic checks of
/// the pages against the scenario's expectations (Docs/test-coherence/scenario.md) and rules. A
/// reader still judges the prose; these are the parts a program can count.
/// </summary>
public static partial class BenchReport
{
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    // English words seen in Cydonia's French (« precisely », « warning », « revealed »; on the live run
    // of 30/11/2026 « il ne wanted pas », « pendant thirty ans »), and others of the same kind. Words
    // French also uses (email, job, cool…) are left out.
    private static readonly string[] EnglishWords =
    [
        "precisely", "warning", "revealed", "however", "actually", "anyway", "indeed", "maybe", "whatever",
        "really", "already", "because", "something", "nothing", "everything", "suddenly", "though", "although",
        "while", "until", "without", "would", "could", "should", "the", "and", "with", "but", "then", "still",
        "wanted", "needed", "said", "asked", "told", "knew", "felt", "looked", "seemed", "thought", "didn't", "don't",
        "wasn't", "isn't", "can't", "won't", "investigate", "conflict", "thirty", "twenty", "forty", "fifty", "hundred", "thousand",
    ];

    /// <summary>Every request of a page, as the server received it.</summary>
    public static string Prompts(BenchPageResult page)
    {
        var sb = new StringBuilder();
        sb.Append("# Page ").Append(page.Page.Index.ToString("00", French)).Append(" · ").Append(page.Page.Action).Append('\n');
        sb.Append("Intention : ").Append(page.Intent).Append('\n');
        sb.Append("Consigne : ")
          .Append(page.Page.Directive is null ? "(aucune)" : $"[{page.Page.DirectiveKind ?? DirectiveKind.Evenement}] {page.Page.Directive}")
          .Append("\n\n");
        foreach (var call in page.Calls)
        {
            var p = call.Request.Parameters;
            sb.Append("## ").Append(call.Order).Append(" · ").Append(call.Agent)
              .Append(call.StructuredType is null ? string.Empty : $" → {call.StructuredType}")
              .Append(" · ").Append(call.Model).Append('\n');
            sb.Append("température ").Append(p.Temperature.ToString("0.##", CultureInfo.InvariantCulture))
              .Append(" · tokens max ").Append(p.MaxTokens)
              .Append(" · top-p ").Append(p.TopP.ToString("0.##", CultureInfo.InvariantCulture))
              .Append(" · top-k ").Append(p.TopK?.ToString(CultureInfo.InvariantCulture) ?? "-")
              .Append(" · min-p ").Append(p.MinP?.ToString("0.##", CultureInfo.InvariantCulture) ?? "-")
              .Append(" · répétition ").Append(p.RepeatPenalty?.ToString("0.##", CultureInfo.InvariantCulture) ?? "-")
              .Append('\n');
            sb.Append("### système\n").Append(call.Request.SystemPrompt).Append("\n### message\n").Append(call.Request.UserPrompt).Append("\n\n");
        }

        return sb.ToString();
    }

    /// <summary>The deterministic checks of a run, as a Markdown report.</summary>
    public static string Metrics(BenchRun run)
    {
        var settings = JsonSerializer.Deserialize<SceneSettings>(run.Scenario.Universe.SerializedSceneSettings ?? "{}") ?? SceneSettings.Default;
        var rules = run.Scenario.Rules;
        var sb = new StringBuilder();
        var failures = 0;
        void Check(bool ok, string what)
        {
            sb.Append(ok ? "- ✓ " : "- ✗ ").Append(what).Append('\n');
            if (!ok)
                failures++;
        }

        sb.Append("# Banc d'essai — ").Append(run.Live ? "génération réelle" : "partie figée rejouée").Append('\n');
        sb.Append(run.Scenario.Source).Append("\n\n");

        int? lastCounter = null;
        foreach (var page in run.Pages)
        {
            var text = page.Text;
            var scene = page.Scene;
            var clock = settings.StartDateTime is { } start && scene?.ElapsedMinutes is { } minutes ? start.AddMinutes(minutes) : (DateTime?)null;
            sb.Append("\n## Page ").Append(page.Page.Index).Append(" · ").Append(page.Page.Action)
              .Append(page.Page.Directive is null ? string.Empty : " + consigne").Append('\n');
            sb.Append("Scène en fin de page : ")
              .Append(clock?.ToString("dddd d MMMM, H' h 'mm", French) ?? "?").Append(" · ")
              .Append(scene?.Place ?? "?").Append(" · présents : ")
              .Append(scene?.Present is { Count: > 0 } present ? string.Join(", ", present) : "—").Append('\n');

            // Rules of the universe.
            if (rules.Counter is { } keptName && scene?.Counters is { } kept && kept.TryGetValue(keptName, out var value))
            {
                // P3: the code keeps the counter; the page no longer writes it.
                sb.Append("- · ").Append(keptName).Append(" tenu par le code : ").Append(value).Append('\n');
                Check(lastCounter is null || value >= lastCounter, $"{keptName} ne recule pas ({lastCounter?.ToString(CultureInfo.InvariantCulture) ?? "-"} → {value})");
                lastCounter = value;
            }
            else if (rules.Counter is { } counter)
            {
                var values = Regex.Matches(text, Regex.Escape(counter) + @"\s*:\s*(\d+)").Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToList();
                Check(values.Count > 0, $"Ligne « {counter} : N » présente");
                if (values.Count > 0)
                {
                    Check(lastCounter is null || values[^1] >= lastCounter, $"{counter} ne recule pas ({lastCounter?.ToString(CultureInfo.InvariantCulture) ?? "-"} → {values[^1]})");
                    lastCounter = values[^1];
                }
            }

            foreach (var dead in rules.Dead ?? [])
                Check(scene?.Present?.Contains(dead) != true, $"{dead} (mort) absent de la liste des présents");
            foreach (var (who, place) in rules.StaysAt ?? new Dictionary<string, string>())
                Check(scene?.Present?.Contains(who) != true || scene.Place == place, $"{who} n'est présente qu'à « {place} »");

            // Language.
            var english = EnglishWords.Where(w => Regex.IsMatch(text, $@"\b{w}\b", RegexOptions.IgnoreCase))
                .Concat(EnglishAdverb().Matches(text).Select(m => m.Value))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            Check(english.Count == 0, english.Count == 0 ? "Aucun mot anglais repéré" : $"Mots anglais : {string.Join(", ", english)}");

            var interruptions = Interruption().Matches(text).Count;
            sb.Append("- · Interphone, sonnerie, entrée ou visite mentionnées : ").Append(interruptions).Append('\n');
            foreach (var match in ThroughTheDoor().Matches(text).Select(m => m.Value.Trim()))
                sb.Append("- · Voix à travers une porte, à vérifier selon les présents : « ").Append(match).Append(" »\n");

            // What the scenario asked of this page.
            if (page.Page.Expect is { } expect)
            {
                if (expect.Place is { } place)
                    Check(scene?.Place == place, $"Lieu attendu « {place} » (obtenu : {scene?.Place ?? "?"})");
                if (expect.NotBefore is { } notBefore)
                    Check(clock >= notBefore, $"Horloge au moins à {notBefore.ToString("dddd d MMMM, H' h 'mm", French)}");
                foreach (var who in expect.Present ?? [])
                    Check(scene?.Present?.Contains(who) == true, $"{who} présent");
                foreach (var who in expect.Absent ?? [])
                    Check(scene?.Present?.Contains(who) != true, $"{who} absent");
                foreach (var word in expect.Forbidden ?? [])
                    Check(!text.Contains(word, StringComparison.Ordinal), $"« {word} » non révélé");
                if (expect.NoArrival == true)
                    Check(interruptions == 0, "Aucune arrivée ni interruption");
                if (expect.Silent is { Count: > 0 } silent)
                    sb.Append("- · À vérifier à la lecture : ").Append(string.Join(", ", silent)).Append(" ne parle pas\n");
            }
        }

        sb.Insert(0, $"<!-- {failures} vérification(s) en échec -->\n");
        return sb.ToString();
    }

    // « precisely », and an English adjective given a French ending (« genuinelement », live run of 30/11/2026).
    [GeneratedRegex(@"\b[a-z]{3,}ly\b|\b[a-z]{3,}inelement\b")]
    private static partial Regex EnglishAdverb();

    [GeneratedRegex(@"interphone|sonnerie|on frappe|frappe à la porte|une dame qui|une autre personne|demande à (vous |te )?voir|porte (capitonnée )?s'ouvre|fait entrer|entre dans (le|la|l')|apparaît", RegexOptions.IgnoreCase)]
    private static partial Regex Interruption();

    // « dit-elle d'une voix claire qui porte malgré l'épaisseur de la porte » (page 4 of the run).
    [GeneratedRegex(@"[^.!?\n«»]{0,60}(à travers|malgré l'épaisseur de|derrière) (la|cette) porte[^.!?\n«»]{0,30}", RegexOptions.IgnoreCase)]
    private static partial Regex ThroughTheDoor();
}
