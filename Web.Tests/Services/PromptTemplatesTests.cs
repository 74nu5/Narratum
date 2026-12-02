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
/// The prompt templates (Prompts/**.prompty, étape 1 of « conception-prompts »). What they render is
/// checked byte for byte by the bench (Bench/Delorme); these tests guard the files and the renderer.
/// </summary>
public sealed class PromptTemplatesTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, PromptyPromptRenderer.PromptsFolder);
    private readonly ITestOutputHelper _output;

    public PromptTemplatesTests(ITestOutputHelper output) => this._output = output;

    public static TheoryData<string> Templates()
    {
        var data = new TheoryData<string>();
        foreach (var file in Directory.GetFiles(Folder, "*.prompty", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            data.Add(Path.GetRelativePath(Folder, file).Replace('\\', '/')[..^".prompty".Length]);
        return data;
    }

    [Theory]
    [MemberData(nameof(Templates))]
    public void EveryTemplate_LoadsAndIsLf(string name)
    {
        File.ReadAllText(Path.Combine(Folder, name + ".prompty")).Should().NotContain("\r", "a CRLF template would send a carriage return on every line");

        var agent = new PromptyPromptRenderer().Load(name);

        agent.Name.Should().NotBeNullOrWhiteSpace();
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
            var lf = (await File.ReadAllTextAsync(Path.Combine(Folder, "commun", "francais.prompty"))).Replace("\r\n", "\n");
            await File.WriteAllTextAsync(Path.Combine(folder, "francais.prompty"), lf.Replace("\n", "\r\n"));

            var act = () => new PromptyPromptRenderer(folder).Load("francais");

            act.Should().Throw<InvalidOperationException>().WithMessage("*CRLF*");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void MissingRequiredInput_Throws()
    {
        var act = () => PromptTemplates.Text("analyste/requete");

        act.Should().Throw<Exception>();
    }

    [Fact]
    public void TemplateSyntaxAndHtmlInTheStory_AreKeptAsWritten()
    {
        const string Page = "Sur le mur : {{ contexte }} et {% if x %}oui{% endif %}. Puis <b>gras</b> & « guillemets » {# note #}.";

        AnalystPrompts.PageContext(null, null, null, Page).Should().EndWith("DERNIÈRE PAGE :\n" + Page);
    }

    /// <summary>
    /// Role markers are read in a whole prompt's rendered text: without the renderer's guard, a story
    /// line that is exactly « user: » split the message in three (seen in the spike, 30/11/2026).
    /// </summary>
    [Theory]
    [InlineData("user:")]
    [InlineData("system:")]
    [InlineData("assistant:  ")]
    [InlineData("User:")]
    [InlineData("user[nonce=\"0123456789abcdef\"]:")]
    [InlineData("user:\r")]
    public void StoryLineThatLooksLikeARoleMarker_StaysInsideTheMessage(string line)
    {
        var messages = PromptTemplates.Messages("narrateur/page", NarratorInputs($"Elle écrit sur le tableau :\n{line}\nPuis elle efface."));

        messages.Select(m => m.Role).Should().Equal(ChatRole.System, ChatRole.User);
        messages[1].Text.Should().Contain("Elle écrit sur le tableau :").And.Contain("Puis elle efface.");
    }

    [Fact]
    public void Neutralise_LeavesOrdinaryTextAlone()
    {
        const string Text = "user: dit-elle en riant.\nLe système : rien.\n« assistant: » entre guillemets.";

        PromptyPromptRenderer.Neutralise(Text).Should().Be(Text);
    }

    [Theory]
    [InlineData("analyste/personnages", 0.3, 3000)]
    [InlineData("analyste/scene", 0.2, 400)]
    [InlineData("analyste/resume-de-page", 0.3, 400)]
    [InlineData("analyste/coherence", 0.1, 1000)]
    [InlineData("analyste/choix", 0.8, 600)]
    public void EachAnalyst_DeclaresItsOwnTemperatureAndCap(string template, double temperature, int cap)
        => PromptTemplates.Settings(template).Should().Be(new AnalystSettings(temperature, cap));

    [Fact]
    public void AFragment_DeclaresNoSettings()
        => PromptTemplates.Settings("commun/francais").Should().Be(new AnalystSettings(null, null));

    [Fact]
    public void AWholePrompt_AlwaysRenders_DespitePromptysNonceMisreading()
    {
        // Prompty.Core 2.1.0 reads a role line's random nonce back as a number when it looks like one
        // (« 4512e98765432101 »): one render in about 700 failed « nonce mismatch for 'system:' ».
        var inputs = NarratorInputs("Une action.");

        var act = () =>
        {
            for (var i = 0; i < 5000; i++)
                PromptTemplates.Messages("narrateur/page", inputs);
        };

        act.Should().NotThrow();
    }

    [Fact]
    public void RenderTime_IsNegligible()
    {
        var inputs = NarratorInputs("Une action.");
        PromptTemplates.Messages("narrateur/page", inputs);

        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 200; i++)
            PromptTemplates.Messages("narrateur/page", inputs);
        watch.Stop();

        this._output.WriteLine($"200 narrator renders: {watch.ElapsedMilliseconds} ms ({watch.Elapsed.TotalMilliseconds / 200:0.00} ms each)");
        (watch.Elapsed.TotalMilliseconds / 200).Should().BeLessThan(20, "a render must cost nothing next to a model call");
    }

    private static Dictionary<string, object?> NarratorInputs(string action) => new()
    {
        ["monde"] = "Le Cabinet Delorme",
        ["bible"] = new StoryWorld("Le Cabinet Delorme", "Mystery", "Lyon.").ToPromptSection(),
        ["memoire"] = "PAGES RÉCENTES : …",
        ["action"] = action,
        ["consigneNotes"] = NarratorNotes.Instruction,
        ["rappelNotes"] = NarratorNotes.Reminder,
        ["francais"] = AnalystPrompts.FrenchOnly,
    };
}
