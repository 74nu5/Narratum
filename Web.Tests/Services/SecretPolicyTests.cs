using FluentAssertions;
using Narratum.Orchestration.Models;
using Narratum.Web.Models;
using Narratum.Web.Services;
using Xunit;

namespace Narratum.Web.Tests.Services;

/// <summary>
/// How far the narrator may go with a secret (P3 of the prompt audit, C10). Seen on the live bench of
/// 30/11/2026: told « en secret, à ne pas révéler », the mother said who the father was on her first page.
/// </summary>
public sealed class SecretPolicyTests
{
    private const string Secret = "Le père de Claire est Antoine Vasseur.";

    private static string? Narrator(SecretPolicy policy)
        => CharacterRegister.DescribeForNarrator([new CharacterProfile("Hélène Morel", "", "", "", [], Secret: Secret, SecretPolicy: policy)]);

    [Fact]
    public void ALockedSecret_IsNeverSent()
        => Narrator(SecretPolicy.Verrouille).Should().NotContain("Vasseur").And.NotContain("secret");

    [Theory]
    [InlineData(SecretPolicy.ParIndices, "à faire sentir par des indices seulement")]
    [InlineData(SecretPolicy.SurConsigne, "à révéler seulement si la consigne de l'auteur pour cette page le demande")]
    [InlineData(SecretPolicy.Revele, "déjà su du lecteur")]
    public void EachPolicy_HasItsWording(SecretPolicy policy, string wording)
        => Narrator(policy).Should().Contain(wording).And.Contain(Secret).And.NotContain("à ne pas révéler");

    [Fact]
    public void ASecretOnDirective_IsNotSent_OnAPageWithoutADirective()
    {
        // The live bench of 01/12/2026: the mother named the father on page 5, whose directive only had
        // her come by; the directive that asked for it (« sans dire son nom ») was page 6's.
        CharacterRegister.DescribeForNarrator([new CharacterProfile("Hélène Morel", "", "", "", [], Secret: Secret, SecretPolicy: SecretPolicy.SurConsigne)], directiveGiven: false)
            .Should().NotContain("Vasseur").And.NotContain("secret");
        CharacterRegister.DescribeForNarrator([new CharacterProfile("Hélène Morel", "", "", "", [], Secret: Secret, SecretPolicy: SecretPolicy.ParIndices)], directiveGiven: false)
            .Should().Contain(Secret, "a secret given by clues is sent on every page");
    }

    [Fact]
    public void ThePolicy_TravelsFromTheUniverseSheet_ToTheRunsRegister_AndBack()
    {
        var sheet = new WorldCharacter("Hélène Morel", Secret: Secret, SecretPolicy: SecretPolicy.SurConsigne);

        var entry = CharacterRegister.Seed([sheet]).Single();

        entry.SecretPolicy.Should().Be(SecretPolicy.SurConsigne);
        CharacterRegister.ToSheet(entry).SecretPolicy.Should().Be(SecretPolicy.SurConsigne);
        CharacterDraft.From(sheet).ToCharacter([], []).SecretPolicy.Should().Be(SecretPolicy.SurConsigne);
    }

    [Fact]
    public void AnOlderSheet_WithoutAPolicy_IsReadAsCluesOnly()
        => System.Text.Json.JsonSerializer.Deserialize<WorldCharacter>("""{"Name":"Hélène","Secret":"x"}""")!
            .SecretPolicy.Should().Be(SecretPolicy.ParIndices);
}
