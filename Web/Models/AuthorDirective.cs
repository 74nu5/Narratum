using System.Text.Json;
using System.Text.Json.Serialization;

namespace Narratum.Web.Models;

/// <summary>
/// What kind of directive the author gives (étape 2 of « conception-prompts », points C1 and C2 of
/// the prompt audit): each kind has its own wording, and none is sent with an order that contradicts
/// it. Seen in the test of 30/11/2026: given as « an event to weave in » next to « same place, same
/// instant », a jump to the evening and a page-long conversation were both ignored.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DirectiveKind
{
    /// <summary>Something happens during the scene, without changing its place or moment (the old behaviour).</summary>
    Evenement,

    /// <summary>The whole page is this scene: nobody arrives, nothing interrupts.</summary>
    Sujet,

    /// <summary>The page starts elsewhere or later: the code moves the clock and the place first.</summary>
    Saut,

    /// <summary>A state of the world that holds until further notice (the only kind « Garder » keeps).</summary>
    Contexte,
}

/// <summary>Where and when a jump lands; a null part stays as it was.</summary>
/// <param name="ElapsedMinutes">The story's clock at the start of the page, in minutes since the run began.</param>
/// <param name="Place">The place the page starts in.</param>
public sealed record SceneJump(long? ElapsedMinutes, string? Place)
{
    /// <summary>Nothing to apply.</summary>
    [JsonIgnore]
    public bool IsEmpty => this.ElapsedMinutes is null && string.IsNullOrWhiteSpace(this.Place);
}

/// <summary>Whether the page did what the directive asked, as the consistency agent read it.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DirectiveVerdict
{
    /// <summary>The page does what the directive asks.</summary>
    Suivie,

    /// <summary>Part of it.</summary>
    EnPartie,

    /// <summary>The page ignores or contradicts it.</summary>
    NonSuivie,
}

/// <summary>
/// The check of a page against its directive (audit C15): seen in the test of 30/11/2026, nobody
/// said that four directives out of four had been ignored.
/// </summary>
/// <param name="Verdict">Followed, partly, or not.</param>
/// <param name="Note">What the page misses, in one sentence.</param>
public sealed record DirectiveCheck(DirectiveVerdict Verdict, string? Note = null)
{
    /// <summary>The agent's « oui », « en partie » or « non », or null when it gave none it could read.</summary>
    public static DirectiveCheck? Read(string? followed, string? note)
    {
        var answer = followed?.Trim().TrimEnd('.').ToLowerInvariant();
        DirectiveVerdict? verdict = answer switch
        {
            "oui" or "yes" or "suivie" => DirectiveVerdict.Suivie,
            "en partie" or "partiellement" or "partie" => DirectiveVerdict.EnPartie,
            "non" or "no" or "pas suivie" => DirectiveVerdict.NonSuivie,
            _ => null,
        };
        return verdict is { } v
            ? new DirectiveCheck(v, v == DirectiveVerdict.Suivie || string.IsNullOrWhiteSpace(note) ? null : note.Trim())
            : null;
    }

    /// <summary>« suivie ✓ », « suivie en partie ≈ », « pas suivie ✗ », for the screen and the trace.</summary>
    [JsonIgnore]
    public string Label => this.Verdict switch
    {
        DirectiveVerdict.Suivie => "suivie ✓",
        DirectiveVerdict.EnPartie => "suivie en partie ≈",
        _ => "pas suivie ✗",
    };
}

/// <summary>The author's hidden directive for a page: its text, its kind and, for a jump, where it lands.</summary>
/// <param name="Check">Once the page is written, whether it did what the directive asked.</param>
/// <param name="AllowsReveal">
/// The author ticked « cette consigne autorise une révélation »: only then does the narrator get the
/// secrets told « on directive ». Seen on the live bench of 02/12/2026: given a directive that only had
/// the mother come by, the narrator had her name the father.
/// </param>
public sealed record AuthorDirective(string Text, DirectiveKind Kind = DirectiveKind.Evenement, SceneJump? Jump = null, DirectiveCheck? Check = null, bool AllowsReveal = false)
{
    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>A directive, or null when the text is blank.</summary>
    public static AuthorDirective? From(string? text, DirectiveKind kind = DirectiveKind.Evenement, SceneJump? jump = null, bool allowsReveal = false)
        => string.IsNullOrWhiteSpace(text)
            ? null
            : new AuthorDirective(text.Trim(), kind, kind == DirectiveKind.Saut && jump is { IsEmpty: false } ? jump : null, AllowsReveal: allowsReveal);

    /// <summary>
    /// The code's verdict on a jump the page did not take: the page ends where the story was before
    /// the jump, not where the jump took it. Seen on the live bench of 02/12/2026 (page 5): « le soir,
    /// chez Claire » written as the office scene going on, and the consistency agent said « suivie ».
    /// A page that starts where it was sent and then moves on is not caught.
    /// </summary>
    /// <param name="placeBefore">Where the previous page ended.</param>
    /// <param name="placeAfter">Where this page ends, as the scene was recorded.</param>
    public DirectiveCheck? JumpNotTaken(string? placeBefore, string? placeAfter)
    {
        var target = this.Jump?.Place?.Trim();
        return this.Kind == DirectiveKind.Saut
            && !string.IsNullOrEmpty(target)
            && !string.IsNullOrWhiteSpace(placeBefore)
            && !string.IsNullOrWhiteSpace(placeAfter)
            && string.Equals(placeAfter.Trim(), placeBefore.Trim(), StringComparison.OrdinalIgnoreCase)
            && !string.Equals(placeAfter.Trim(), target, StringComparison.OrdinalIgnoreCase)
            ? new DirectiveCheck(DirectiveVerdict.NonSuivie, $"la page finit à « {placeAfter.Trim()} », là où était l'histoire avant le saut, et non à « {target} » (relevé du code)")
            : null;
    }

    /// <summary>The kind and the jump, as the page stores them next to the text (the text has its own column).</summary>
    public string SerializePlan() => JsonSerializer.Serialize(new StoredPlan(this.Kind, this.Jump, this.Check, this.AllowsReveal), Json);

    /// <summary>A stored directive: the text of its page, and its kind and jump (an older page has none: an event).</summary>
    public static AuthorDirective? Load(string? text, string? serializedPlan)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        StoredPlan? plan = null;
        if (!string.IsNullOrWhiteSpace(serializedPlan))
        {
            try
            {
                plan = JsonSerializer.Deserialize<StoredPlan>(serializedPlan, Json);
            }
            catch (JsonException)
            {
                // An unreadable plan: the directive stays an event, as before the kinds existed.
            }
        }

        return From(text, plan?.Kind ?? DirectiveKind.Evenement, plan?.Jump, plan?.AllowsReveal ?? false) is { } directive
            ? directive with { Check = plan?.Check }
            : null;
    }

    /// <summary>« Événement », « Sujet de la page »… for the screen.</summary>
    public static string Label(DirectiveKind kind) => kind switch
    {
        DirectiveKind.Sujet => "Sujet de la page",
        DirectiveKind.Saut => "Saut de temps ou de lieu",
        DirectiveKind.Contexte => "Contexte permanent",
        _ => "Événement",
    };

    private sealed record StoredPlan(
        DirectiveKind Kind,
        SceneJump? Jump,
        DirectiveCheck? Check = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool AllowsReveal = false);
}
