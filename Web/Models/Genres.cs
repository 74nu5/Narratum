namespace Narratum.Web.Models;

/// <summary>
/// A universe's genres: the key stored with it, and how a French reader (and the narrator) reads it.
/// Seen in the prompt audit of 30/11/2026 (C4): the genre reached the prompt as « Mystery », the only
/// English word of a French prompt, while the header said « Genre : Fantasy » for every universe.
/// </summary>
public static class Genres
{
    /// <summary>The genres offered when a universe is created or edited: key, then its French label.</summary>
    public static readonly IReadOnlyList<KeyValuePair<string, string>> Options =
    [
        new("Fantasy", "Fantasy"),
        new("SciFi", "Science-Fiction"),
        new("Mystery", "Mystère"),
        new("Horror", "Horreur"),
        new("Historical", "Historique"),
    ];

    /// <summary>The French label of a genre key; a genre typed by hand stays as written.</summary>
    public static string Label(string? genre)
        => string.IsNullOrWhiteSpace(genre)
            ? string.Empty
            : Options.FirstOrDefault(o => string.Equals(o.Key, genre.Trim(), StringComparison.OrdinalIgnoreCase)).Value ?? genre.Trim();
}
