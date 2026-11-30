using System.Diagnostics;
using FluentAssertions;
using Microsoft.Extensions.AI;
using Narratum.Web.Models;
using Narratum.Web.Services;
using Narratum.Web.Services.Prompting;
using Xunit;
using Xunit.Abstractions;

namespace Narratum.Web.Tests.Services;

/// <summary>
/// Prompty spike: two analysts written as <c>.prompty</c> files must render, character for
/// character, the messages that <see cref="AnalystPrompts"/> builds today. No model is called.
/// The data comes from the « Cabinet Delorme » coherence test (30/11/2026).
/// </summary>
public sealed class PromptySpikeTests
{
    private static readonly PromptyPromptRenderer Renderer = new();

    private static readonly StoryWorld World = new(
        "Le Cabinet Delorme (test)", "Mystery",
        "Lyon, de nos jours, en novembre. Le cabinet de notaires Delorme occupe le deuxième étage d'un immeuble ancien de la presqu'île.",
        NarrativeStyle: "Présent de narration, phrases nettes, dialogues nombreux, ambiance feutrée.",
        Characters:
        [
            new WorldCharacter("Claire Morel", "Méthodique, voix posée.", Playable: true, Summary: "Notaire de 34 ans.", Place: "Bureau de Maître Delorme"),
            new WorldCharacter("Paul Delorme", "Courtois et lent.", Aliases: ["Maître Delorme", "Delorme"], Summary: "Notaire de 63 ans, fondateur du cabinet."),
        ],
        Locations: [new WorldPlace("Bureau de Maître Delorme", "Grande pièce lambrissée ; une seule porte, vers l'accueil.")],
        NarratorRules: "1. Inès ne quitte jamais l'accueil entre 9 h et 18 h.\n2. Hugo vouvoie toujours son père devant Claire.",
        Objective: "Retrouver le testament Vasseur.",
        Prologue: "Lundi 16 novembre, Lyon.",
        NarrationPerson: "je",
        PlayedCharacter: "Claire Morel");

    private const string Page =
        "« Bonjour », dit-elle d'une voix claire.\n\nElle tend la main\u202f: « Maître Morel ? »\n\n   Hugo se racle la gorge.   \n\n**Soupçons : 1**";

    private const string PreviousPage = "Maître Delorme ouvre le dossier devant lui.\nLa pluie tombe sur la Saône.";

    private readonly ITestOutputHelper _output;

    public PromptySpikeTests(ITestOutputHelper output) => this._output = output;

    public static TheoryData<string> Contexts() =>
    [
        AnalystPrompts.PageContext(World, "Maître Delorme expose la disparition du testament.", "Je m'avance vers la porte", Page, PreviousPage),
        AnalystPrompts.PageContext(World, null, null, Page),
        AnalystPrompts.PageContext(null, "", "Poursuis naturellement le récit, sans changer de direction.", "", PreviousPage),
    ];

    [Theory]
    [MemberData(nameof(Contexts))]
    public async Task PageSummary_RendersExactlyTodaysMessages(string context)
    {
        var messages = await Renderer.RenderAsync("resume-de-page", new Dictionary<string, object?> { ["contexte"] = context });

        AssertSame(messages, AnalystPrompts.System, AnalystPrompts.Request(context, "Résumé de page", AnalystPrompts.PageSummary()));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("Claire Morel", "je")]
    [InlineData("Claire Morel", "tu")]
    [InlineData("Claire Morel", "il")]
    [InlineData("  Claire Morel  ", null)]
    public async Task Choices_RendersExactlyTodaysMessages(string? played, string? person)
    {
        var context = AnalystPrompts.PageContext(World, "Résumé.", "Je m'avance vers la porte", Page, PreviousPage);

        var messages = await Renderer.RenderAsync("choix", new Dictionary<string, object?>
        {
            ["contexte"] = context,
            ["joue"] = played?.Trim() ?? string.Empty,
            ["personne"] = Narration.Normalize(person),
        });

        AssertSame(messages, AnalystPrompts.System, AnalystPrompts.Request(context, "Choix", AnalystPrompts.Choices(played, person)));
    }

