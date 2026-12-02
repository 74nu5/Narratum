namespace Narratum.Web.Models;

using System.Globalization;

/// <summary>
/// How a universe tells time, and where its runs start (lot 7; decision Q12: the time format is
/// chosen per universe). Absent for universes made before lot 7: they count days and moments.
/// </summary>
/// <param name="Mode"><see cref="SceneSettings.DayMode"/> (« Jour 3, soir ») or <see cref="SceneSettings.CalendarMode"/> (a date and an hour).</param>
/// <param name="StartMoment">Day mode: the moment of the day a run starts at (« matin »).</param>
/// <param name="StartDateTime">Calendar mode: the date and hour a run starts at.</param>
/// <param name="Era">Calendar mode: what follows the year (« de l'ère des Verriers »).</param>
/// <param name="StartPlace">The place where a run starts, one of the universe's places or free text.</param>
public sealed record SceneSettings(
    string Mode = SceneSettings.DayMode,
    string? StartMoment = null,
    DateTime? StartDateTime = null,
    string? Era = null,
    string? StartPlace = null)
{
    /// <summary>« Jour 3, soir ».</summary>
    public const string DayMode = "jour";

    /// <summary>A date and an hour.</summary>
    public const string CalendarMode = "calendrier";

    /// <summary>The settings of a universe that has none: days and moments, starting in the morning.</summary>
    public static SceneSettings Default { get; } = new();

    /// <summary>Gets a value indicating whether this universe counts with a calendar.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsCalendar => this.Mode == CalendarMode && this.StartDateTime is not null;
}

/// <summary>
/// Where a run stands at the end of a page (lot 7): how much time has passed since the start, the
/// current place, and who is present. Kept with each page, like the character register; going
/// back to a page restores its scene.
/// </summary>
/// <param name="ElapsedMinutes">Minutes since the run started; null when unknown (a run started before lot 7).</param>
/// <param name="Place">The current place, null when unknown.</param>
/// <param name="Present">The characters present, by their register name.</param>
/// <param name="Counters">The universe's counters as the page leaves them (P3): name → value.</param>
public sealed record SceneState(
    long? ElapsedMinutes = null,
    string? Place = null,
    IReadOnlyList<string>? Present = null,
    IReadOnlyDictionary<string, int>? Counters = null)
{
    /// <summary>The scene of a run's page 0, its counters at their start.</summary>
    public static SceneState Start(SceneSettings settings, StoryDynamics? dynamics = null)
        => new(
            0,
            string.IsNullOrWhiteSpace(settings.StartPlace) ? null : settings.StartPlace.Trim(),
            [],
            dynamics?.NamedCounters is { Count: > 0 } counters ? counters.ToDictionary(c => c.Name, c => c.Start) : null);

    /// <summary>
    /// The value of each of the universe's counters, in their order: what the scene holds, else the
    /// counter's start (a run begun before the counter existed).
    /// </summary>
    public IReadOnlyList<(string Name, int Value)> CounterValues(StoryDynamics? dynamics)
        => [.. (dynamics?.NamedCounters ?? []).Select(c => (c.Name, this.Counters is { } values && values.TryGetValue(c.Name, out var v) ? v : c.Start))];
}

/// <summary>
/// The story's clock: turns minutes since the start into « Jour 3, soir » or a date, and moves
/// forward by a duration the analyst reports. The model only says how long; the code counts
/// (« le code porte l'état »).
/// </summary>
public static class StoryClock
{
    /// <summary>The moments of a day, in order, with the hour each one starts at.</summary>
    public static readonly IReadOnlyList<(string Name, int StartHour)> Moments =
    [
        ("nuit", 0), ("aube", 5), ("matin", 7), ("midi", 12), ("après-midi", 14), ("soir", 18), ("nuit", 22),
    ];

    /// <summary>The moments offered when a universe starts its runs (each one once).</summary>
    public static readonly IReadOnlyList<string> StartMoments = ["aube", "matin", "midi", "après-midi", "soir", "nuit"];

    /// <summary>The units a duration can be given in, and their length in minutes in day mode.</summary>
    public static readonly IReadOnlyDictionary<string, long> Units = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
    {
        ["minute"] = 1,
        ["heure"] = 60,
        ["jour"] = 1440,
        ["semaine"] = 10_080,
        ["mois"] = 43_200,
        ["année"] = 525_600,
    };

    /// <summary>The most a single page may move the clock by: a jump of years is a choice, ten centuries is a slip.</summary>
    public const long MaxJumpMinutes = 525_600L * 100;

    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    /// <summary>The minute of the first day a run starts at, in day mode (the start of its moment, plus an hour).</summary>
    public static int StartMinuteOfDay(SceneSettings settings)
    {
        var moment = settings.StartMoment ?? "matin";
        var hour = Moments.FirstOrDefault(m => string.Equals(m.Name, moment, StringComparison.OrdinalIgnoreCase)).StartHour;
        return (moment == "nuit" ? 22 : hour + 1) * 60;
    }

