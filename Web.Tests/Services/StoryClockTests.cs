using FluentAssertions;
using Narratum.Web.Models;
using Xunit;

namespace Narratum.Web.Tests.Services;

/// <summary>The story's clock (lot 7): the model says how long, the code counts.</summary>
public sealed class StoryClockTests
{
    private static readonly SceneSettings Calendar = new(SceneSettings.CalendarMode, StartDateTime: new DateTime(1888, 3, 12, 8, 0, 0), Era: "de l'ère des Verriers");

    [Theory]
    [InlineData("matin", 0, "Jour 1, matin")]
    [InlineData("matin", 12 * 60, "Jour 1, soir")]
    [InlineData("matin", 16 * 60, "Jour 2, nuit")]
    [InlineData("soir", 0, "Jour 1, soir")]
    [InlineData("nuit", 9 * 60, "Jour 2, matin")]
    public void DayMode_CountsDaysAndMoments(string startMoment, long elapsed, string expected)
        => StoryClock.Describe(new SceneSettings(StartMoment: startMoment), elapsed).Should().Be(expected);

    [Fact]
    public void CalendarMode_GivesTheDateTheHourAndTheEra()
        => StoryClock.Describe(Calendar, 12 * 60 + 15).Should().Be("lundi 12 mars 1888, 20 h 15 de l'ère des Verriers");

    [Fact]
    public void AnUnknownTime_SaysNothing()
        => StoryClock.Describe(SceneSettings.Default, null).Should().BeNull();

    [Fact]
    public void Advance_ThreeWeeks_IsAJumpOf21Days()
        => StoryClock.Describe(SceneSettings.Default, StoryClock.Advance(SceneSettings.Default, 0, 3, "semaine")).Should().Be("Jour 22, matin");

    [Fact]
    public void Advance_FollowsTheCalendar_ForMonthsAndYears()
    {
        var oneMonth = StoryClock.Advance(Calendar, 0, 1, "mois");

        StoryClock.Describe(Calendar, oneMonth).Should().StartWith("jeudi 12 avril 1888");
        StoryClock.Describe(Calendar, StoryClock.Advance(Calendar, 0, 2, "année")).Should().StartWith("mercredi 12 mars 1890");
    }

    [Theory]
    [InlineData(-5, "jour")]
    [InlineData(2, "siècle")]
    [InlineData(0, "heure")]
    public void Advance_IgnoresWhatItCannotCount(long amount, string unit)
        => StoryClock.Advance(SceneSettings.Default, 600, amount, unit).Should().Be(600);

    [Fact]
    public void Advance_CapsAWildJump_AndKeepsAnUnknownTimeUnknown()
    {
        StoryClock.Advance(SceneSettings.Default, 0, 5000, "année").Should().Be(StoryClock.MaxJumpMinutes);
        StoryClock.Advance(SceneSettings.Default, null, 3, "jour").Should().BeNull();
    }

    [Fact]
    public void TheDraft_RoundTripsTheSettings_AndACalendarWithoutDateCountsDays()
    {
        SceneSettingsDraft.From(Calendar with { StartPlace = "La Tour" }).ToSettings()
            .Should().Be(Calendar with { StartPlace = "La Tour" });

        var noDate = new SceneSettingsDraft { Mode = SceneSettings.CalendarMode };
        noDate.CalendarWithoutDate.Should().BeTrue();
        noDate.ToSettings().IsCalendar.Should().BeFalse();
    }

    [Theory]
    [InlineData(0, "nuit", "Jour 1, nuit")]
    [InlineData(0, "matin", "Jour 1, matin")]
    [InlineData(12 * 60, "matin", "Jour 2, matin")]
    [InlineData(60, "soir", "Jour 1, soir")]
    [InlineData(0, "crépuscule", "Jour 1, matin")]
    [InlineData(0, null, "Jour 1, matin")]
    public void SnapToMoment_MovesOnToTheMomentThePageEndsAt_NeverBack(long elapsed, string? moment, string expected)
        => StoryClock.Describe(SceneSettings.Default, StoryClock.SnapToMoment(SceneSettings.Default, elapsed, moment)).Should().Be(expected);

    [Fact]
    public void SnapToMoment_WorksOnTheCalendarToo()
        => StoryClock.Describe(Calendar, StoryClock.SnapToMoment(Calendar, 0, "soir")).Should().StartWith("lundi 12 mars 1888, 18 h 00");
}
