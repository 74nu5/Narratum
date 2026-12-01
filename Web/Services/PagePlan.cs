using System.Text.RegularExpressions;
using Narratum.Orchestration.Models;
using Narratum.Web.Models;

namespace Narratum.Web.Services;

/// <summary>
/// What this page must be, decided before a word is written (étape 2 of « conception-prompts »):
/// the player's move, the author's directive and its kind, the scene the page starts in, and what
/// the author should know. The narrator's template is chosen from it, so two orders that contradict
/// each other are never sent together (audit points C1, C2, C3, C13, C21).
/// </summary>
/// <param name="Continues">« Continuer seul »: no choice from the player, the page goes on from the previous one.</param>
/// <param name="Directive">The author's directive, or null.</param>
/// <param name="Scene">The scene the page starts in: the previous page's, or where a jump lands.</param>
/// <param name="Jumped">A jump moved the clock, the place or who is present before the page.</param>
/// <param name="Warnings">What the author should know about this page (shown in the backstage).</param>
/// <param name="ArrivingAtStart">For a page-long scene, those it names who are not there yet: they arrive first thing.</param>
public sealed record PagePlan(
    bool Continues,
    AuthorDirective? Directive,
    SceneState Scene,
    bool Jumped,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> ArrivingAtStart)
{
    /// <summary>The directive's kind, or null without a directive.</summary>
    public DirectiveKind? Kind => this.Directive?.Kind;

    /// <summary>For the backstage: what the plan decided.</summary>
    public string Describe(SceneSettings settings)
    {
        var lines = new List<string>
        {
            this.Continues ? "Mode : le récit continue seul" : "Mode : choix du joueur",
            this.Directive is { } d ? $"Consigne : {AuthorDirective.Label(d.Kind)}" : "Consigne : aucune",
        };
        if (this.Jumped)
            lines.Add("Saut appliqué par le code avant la page : " + (CharacterRegister.DescribeScene(settings, this.Scene) ?? "?"));
        lines.AddRange(this.Warnings.Select(w => "⚠ " + w));
        return string.Join("\n", lines);
    }
}

/// <summary>Builds the plan of a page from the request and the scene the previous page left.</summary>
public static partial class PagePlanner
{
    /// <summary>The plan of the next page.</summary>
    /// <param name="intentDescription">The player's action, or <see cref="GenerationService.AutoContinueIntent"/>.</param>
    /// <param name="previousPageText">The previous page (« Continuer seul » needs one to go on from).</param>
    /// <param name="directive">The author's directive, or null.</param>
    /// <param name="sceneBefore">The scene at the end of the previous page.</param>
    /// <param name="register">The run's characters.</param>
    /// <param name="played">The character the player plays, or null.</param>
    public static PagePlan Build(
        string intentDescription,
        string? previousPageText,
        AuthorDirective? directive,
        SceneState sceneBefore,
        IReadOnlyList<CharacterProfile> register,
        string? played)
    {
        var continues = intentDescription.Trim() == GenerationService.AutoContinueIntent && !string.IsNullOrWhiteSpace(previousPageText);
        var warnings = new List<string>();
        var scene = sceneBefore;
        var jumped = false;
        IReadOnlyList<string> arriving = [];

        if (directive is { Kind: DirectiveKind.Saut } jump)
        {
            // The code moves the scene before the page (« le code porte l'état »): the narrator then
            // reads where and when the page starts, and the agents measure from there. Only the played
            // character and those the directive names are still there.
            var named = NamedIn(register, jump.Text).Select(c => c.Name);
            var present = register.Where(c => CharacterRegister.IsPlayed(c, played)).Select(c => c.Name)
                .Concat(named).Distinct(StringComparer.Ordinal).ToList();
            scene = sceneBefore with
            {
                ElapsedMinutes = Math.Max(jump.Jump?.ElapsedMinutes ?? sceneBefore.ElapsedMinutes ?? 0, sceneBefore.ElapsedMinutes ?? 0),
                Place = string.IsNullOrWhiteSpace(jump.Jump?.Place) ? sceneBefore.Place : jump.Jump!.Place!.Trim(),
                Present = present,
            };
            jumped = true;
            if (jump.Jump is null)
                warnings.Add("Saut sans moment ni lieu : seule la consigne dit où et quand la page commence.");
            else if (jump.Jump.ElapsedMinutes < sceneBefore.ElapsedMinutes)
                warnings.Add("Le moment demandé est avant la fin de la page précédente : l'horloge ne recule pas.");
        }
        else if (directive is { Kind: DirectiveKind.Sujet } subject)
        {
            var absent = NamedIn(register, subject.Text)
                .Where(c => !CharacterRegister.IsPlayed(c, played) && sceneBefore.Present?.Contains(c.Name) != true)
                .Select(c => c.Name)
                .ToList();
            if (absent.Count > 0)
            {
                // Rather than leave the narrator to invent a visit mid-page (seen on 30/11/2026), the
                // plan says it: they arrive first thing, then the scene runs to the end.
                arriving = absent;
                warnings.Add(absent.Count > 1
                    ? $"{string.Join(" et ", absent)} ne sont pas dans la scène : leur arrivée ouvrira la page. Pour un autre lieu ou un autre moment, choisir « Saut »."
                    : $"{absent[0]} n'est pas dans la scène : son arrivée ouvrira la page. Pour un autre lieu ou un autre moment, choisir « Saut ».");
            }
        }

        // P6 (audit): a directive that names another moment or place, given as anything but a jump,
        // leaves the page where the previous one ended (seen in the test of 30/11/2026: « Le soir
        // même, à 20 h, Claire est rentrée chez elle » given as an event, ignored twice).
        if (directive is { Kind: not DirectiveKind.Saut } other && ElsewhereOrLater().Match(other.Text) is { Success: true } cue)
            warnings.Add($"Cette consigne parle d'un autre moment ou d'un autre lieu (« {cue.Value.Trim()} ») : la page reprendra là où la précédente s'arrête. Pour qu'elle commence ailleurs ou plus tard, choisir « Saut ».");

        return new PagePlan(continues, directive, scene, jumped, warnings, arriving);
    }