    /// <summary>« Jour 3, soir » or « mardi 12 mars 1888, 20 h 15 de l'ère des Verriers »; null when the time is unknown.</summary>
    public static string? Describe(SceneSettings settings, long? elapsedMinutes)
    {
        if (elapsedMinutes is not { } elapsed)
            return null;

        if (settings.IsCalendar)
        {
            var now = settings.StartDateTime!.Value.AddMinutes(elapsed);
            var text = now.ToString("dddd d MMMM yyyy, H' h 'mm", French);
            return string.IsNullOrWhiteSpace(settings.Era) ? text : $"{text} {settings.Era.Trim()}";
        }

        var absolute = StartMinuteOfDay(settings) + elapsed;
        var day = 1 + (absolute / 1440);
        var hourOfDay = (int)(absolute % 1440 / 60);
        var moment = Moments.Last(m => m.StartHour <= hourOfDay).Name;
        return $"Jour {day}, {moment}";
    }

    /// <summary>The clock's reading at a date (calendar mode), never before the run's start.</summary>
    public static long ElapsedAt(SceneSettings settings, DateTime at)
        => settings.StartDateTime is { } start ? Math.Max(0, (long)(at - start).TotalMinutes) : 0;

    /// <summary>The clock's reading at the start of a moment of a day (day mode: « Jour 2, soir »), never before the start.</summary>
    public static long ElapsedAt(SceneSettings settings, int day, string moment)
    {
        // « nuit » starts twice a day (0 h and 22 h): a night asked for is the evening's.
        var hour = moment == "nuit" ? 22 : Moments.FirstOrDefault(m => string.Equals(m.Name, moment, StringComparison.OrdinalIgnoreCase)).StartHour;
        var absolute = ((long)Math.Max(1, day) - 1) * 1440 + hour * 60;
        return Math.Max(0, absolute - StartMinuteOfDay(settings));
    }

    /// <summary>The date of a reading (calendar mode), or null.</summary>
    public static DateTime? DateAt(SceneSettings settings, long? elapsedMinutes)
        => settings.IsCalendar && elapsedMinutes is { } elapsed ? settings.StartDateTime!.Value.AddMinutes(elapsed) : null;

    /// <summary>The day and the moment of a reading (day mode).</summary>
    public static (int Day, string Moment) DayAndMoment(SceneSettings settings, long? elapsedMinutes)
    {
        var absolute = StartMinuteOfDay(settings) + (elapsedMinutes ?? 0);
        var hourOfDay = (int)(absolute % 1440 / 60);
        return ((int)(1 + (absolute / 1440)), Moments.Last(m => m.StartHour <= hourOfDay).Name);
    }

    /// <summary>
    /// Moves the clock on to the moment of the day the page ends at, when it is not there yet: to
    /// the next start of that moment, never backwards. Seen live on 29/11/2026: the analyst said no
    /// time had passed on a page where « la lumière grise du matin a cédé à l'obscurité » — naming
    /// the moment is easier for a model than measuring a duration.
    /// </summary>
    public static long? SnapToMoment(SceneSettings settings, long? elapsedMinutes, string? moment)
    {
        if (elapsedMinutes is not { } elapsed || string.IsNullOrWhiteSpace(moment))
            return elapsedMinutes;

        var target = moment.Trim();
        var starts = Moments.Where(m => string.Equals(m.Name, target, StringComparison.OrdinalIgnoreCase)).Select(m => m.StartHour).ToList();
        if (starts.Count == 0)
            return elapsed;

        var absolute = OriginMinuteOfDay(settings) + elapsed;
        var hourOfDay = (int)(absolute % 1440 / 60);
        if (string.Equals(Moments.Last(m => m.StartHour <= hourOfDay).Name, target, StringComparison.OrdinalIgnoreCase))
            return elapsed;

        var dayStart = absolute - (absolute % 1440);
        for (var day = 0; day <= 1; day++)
        {
            foreach (var hour in starts.Order())
            {
                var at = dayStart + (day * 1440) + (hour * 60);
                if (at > absolute)
                    return elapsed + (at - absolute);
            }
        }

        return elapsed;
    }

    /// <summary>The minute of the day the clock's zero falls on.</summary>
    private static long OriginMinuteOfDay(SceneSettings settings)
        => settings.IsCalendar ? (long)settings.StartDateTime!.Value.TimeOfDay.TotalMinutes : StartMinuteOfDay(settings);

