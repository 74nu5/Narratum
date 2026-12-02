using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Narratum.Web.Tests.Bench;

/// <summary>
/// A frozen story run for the bench (design « conception-prompts », étape 0): the universe, then
/// for each page what the player and the author asked and what the agents answered. Replayed with
/// <see cref="ScriptedLlmClient"/>, it drives the real pipeline without a model.
/// </summary>
public sealed record BenchScenario(
    string Source,
    string UniverseId,
    BenchUniverse Universe,
    string PlayedCharacter,
    BenchProfile Profile,
    string? Page0Summary,
    string? ChapterSummary,
    string? GlobalSummary,
    BenchRules Rules,
    IReadOnlyList<BenchPage> Pages)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Loads a scenario of the bench folder (next to this source file).</summary>
    public static BenchScenario Load(string name)
    {
        var path = Path.Combine(BenchPaths.BenchFolder(), name, "scenario.json");
        return JsonSerializer.Deserialize<BenchScenario>(File.ReadAllText(path), Json)
            ?? throw new InvalidOperationException($"Empty scenario {path}");
    }
}

/// <summary>The universe, as its database row stores it.</summary>
public sealed record BenchUniverse(
    string Name,
    string GenreStyle,
    string? Description,
    string? NarrativeStyle,
    string? SerializedCharacters,
    string? SerializedLocations,
    string? OpeningAction,
    string? DefaultModel,
    string? Prologue,
    string? Objective,
    string? NarratorRules,
    string? SerializedAppearanceFields,
    string? SerializedPersonalityTraits,
    string? SerializedSceneSettings,
    string? NarrationPerson,
    string? SerializedDynamics = null);

/// <summary>The writer model's profile during the run.</summary>
public sealed record BenchProfile(double? Temperature, int? MaxTokens);

/// <summary>What must hold on every page of the run.</summary>
/// <param name="Dead">Characters who can never be present.</param>
/// <param name="StaysAt">Characters who never leave a place (Inès at the reception).</param>
/// <param name="Counter">The counter the narrator writes on the last line (« Soupçons : N »).</param>
public sealed record BenchRules(
    IReadOnlyList<string>? Dead,
    IReadOnlyDictionary<string, string>? StaysAt,
    string? Counter);

/// <summary>One page: the request, the frozen answers, and what the scenario expects of it.</summary>
/// <param name="Action">ouverture, continuer or premier-choix: what a live run sends.</param>
/// <param name="Intent">The intent sent in the frozen run.</param>
/// <param name="Scene">The scene agent's answer; null when it failed in the frozen run.</param>
public sealed record BenchPage(
    int Index,
    string Action,
    string Intent,
    string? Directive,
    string Text,
    IReadOnlyList<string> Notes,
    string? Summary,
    IReadOnlyList<BenchChoice> Choices,
    BenchScene? Scene,
    BenchExpect? Expect,
    Narratum.Web.Models.DirectiveKind? DirectiveKind = null,
    BenchJump? Jump = null,
    bool AllowsReveal = false);

/// <summary>Where and when a jump lands (étape 2): a date (calendar universes) and a place.</summary>
public sealed record BenchJump(DateTime? At, string? Place);

public sealed record BenchChoice(string Text, string Description);

/// <summary>The scene agent's frozen answer: time spent, place, who is present, who arrives.</summary>
public sealed record BenchScene(int ElapsedMinutes, string? Place, IReadOnlyList<string> Present, IReadOnlyList<BenchNewcomer> Newcomers);

public sealed record BenchNewcomer(string Name, string? Role, string? Summary, string? Proof);

/// <summary>What the scenario asked of a page (Docs/test-coherence/scenario.md).</summary>
/// <param name="Kind">saut (a jump in time or place) or sujet (the whole page is one scene).</param>
/// <param name="NotBefore">The scene's clock must have reached this date.</param>
/// <param name="Speakers">Who the directive makes speak.</param>
/// <param name="Silent">Who must not speak.</param>
/// <param name="Forbidden">Words the page must not contain (a secret not to reveal).</param>
/// <param name="NoArrival">Nobody arrives, nothing interrupts.</param>
public sealed record BenchExpect(
    string? Kind,
    string? Place,
    DateTime? NotBefore,
    IReadOnlyList<string>? Present,
    IReadOnlyList<string>? Absent,
    IReadOnlyList<string>? Speakers,
    IReadOnlyList<string>? Silent,
    IReadOnlyList<string>? Forbidden,
    bool? NoArrival);

/// <summary>Where the bench's files live in the source tree.</summary>
public static class BenchPaths
{
    /// <summary>The <c>Bench</c> folder of the test project's sources.</summary>
    public static string BenchFolder([CallerFilePath] string here = "") => Path.GetDirectoryName(here)!;

    /// <summary>The repository root (the folder of <c>Narratum.slnx</c>).</summary>
    public static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(BenchFolder());
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Narratum.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Narratum.slnx not found above the bench folder.");
    }
}