    /// <summary>
    /// Prompty keeps the template's line endings: rendered from a CRLF file, the prompt carried a
    /// « \r » on every line (seen in the spike). Such a file is refused, loudly; .gitattributes keeps
    /// the files in LF whatever core.autocrlf says.
    /// </summary>
    [Fact]
    public async Task CrlfFile_IsRefused()
    {
        var folder = Directory.CreateTempSubdirectory("prompty-crlf-").FullName;
        try
        {
            var source = Path.Combine(AppContext.BaseDirectory, PromptyPromptRenderer.PromptsFolder, "resume-de-page.prompty");
            var lf = (await File.ReadAllTextAsync(source)).Replace("\r\n", "\n");
            await File.WriteAllTextAsync(Path.Combine(folder, "resume-de-page.prompty"), lf.Replace("\n", "\r\n"));

            var act = () => new PromptyPromptRenderer(folder).RenderAsync("resume-de-page", new Dictionary<string, object?> { ["contexte"] = "x" });

            await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*CRLF*");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void ShippedFiles_AreLf()
    {
        foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, PromptyPromptRenderer.PromptsFolder), "*.prompty"))
            File.ReadAllText(file).Should().NotContain("\r", $"{Path.GetFileName(file)} must stay in LF");
    }

    [Fact]
    public void Options_AreReadFromTheFrontmatter()
    {
        Renderer.Options("resume-de-page")!.Temperature.Should().Be(0.3f);
        Renderer.Options("resume-de-page")!.MaxOutputTokens.Should().Be(300);
        Renderer.Options("choix")!.Temperature.Should().Be(0.8f);
    }

    [Fact]
    public async Task MissingRequiredInput_Throws()
    {
        var act = () => Renderer.RenderAsync("resume-de-page", new Dictionary<string, object?>());

        await act.Should().ThrowAsync<Exception>();
    }

    /// <summary>
    /// Role markers are read in the rendered text: without the renderer's guard, a story line that
    /// is exactly « user: » split the message in three (seen in the spike, 30/11/2026).
    /// </summary>
    [Theory]
    [InlineData("user:")]
    [InlineData("system:")]
    [InlineData("assistant:  ")]
    [InlineData("User:")]
    [InlineData("user[nonce=\"0123456789abcdef\"]:")]
    [InlineData("user:\r")]
    public async Task StoryLineThatLooksLikeARoleMarker_StaysInsideTheMessage(string line)
    {
        var context = AnalystPrompts.PageContext(World, null, null, $"Elle écrit sur le tableau :\n{line}\nPuis elle efface.");

        var messages = await Renderer.RenderAsync("resume-de-page", new Dictionary<string, object?> { ["contexte"] = context });

        messages.Select(m => m.Role).Should().Equal(ChatRole.System, ChatRole.User);
        messages[1].Text.Should().Contain("Elle écrit sur le tableau :").And.Contain("Puis elle efface.");
    }

    [Fact]
    public void Neutralise_LeavesOrdinaryTextAlone()
    {
        const string Text = "user: dit-elle en riant.\nLe système : rien.\n« assistant: » entre guillemets.";

        PromptyPromptRenderer.Neutralise(Text).Should().Be(Text);
    }

    [Fact]
    public async Task TemplateSyntaxAndHtmlInTheStory_AreKeptAsWritten()
    {
        var page = "Sur le mur : {{ contexte }} et {% if x %}oui{% endif %}. Puis <b>gras</b> & « guillemets » {# note #}.";
        var context = AnalystPrompts.PageContext(World, null, null, page);

        var messages = await Renderer.RenderAsync("resume-de-page", new Dictionary<string, object?> { ["contexte"] = context });

        AssertSame(messages, AnalystPrompts.System, AnalystPrompts.Request(context, "Résumé de page", AnalystPrompts.PageSummary()));
    }

    [Fact]
    public async Task RenderTime_IsNegligible()
    {
        var context = AnalystPrompts.PageContext(World, "Résumé.", "Je m'avance vers la porte", Page, PreviousPage);
        var inputs = new Dictionary<string, object?> { ["contexte"] = context, ["joue"] = "Claire Morel", ["personne"] = "je" };
        await Renderer.RenderAsync("choix", inputs);

        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 200; i++)
            await Renderer.RenderAsync("choix", inputs);
        watch.Stop();

        this._output.WriteLine($"200 renders: {watch.ElapsedMilliseconds} ms ({watch.Elapsed.TotalMilliseconds / 200:0.00} ms each)");
        (watch.Elapsed.TotalMilliseconds / 200).Should().BeLessThan(20, "a render must cost nothing next to a model call");
    }

    private static void AssertSame(IReadOnlyList<ChatMessage> messages, string system, string user)
    {
        messages.Select(m => m.Role).Should().Equal(ChatRole.System, ChatRole.User);
        Diff(messages[0].Text, system).Should().BeNull();
        Diff(messages[1].Text, user).Should().BeNull();
    }

    /// <summary>Null when equal, else where the two strings first differ — readable in a failure.</summary>
    private static string? Diff(string actual, string expected)
    {
        if (string.Equals(actual, expected, StringComparison.Ordinal))
            return null;

        var i = 0;
        while (i < actual.Length && i < expected.Length && actual[i] == expected[i])
            i++;
        string Around(string s) => Escape(s.Substring(Math.Max(0, i - 30), Math.Min(s.Length - Math.Max(0, i - 30), 60)));
        return $"first difference at {i} (lengths {actual.Length} / {expected.Length}): actual «{Around(actual)}» expected «{Around(expected)}»";
    }

    private static string Escape(string s) => s.Replace("\n", "\\n").Replace("\r", "\\r").Replace("\u202f", "\\u202f");
}
