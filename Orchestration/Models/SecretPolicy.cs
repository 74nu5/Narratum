using System.Text.Json.Serialization;

namespace Narratum.Orchestration.Models;

/// <summary>
/// How far the narrator may go with a character's secret (P3 of the prompt audit, point C10). Seen in
/// the test of 30/11/2026: given only « en secret, à ne pas révéler » or nothing, the narrator had the
/// mother reveal who the father was on her first page, unasked, and Delorme confess his own.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SecretPolicy
{
    /// <summary>Felt through clues (a silence, a gesture, a detail), never confessed, never named.</summary>
    ParIndices,

    /// <summary>Not given to the narrator at all: nothing of it can leak.</summary>
    Verrouille,

    /// <summary>Revealed only on a page whose author's directive asks for it, as far as it says.</summary>
    SurConsigne,

    /// <summary>Already known to the reader: a fact the narrator keeps consistent.</summary>
    Revele,
}
