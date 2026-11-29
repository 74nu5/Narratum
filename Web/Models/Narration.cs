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

        var name = playedCharacter.Trim();
        var how = Normalize(person) switch
        {
            FirstPerson => $"raconte à la première personne : « je » est {name}",
            SecondPerson => $"raconte à la deuxième personne : « tu » est {name}, et c'est au joueur que tu t'adresses",
            _ => $"raconte à la troisième personne, au plus près de {name}",
        };
        return $"Point de vue : le joueur incarne {name} ; {how}. On ne sait que ce que {name} perçoit, pense et sait : "
            + "rien de ce qui se passe hors de sa présence. Ne décide jamais à sa place de ce que le joueur n'a pas choisi.";
    }
}
