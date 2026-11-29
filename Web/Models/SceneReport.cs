namespace Narratum.Web.Models;

/// <summary>
/// What the scene and characters agent proposes after a page (lots 3 and 7). Nothing here is
/// applied as is: <see cref="Services.CharacterRegister"/> checks each proposal (proof found in the
/// page, character in scene, trait or field of the universe's lists, bounded shift) and applies
/// what holds. The model proposes, the code decides.
/// </summary>
/// <param name="Scene">The time that passed, the place, who is present.</param>
/// <param name="Updates">Changes to characters already in the register.</param>
/// <param name="Newcomers">Characters who appear for the first time.</param>
public sealed record SceneReport(
    SceneUpdate? Scene,
    IReadOnlyList<CharacterUpdate>? Updates,
    IReadOnlyList<Newcomer>? Newcomers);

/// <summary>The scene at the end of the page.</summary>
/// <param name="ElapsedAmount">How much time the page covers (0 when it is continuous with the previous one).</param>
/// <param name="ElapsedUnit">minute, heure, jour, semaine, mois or année.</param>
/// <param name="Place">The place at the end of the page.</param>
/// <param name="Present">Who is present at the end of the page.</param>
/// <param name="Moment">The moment of the day at the end of the page (aube, matin, midi, après-midi, soir, nuit).</param>
public sealed record SceneUpdate(int ElapsedAmount, string? ElapsedUnit, string? Place, IReadOnlyList<string>? Present, string? Moment = null);

/// <summary>What the page changes for a character already known.</summary>
/// <param name="Name">The name or another name of a register sheet.</param>
/// <param name="Evolution">One sentence: where the character stands now (empty when nothing changes).</param>
/// <param name="NewFacts">0 to 3 new facts.</param>
/// <param name="NewAliases">Names the page gives the character for the first time.</param>
/// <param name="Appearance">Appearance fields that change, each with its proof.</param>
/// <param name="TraitShifts">Personality shifts (−5 to +5), each with its reason and proof.</param>
/// <param name="InitialTraits">Scores for traits that have none yet, inferred from the page.</param>
public sealed record CharacterUpdate(
    string Name,
    string? Evolution,
    IReadOnlyList<string>? NewFacts,
    IReadOnlyList<string>? NewAliases,
    IReadOnlyList<AppearanceChange>? Appearance,
    IReadOnlyList<TraitShift>? TraitShifts,
    IReadOnlyList<TraitScore>? InitialTraits);

/// <summary>A character the page introduces.</summary>
/// <param name="Name">Their name, or a descriptor (« l'Homme aux bandages »).</param>
/// <param name="Role">Their narrative function.</param>
/// <param name="Summary">One sentence.</param>
/// <param name="Proof">The passage of the page where they appear, quoted exactly.</param>
/// <param name="Appearance">What the page shows of them.</param>
/// <param name="InitialTraits">Personality scores inferred from the page.</param>
public sealed record Newcomer(
    string Name,
    string? Role,
    string? Summary,
    string? Proof,
    IReadOnlyList<AppearanceChange>? Appearance,
    IReadOnlyList<TraitScore>? InitialTraits);

/// <summary>An appearance field's new value, with the passage that shows it.</summary>
public sealed record AppearanceChange(string Field, string Value, string? Proof);

/// <summary>A personality shift, with its reason and the passage that shows it.</summary>
public sealed record TraitShift(string Trait, int Delta, string? Reason, string? Proof);

/// <summary>A starting personality score.</summary>
public sealed record TraitScore(string Trait, int Score);
