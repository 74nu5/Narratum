namespace Narratum.Web.Models;

/// <summary>
/// Who tells the story (lot 4): the person the narrator writes in when the player plays a
/// character (decision Q1: a setting per universe), and the point of view that follows from it.
/// </summary>
public static class Narration
{
    /// <summary>« Je » : the played character tells the story.</summary>
    public const string FirstPerson = "je";

    /// <summary>« Tu » : the story speaks to the player, who is the character.</summary>
    public const string SecondPerson = "tu";

    /// <summary>« Il », « elle » : a third person, limited to what the played character perceives.</summary>
    public const string ThirdPerson = "il";

    /// <summary>The choices offered in the wizard and the universe editor.</summary>
    public static readonly IReadOnlyList<(string Value, string Label)> Persons =
    [
        (ThirdPerson, "« Il », « elle » — troisième personne, au plus près du personnage"),
        (FirstPerson, "« Je » — le personnage raconte"),
        (SecondPerson, "« Tu » — le récit s'adresse au joueur"),
    ];

    /// <summary>A known person, or the third person.</summary>
    public static string Normalize(string? person) => person is FirstPerson or SecondPerson ? person : ThirdPerson;

    /// <summary>
    /// The point of view for the bible, read by the narrator and every analyst (so « je » or « tu »
    /// is known to be that character); null when no character is played, the prompts then stay as
    /// they were.
    /// </summary>
    public static string? PointOfView(string? playedCharacter, string? person)
    {
        if (string.IsNullOrWhiteSpace(playedCharacter))
            return null;

        // The wording is in Prompts/commun/point-de-vue.prompty.
        return Narratum.Web.Services.Prompting.PromptTemplates.Text("commun/point-de-vue", new()
        {
            ["nom"] = playedCharacter.Trim(),
            ["personne"] = Normalize(person),
        });
    }
}