    /// <summary>
    /// The characters a directive brings into the scene: those it names, except where the name only
    /// qualifies a place or a matter (« le cabinet Delorme », « la succession Vasseur ») or where the
    /// clause says they are not there (« Maître Delorme n'est pas encore arrivé »). Seen on the live
    /// bench of 30/11/2026: the first made Delorme ring at Claire's door in the middle of a page-long
    /// conversation, the second put him in the office the directive said he had not reached yet.
    /// </summary>
    public static IReadOnlyList<CharacterProfile> NamedIn(IReadOnlyList<CharacterProfile> register, string directiveText)
    {
        var clauses = ClauseBreak().Split(directiveText)
            .Where(c => !Absence().IsMatch(c))
            .Select(c => Qualifier().Replace(c, " "));
        return CharacterRegister.InScene(register, string.Join(" . ", clauses));
    }

    [GeneratedRegex(@"[.;:!?,]")]
    private static partial Regex ClauseBreak();

    // Another moment (« le soir même », « le lendemain », « à 20 h », « trois jours plus tard ») or
    // another place (« rentrée chez elle », « de retour au cabinet »).
    [GeneratedRegex(@"\b(?:le soir même|ce soir-là|le lendemain(?: matin| soir)?|la veille|le jour suivant|la nuit suivante|le matin suivant|(?:\w+ )?(?:minutes?|heures?|jours?|semaines?|mois|ans?) plus tard|plus tard dans la (?:journée|soirée|nuit)|à \d{1,2} ?h(?: ?\d{2})?|(?:rentrée?s?|retournée?s?|de retour) (?:chez|à|au|dans)(?: \p{L}+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex ElsewhereOrLater();

    // A clause that says someone is not there: its names bring nobody.
    [GeneratedRegex(@"\b(?:n'est pas|n'est plus|ne sont pas|ne sont plus|n'y est pas|pas encore arrivée?s?|absente?s?|partis?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Absence();

    // A noun of place or matter followed by a name (the name qualifies it), or « sans » and a name:
    // nobody comes.
    [GeneratedRegex(@"(?i:\b(?:cabinet|étude|famille|maison|société|affaire|dossier|succession|testament|héritage|entreprise|rue|villa|domaine|clan|groupe|agence|banque|fondation|bureau|appartement|chambre|salon|sans)\b)(?:\s+(?:de|du|des|d')\s*)?(?:\s*\p{Lu}[\p{L}'-]*)+")]
    private static partial Regex Qualifier();
}
