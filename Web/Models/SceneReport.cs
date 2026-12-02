namespace Narratum.Web.Models;

using System.Text.Json.Serialization;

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

/// <summary>
/// The scene at the end of the page: the scene agent's answer (P4 of the prompt audit — a call of
/// its own since the run of 30/11/2026, where the scene, last of a long report, was cut with it).
/// </summary>
/// <param name="ElapsedAmount">How much time the page covers (0 when it is continuous with the previous one).</param>
/// <param name="ElapsedUnit">minute, heure, jour, semaine, mois or année.</param>
/// <param name="Place">The place at the end of the page.</param>
/// <param name="Present">Who is present at the end of the page.</param>
/// <param name="Moment">The moment of the day at the end of the page (aube, matin, midi, après-midi, soir, nuit), only when the page hints at it.</param>
/// <param name="TimeProof">The passage that shows more than an hour passing, when the page covers that much.</param>
/// <param name="PlaceProof">The passage of the end of the page that shows where it ends (the new place, when it changes).</param>
/// <remarks>
/// The model writes the fields in this order, the passage first: seen on the live bench of 01/12/2026,
/// asked for the place first and the passage last, the agent kept the start-of-page scene and then
/// invented passages to back it (« Delorme consulte sa montre », in no page).
/// </remarks>
public sealed record SceneUpdate(
    [property: JsonPropertyOrder(4)] int ElapsedAmount,
    [property: JsonPropertyOrder(5)] string? ElapsedUnit,
    [property: JsonPropertyOrder(1)] string? Place,
    [property: JsonPropertyOrder(2)] IReadOnlyList<string>? Present,
    [property: JsonPropertyOrder(6)] string? Moment = null,
    [property: JsonPropertyOrder(3)] string? TimeProof = null,
    [property: JsonPropertyOrder(0)] string? PlaceProof = null);

/// <summary>The counters agent's answer: the passages of the page where each counter's rule may apply (P3).</summary>
public sealed record CounterReport(IReadOnlyList<CounterReading>? Counters);

/// <summary>
/// The passages of the page where a counter's rule may apply, each judged apart; the code counts.
/// Seen on the live bench of 01/12/2026: asked for a number and then its passage, the agent answered
/// 0 and no passage on all ten pages, Delorme's plain evasions included.
/// </summary>
/// <param name="Name">The counter's name.</param>
/// <param name="Moments">Each passage, its reading and what the rule gives for it.</param>
public sealed record CounterReading(string Name, IReadOnlyList<CounterMoment>? Moments);

/// <summary>A passage of the page where a counter's rule may apply, in the order the model writes it: question, passage, who, reason, verdict.</summary>
/// <param name="Question">For a rule about answers (« une question de Claire »), the question this passage answers, word for word; written first.</param>
/// <param name="Passage">The passage, word for word.</param>
/// <param name="Who">The character it is about (who lies, who evades…): a rule that names a character only counts for them.</param>
/// <param name="Reason">In a few words, what it does (an evasion, a lie, a straight answer…).</param>
/// <param name="Change">What the rule gives for it (0 when it does not apply).</param>
public sealed record CounterMoment(
    string? Passage,
    string? Who,
    string? Reason,
    int Change,
    [property: JsonPropertyOrder(-1)] string? Question = null);

/// <summary>The characters agent's answer: what the page changes for the characters, without the scene.</summary>
/// <param name="Updates">Changes to characters already in the register.</param>
/// <param name="Newcomers">Characters who appear for the first time.</param>
public sealed record CharacterReport(
    IReadOnlyList<CharacterUpdate>? Updates,
    IReadOnlyList<Newcomer>? Newcomers);

/// <summary>What the page changes for a character already known.</summary>
/// <param name="Name">The name or another name of a register sheet.</param>
/// <param name="Evolution">One sentence: where the character stands now (empty when nothing changes).</param>
/// <param name="NewFacts">0 to 3 new facts.</param>
/// <param name="NewAliases">Names the page gives the character for the first time.</param>
/// <param name="Gestures">What the page shows of what the character wears, gesture by gesture, in page order.</param>
/// <param name="TraitShifts">Personality shifts (−5 to +5), each with its reason and proof.</param>
/// <param name="InitialTraits">Scores for traits that have none yet, inferred from the page.</param>
public sealed record CharacterUpdate(
    string Name,
    string? Evolution,
    IReadOnlyList<string>? NewFacts,
    IReadOnlyList<string>? NewAliases,
    IReadOnlyList<AppearanceGesture>? Gestures,
    IReadOnlyList<TraitShift>? TraitShifts,
    IReadOnlyList<TraitScore>? InitialTraits);

/// <summary>A character the page introduces.</summary>
/// <param name="Name">Their name, or a descriptor (« l'Homme aux bandages »).</param>
/// <param name="Role">Their narrative function.</param>
/// <param name="Summary">One sentence.</param>
/// <param name="Proof">The passage of the page where they appear, quoted exactly.</param>
/// <param name="Gestures">What the page shows of what they wear.</param>
/// <param name="InitialTraits">Personality scores inferred from the page.</param>
public sealed record Newcomer(
    string Name,
    string? Role,
    string? Summary,
    string? Proof,
    IReadOnlyList<AppearanceGesture>? Gestures,
    IReadOnlyList<TraitScore>? InitialTraits);

/// <summary>
/// A gesture or an observation about what a character wears (seen live on 29/11/2026: asked for
/// the state of a whole field at the end of a page, the analyst mixed up what she wore, what she
/// held and what she had just taken off; a gesture like « Ilse retire ses gants » it reads well).
/// The code keeps the inventory: it applies the gestures in page order.
/// </summary>
/// <param name="Field">The appearance field (gloves, glasses, a bag go to « accessoires »).</param>
/// <param name="Item">The item, short: « gants de laine ».</param>
/// <param name="Action">« met » (worn, put on, seen worn), « retire » (taken off, put down, lost) or « change » (a single value replaced: hair, make-up, style).</param>
/// <param name="Proof">The passage of the page that shows it and names the item.</param>
public sealed record AppearanceGesture(string Field, string Item, string Action, string? Proof);

/// <summary>A personality shift, with its reason and the passage that shows it.</summary>
public sealed record TraitShift(string Trait, int Delta, string? Reason, string? Proof);

/// <summary>A starting personality score.</summary>
public sealed record TraitScore(string Trait, int Score);