    /// <summary>
    /// Moves the clock forward: a negative or unknown duration moves nothing, a duration beyond
    /// <see cref="MaxJumpMinutes"/> is capped. Months and years follow the calendar in calendar mode.
    /// </summary>
    /// <summary>
    /// The unit as <see cref="Units"/> knows it: « minutes », « min », « heures », « h », « jours »,
    /// « ans »… Seen live on 29/11/2026: answered « minutes », the clock never moved. Null when unknown.
    /// </summary>
    public static string? UnitOf(string? unit)
    {
        if (string.IsNullOrWhiteSpace(unit))
            return null;

        var u = unit.Trim().ToLowerInvariant().Replace('é', 'e').Replace('è', 'e');
        return u switch
        {
            "minute" or "minutes" or "min" or "mins" or "mn" => "minute",
            "heure" or "heures" or "h" or "hr" or "hrs" => "heure",
            "jour" or "jours" or "j" or "journee" or "journees" => "jour",
            "semaine" or "semaines" or "sem" => "semaine",
            "mois" => "mois",
            "annee" or "annees" or "an" or "ans" => "année",
            _ => null,
        };
    }

    /// <summary>The least time a page takes, when the agent measured none.</summary>
    public const int MinPageMinutes = 5;

    /// <summary>
    /// The most a page moves the clock without a passage that shows the time passing (a jump the
    /// author asks for is applied before the page, by the page plan).
    /// </summary>
    public const int MaxUnprovenMinutes = 60;

    public static long? Advance(SceneSettings settings, long? elapsedMinutes, long amount, string? unit)
    {
        if (elapsedMinutes is not { } elapsed)
            return null;
        if (amount <= 0 || UnitOf(unit) is not { } known || !Units.TryGetValue(known, out var minutesPerUnit))
            return elapsed;
        unit = known;

        long step;
        if (settings.IsCalendar && unit.Trim() is var u && (u.Equals("mois", StringComparison.OrdinalIgnoreCase) || u.Equals("année", StringComparison.OrdinalIgnoreCase)))
        {
            var now = settings.StartDateTime!.Value.AddMinutes(elapsed);
            var count = (int)Math.Min(amount, 1200);
            var later = u.Equals("mois", StringComparison.OrdinalIgnoreCase) ? now.AddMonths(count) : now.AddYears(Math.Min(count, 100));
            step = (long)(later - now).TotalMinutes;
        }
        else
        {
            step = amount > MaxJumpMinutes / minutesPerUnit ? MaxJumpMinutes : amount * minutesPerUnit;
        }

        return elapsed + Math.Min(step, MaxJumpMinutes);
    }
}

/// <summary>A universe's time settings while they are edited (wizard, universe editor).</summary>
public sealed class SceneSettingsDraft
{
    /// <summary>Gets or sets <see cref="SceneSettings.DayMode"/> or <see cref="SceneSettings.CalendarMode"/>.</summary>
    public string Mode { get; set; } = SceneSettings.DayMode;

    /// <summary>Gets or sets the starting moment (day mode).</summary>
    public string StartMoment { get; set; } = "matin";

    /// <summary>Gets or sets the starting date and hour (calendar mode).</summary>
    public DateTime? StartDate { get; set; }

    /// <summary>Gets or sets what follows the year (calendar mode).</summary>
    public string Era { get; set; } = string.Empty;

    /// <summary>Gets or sets the starting place (empty for none).</summary>
    public string StartPlace { get; set; } = string.Empty;

    /// <summary>Gets a value indicating whether the calendar mode lacks a valid start date (it then counts days).</summary>
    public bool CalendarWithoutDate => this.Mode == SceneSettings.CalendarMode && this.StartDate is null;

    /// <summary>The draft of a universe's settings (the defaults for one that has none).</summary>
    public static SceneSettingsDraft From(SceneSettings? settings) => new()
    {
        Mode = settings?.Mode ?? SceneSettings.DayMode,
        StartMoment = settings?.StartMoment ?? "matin",
        StartDate = settings?.StartDateTime,
        Era = settings?.Era ?? string.Empty,
        StartPlace = settings?.StartPlace ?? string.Empty,
    };

    /// <summary>The settings to save.</summary>
    public SceneSettings ToSettings()
    {
        var calendar = this.Mode == SceneSettings.CalendarMode;
        return new SceneSettings(
            calendar ? SceneSettings.CalendarMode : SceneSettings.DayMode,
            calendar ? null : this.StartMoment,
            calendar ? this.StartDate : null,
            calendar && !string.IsNullOrWhiteSpace(this.Era) ? this.Era.Trim() : null,
            string.IsNullOrWhiteSpace(this.StartPlace) ? null : this.StartPlace.Trim());
    }
}
