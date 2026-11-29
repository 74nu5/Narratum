namespace Narratum.Web.Models;

/// <summary>
/// The sheets agent's answer: for each character, a value for every appearance field and every
/// personality trait the sheet lacks (the author's rule of 29/11/2026: every register is full
/// before the player's first choice). Only empty values are filled; the code checks the rest.
/// </summary>
/// <param name="Characters">One completion per character asked about.</param>
public sealed record SheetCompletion(IReadOnlyList<CharacterCompletion>? Characters);

/// <summary>The missing values of one character.</summary>
/// <param name="Name">The sheet's name.</param>
/// <param name="Appearance">A value for each missing appearance field.</param>
/// <param name="Personality">A score for each missing trait.</param>
public sealed record CharacterCompletion(string Name, IReadOnlyList<FieldValue>? Appearance, IReadOnlyList<TraitScore>? Personality);

/// <summary>An appearance field and its value.</summary>
public sealed record FieldValue(string Field, string Value);
