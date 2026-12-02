namespace Narratum.Web.Services;

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

using Narratum.Orchestration.Models;
using Narratum.Web.Models;
using Narratum.Web.Services.Prompting;

/// <summary>
/// The run's character register and scene, kept by code (lots 3 and 7; « le modèle propose, le code
/// décide et applique »). The scene and characters agent only proposes; here each proposal is
/// checked — the character is in the page, the trait or field belongs to the universe's lists, a
/// change cites a passage found word for word in the page, a personality shift stays within
/// <see cref="MaxTraitShift"/> points — and applied, dated and noted in the character's history,
/// or rejected with its reason.
/// </summary>
public static class CharacterRegister
{
    /// <summary>The most a trait may move in one page (decision Q9).</summary>
    public const int MaxTraitShift = 5;

    /// <summary>The most new facts a character gains in one page.</summary>
    public const int MaxNewFactsPerPage = 3;

    /// <summary>The changes a character's history keeps (the latest ones).</summary>
    public const int MaxHistory = 60;

    /// <summary>A proof shorter than this proves nothing (« elle »).</summary>
    public const int MinProofLength = 8;

    /// <summary>The longest place or appearance value kept.</summary>
    public const int MaxValueLength = 120;

    /// <summary>A run's starting register: the universe's sheets, not met yet (page 0).</summary>
    public static IReadOnlyList<CharacterProfile> Seed(IEnumerable<WorldCharacter>? sheets)
        => [.. (sheets ?? []).Where(c => !string.IsNullOrWhiteSpace(c.Name)).Select(FromSheet)];

    /// <summary>
    /// The register to start a page from: the previous page's, with the universe's sheets it lacks
    /// (a run started before lot 3, whose roster came only from the agent) added or completed —
    /// never overwriting what the run has already recorded.
    /// </summary>
    public static IReadOnlyList<CharacterProfile> Reconcile(IReadOnlyList<CharacterProfile> previous, IEnumerable<WorldCharacter>? sheets)
    {
        var register = previous.ToList();
        foreach (var sheet in (sheets ?? []).Where(c => !string.IsNullOrWhiteSpace(c.Name)))
        {
            var index = IndexOf(register, sheet.Name);
            if (index < 0)
            {
                register.Add(FromSheet(sheet));
                continue;
            }

            var entry = register[index];
            if (entry.FromUniverse)
                continue;

            register[index] = entry with
            {
                Aliases = MergeNames(entry.Aliases, sheet.Aliases),
                Summary = entry.Summary ?? sheet.Summary,
                Secret = entry.Secret ?? sheet.Secret,
                SecretPolicy = entry.Secret is null ? sheet.SecretPolicy : entry.SecretPolicy,
                Playable = sheet.Playable,
                FromUniverse = true,
                Appearance = entry.Appearance ?? sheet.Appearance,
                Personality = entry.Personality ?? sheet.Personality,
            };
        }

        return register;
    }

    /// <summary>
    /// The characters the page shows: their name or another name appears in it, or they were
    /// present at the end of the previous page and in the agent's « present » list.
    /// </summary>
    public static IReadOnlyList<CharacterProfile> InScene(IReadOnlyList<CharacterProfile> register, string pageText)
    {
        var text = Normalize(pageText);
        return [.. register.Where(c => Mentioned(c, text))];
    }

    /// <summary>The index of the sheet a name designates (its name or another name), or -1.</summary>
    public static int IndexOf(IReadOnlyList<CharacterProfile> register, string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return -1;

        for (var i = 0; i < register.Count; i++)
        {
            var c = register[i];
            if (StoryCharacters.SameCharacter(c.Name, name)
                || (c.Aliases ?? []).Any(a => StoryCharacters.SameCharacter(a, name)))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// True when the passage is in the page: word for word once quotes, case and spacing are set
    /// aside, or lightly reworded — one sentence of the page holds every meaningful word of it, in
    /// any order. Seen live on 29/11/2026: the analyst quoted « remet ses gants de laine » as a
    /// sentence of its own. A changed word still fails: « Elle pleure » is not « Elle rougit ».
    /// </summary>
    public static bool ProofHolds(string? proof, string pageText)
    {
        if (string.IsNullOrWhiteSpace(proof))
            return false;

        // « [...] » or « (…) » marks a cut, like « … » (seen live on 29/11/2026 with Cydonia IQ3_M).
        proof = Regex.Replace(proof, @"[\[\(]\s*(?:\.\.\.|…)\s*[\]\)]", "…");

        var text = Normalize(pageText);
        var fragments = Normalize(proof)
            .Split(["...", "…"], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(f => f.Trim(' ', ',', ';'))
            .Where(f => f.Length > 0)
            .ToList();

        if (fragments.Count == 0 || fragments.Sum(f => f.Length) < MinProofLength)
            return false;
        if (fragments.All(text.Contains))
            return true;

        var words = MeaningfulWords(proof);
        if (words.Count < 2)
            return false;

        // A word of the page counts to its stem: seen live on 29/11/2026, Cydonia IQ3_M cited « Les
        // lunettes glissent » for « les lunettes […] glissant ». « Elle pleure » is still not « Elle rougit ».
        return Regex.Split(pageText, @"(?<=[.!?…])\s+")
            .Select(MeaningfulWords)
            .Any(sentence => words.All(w => sentence.Any(s => SameStem(w, s))));
    }

    /// <summary>The cited passages a report must have before <see cref="DescribesAnotherPage"/> judges it.</summary>
    public const int MinProofsToJudge = 2;

    /// <summary>
    /// True when the characters agent cited passages, none of which is in the page: it described
    /// another page. Seen on the run of 30/11/2026 (page 8): five passages of the previous page's
    /// sequel, all rejected one by one, while the scene the same answer gave was applied.
    /// </summary>
    public static bool DescribesAnotherPage(CharacterReport report, string pageText)
    {
        var proofs = CitedPassages(report);
        return proofs.Count >= MinProofsToJudge && !proofs.Any(p => ProofHolds(p, pageText));
    }

    /// <summary>Every passage the characters agent cited, in its order.</summary>
    public static IReadOnlyList<string> CitedPassages(CharacterReport report)
        => [.. (report.Updates ?? [])
            .SelectMany(u => (u.Gestures ?? []).Select(g => g.Proof).Concat((u.TraitShifts ?? []).Select(t => t.Proof)))
            .Concat((report.Newcomers ?? []).SelectMany(n => (n.Gestures ?? []).Select(g => g.Proof).Append(n.Proof)))
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p!.Trim())];

    /// <summary>The letters two forms of a word share at least: « GLISS » in « glissent », « glissant ».</summary>
    public const int StemLength = 5;

    private static bool SameStem(string a, string b)
        => a == b || (a.Length >= StemLength && b.Length >= StemLength && string.CompareOrdinal(a, 0, b, 0, StemLength) == 0);

    /// <summary>True when every word of the place's name is in the second half of the page, where it ends.</summary>
    private static bool NamedNearTheEnd(string place, string pageText)
    {
        var words = MeaningfulWords(place);
        var end = MeaningfulWords(pageText[(pageText.Length / 2)..]);
        return words.Count > 0 && words.All(w => end.Any(e => SameStem(w, e)));
    }

    /// <summary>The words of four letters or more, without case or accents.</summary>
    private static HashSet<string> MeaningfulWords(string text)
        => Regex.Split(Fold(text), @"[^\p{L}]+").Where(w => w.Length >= 4).ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Applies the agent's report to the register and the scene, and says what was applied and what
    /// was rejected. A missing report (the agent failed) still marks the characters the page names
    /// as met and keeps the clock where it was.
    /// </summary>
    /// <param name="counterReadings">The counters agent's answer, or null when it gave none (the counters stay).</param>
    public static RegisterOutcome Apply(RegisterInput input, SceneReport? report, IReadOnlyList<CounterReading>? counterReadings = null)
    {
        var register = input.Register.ToList();
        var applied = new List<string>();
        var rejected = new List<string>();
        var page = input.PageIndex;
        var text = input.PageText;
        var traits = input.PersonalityTraits;
        var fields = input.AppearanceFields;

        // 1. Newcomers first, so the scene and the updates can name them.
        foreach (var newcomer in report?.Newcomers ?? [])
        {
            if (string.IsNullOrWhiteSpace(newcomer.Name))
                continue;

            var name = Clip(newcomer.Name.Trim(), 80);
            if (IndexOf(register, name) is var known and >= 0)
            {
                // A known character under another name: their first appearance, not a new sheet.
                register[known] = ApplyGestures(
                    FirstAppearance(register[known], newcomer.InitialTraits, input, applied, rejected), newcomer.Gestures, input, applied, rejected);
                continue;
            }

            if (!ProofHolds(newcomer.Proof, text) && !Mentioned(name, Normalize(text)))
            {
                rejected.Add($"{name} · arrivée rejetée : ni le nom ni le passage cité ne sont dans la page");
                continue;
            }

            if (IsPlaceOrThing(name, newcomer.Role, input))
            {
                rejected.Add($"{name} · arrivée rejetée : un lieu, un objet ou un groupe, pas un personnage");
                continue;
            }

            var entry = new CharacterProfile(
                name, Clip(newcomer.Role?.Trim() ?? string.Empty, 80), string.Empty, string.Empty, [],
                Summary: Blank(newcomer.Summary), Met: true,
                History: [new RegisterChange(page, "arrivée", name, null, Blank(newcomer.Summary), Proof: Blank(newcomer.Proof))]);
            register.Add(ApplyGestures(FirstAppearance(entry, newcomer.InitialTraits, input, applied, rejected), newcomer.Gestures, input, applied, rejected));
            applied.Add($"{name} · nouveau personnage{(string.IsNullOrWhiteSpace(newcomer.Role) ? string.Empty : $" ({newcomer.Role.Trim()})")}");
        }

        // 2. Who is in the page: named in it, or listed present by the agent.
        var normalizedText = Normalize(text);
        var inScene = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in register.Where(c => Mentioned(c, normalizedText) || IndexOf(input.Register, c.Name) < 0))
            inScene.Add(c.Name);
        var present = new List<string>();
        var presentBefore = input.SceneBefore.Present ?? [];
        foreach (var name in report?.Scene?.Present ?? [])
        {
            var index = IndexOf(register, name);
            if (index < 0 || present.Contains(register[index].Name))
                continue;

            // Someone present at the end was there at the start, or the page names them: seen live on
            // 30/11/2026, an agent describing another page put the receptionist in an office scene.
            var who = register[index];
            if (presentBefore.Contains(who.Name) || inScene.Contains(who.Name) || IsPlayed(who, input.PlayedCharacter))
                present.Add(who.Name);
            else
                rejected.Add($"{who.Name} · rejeté des présents : ni dans la scène au début de la page, ni nommé dans la page");
        }

        // No scene from the agent: those present at the start stay. Seen on the run of 30/11/2026,
        // « everyone the page names » put a dead man and two characters left at the office in
        // Claire's flat (audit C19).
        if (report?.Scene is null)
            present.AddRange(presentBefore.Where(n => IndexOf(register, n) >= 0 && !present.Contains(n)));

        // The played character is in every page they narrate, named or not (lot 4).
        foreach (var c in register.Where(c => IsPlayed(c, input.PlayedCharacter)))
        {
            inScene.Add(c.Name);
            if (!present.Contains(c.Name))
                present.Insert(0, c.Name);
        }
        foreach (var name in present)
            inScene.Add(name);

        // 3. Updates, each checked.
        foreach (var update in report?.Updates ?? [])
        {
            var index = IndexOf(register, update.Name);
            if (index < 0)
            {
                // Seen live on 29/11/2026: Cartwright, Hargrove, Elena and Olden, named in the page, were
                // sent as updates of sheets that did not exist, and never got one. Named in the page,
                // and a being: they are newcomers.
                if (!string.IsNullOrWhiteSpace(update.Name)
                    && Clip(update.Name.Trim(), 80) is var unknown
                    && Mentioned(unknown, normalizedText)
                    && !IsPlaceOrThing(unknown, null, input))
                {
                    var arrival = new CharacterProfile(
                        unknown, string.Empty, string.Empty, string.Empty, [],
                        Summary: Blank(update.Evolution), Met: true,
                        History: [new RegisterChange(page, "arrivée", unknown, null, Blank(update.Evolution))]);
                    register.Add(FirstAppearance(arrival, update.InitialTraits, input, applied, rejected));
                    inScene.Add(unknown);
                    applied.Add($"{unknown} · nouveau personnage (nommé dans la page)");
                    index = register.Count - 1;
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(update.Name))
                        rejected.Add($"{update.Name} · rejeté : aucune fiche à ce nom");
                    continue;
                }
            }

            var entry = register[index];
            if (!inScene.Contains(entry.Name))
            {
                rejected.Add($"{entry.Name} · rejeté : absent de la page");
                continue;
            }

            if (!entry.Met)
                entry = FirstAppearance(entry, update.InitialTraits, input, applied, rejected);
            else
                entry = ApplyInitialTraits(entry, update.InitialTraits, input, applied, rejected);

            entry = ApplyUpdate(entry, update, input, register, applied, rejected);
            register[index] = entry;
        }

        // 4. The scene: the clock moves by what the agent measured, the place follows.
        var before = input.SceneBefore;
        // A page always takes some time: seen live on 29/11/2026, both Cydonias answered 0 on every
        // page, and the scene stayed « Jour 1, matin » while Ilse went down to the cellar and explored.
        // And when the agent's measure moved nothing (an unknown unit), the page still took its time.
        var elapsed = before.ElapsedMinutes;
        var place = before.Place;
        if (report?.Scene is { } s)
        {
            var measured = StoryClock.Advance(input.Settings, before.ElapsedMinutes, s.ElapsedAmount, s.ElapsedUnit);
            if (measured == before.ElapsedMinutes)
                measured = StoryClock.Advance(input.Settings, before.ElapsedMinutes, StoryClock.MinPageMinutes, "minute");
            elapsed = StoryClock.SnapToMoment(input.Settings, measured, s.Moment);

            // More than an hour needs a passage of the page that shows it: seen on the run of
            // 30/11/2026, a page of a few exchanges at 9 h ended at 18 h (audit C17).
            if (elapsed - before.ElapsedMinutes > StoryClock.MaxUnprovenMinutes && !ProofHolds(s.TimeProof, text))
            {
                elapsed = before.ElapsedMinutes + Math.Min(StoryClock.MaxUnprovenMinutes, Math.Max(StoryClock.MinPageMinutes, (measured ?? 0) - (before.ElapsedMinutes ?? 0)));
                rejected.Add($"durée ramenée à {elapsed - before.ElapsedMinutes} minutes : aucun passage cité de la page ne montre plus d'une heure écoulée" + Quoted(s.TimeProof));
            }

            if (PlaceOf(s.Place, input.PlaceNames) is { } proposed && !string.Equals(proposed, before.Place, StringComparison.OrdinalIgnoreCase))
            {
                // A new place needs the passage that shows it (the same run: an office scene ended
                // « à l'accueil », quoting a page that did not exist), or the page names it where it
                // ends (the second live run: a paraphrased quote, the move to the reception was real).
                // The first place needs none.
                if (before.Place is null || ProofHolds(s.PlaceProof, text) || NamedNearTheEnd(proposed, text))
                    place = proposed;
                else
                    rejected.Add($"lieu « {proposed} » rejeté : passage cité introuvable dans la page" + Quoted(s.PlaceProof));
            }
        }

        // The counters (P3): the code counts the passages the counters agent judged, each found in the page.
        var scene = new SceneState(elapsed, place, present, CountersAfter(input, counterReadings, applied, rejected));

        // 5. Everyone in the page is met, and where the scene is.
        for (var i = 0; i < register.Count; i++)
        {
            if (!inScene.Contains(register[i].Name))
                continue;

            var c = register[i];
            if (!c.Met)
                c = c with { Met = true };
            if (place is not null && !string.Equals(c.Place, place, StringComparison.Ordinal) && present.Contains(c.Name))
                c = Note(c with { Place = place }, new RegisterChange(page, "lieu", "lieu", register[i].Place, place));
            register[i] = c;
        }

        return new RegisterOutcome(register, scene, applied, rejected);
    }

    /// <summary>
    /// The characters the narrator is told about for the next page (lot 5): those present at the end
    /// of the previous page, and those the player's action or the hidden directive names.
    /// </summary>
    public static IReadOnlyList<CharacterProfile> ForNarrator(
        IReadOnlyList<CharacterProfile> register, SceneState sceneBefore, string? requestText, string? played = null)
    {
        var present = new HashSet<string>(sceneBefore.Present ?? [], StringComparer.Ordinal);
        var named = string.IsNullOrWhiteSpace(requestText) ? [] : InScene(register, requestText);
        return [.. register.Where(c => present.Contains(c.Name) || named.Contains(c) || IsPlayed(c, played))];
    }

    /// <summary>The sheet of the played character (lot 4): always in the scene, whatever the page calls them.</summary>
    public static bool IsPlayed(CharacterProfile c, string? played)
        => !string.IsNullOrWhiteSpace(played) && StoryCharacters.SameCharacter(c.Name, played);

    /// <summary>
    /// The state of the characters in the scene, for the end of the narrator's prompt (lot 5): what
    /// they wear, their marked personality, where they stand, their recent facts and their secret.
    /// Seen live on 29/11/2026: not knowing what Ilse wore, the narrator wrote « ses doigts gantés »
    /// two sentences after she had taken her gloves off.
    /// </summary>
    /// <param name="lastPage">The page just before the one being written: facts and evolutions older than <see cref="RecentPages"/> are left out.</param>
    /// <param name="revealAllowed">Whether the page's directive allows a reveal: a secret told « on directive » is sent only then.</param>
    public static string? DescribeForNarrator(IReadOnlyList<CharacterProfile> characters, int? lastPage = null, bool revealAllowed = true)
    {
        if (characters.Count == 0)
            return null;

        // The wording is in Prompts/narrateur/personnages.prompty.
        return PromptTemplates.Text("narrateur/personnages", new()
        {
            ["personnages"] = PromptTemplates.List(characters, c => new Dictionary<string, object?>
            {
                ["nom"] = c.Name,
                ["pasRencontre"] = !c.Met,
                ["porte"] = PromptTemplates.List(
                    (c.Appearance ?? new Dictionary<string, string>()).Where(a => !IsPlaceholder(a.Value)),
                    a => new Dictionary<string, object?> { ["champ"] = a.Key, ["valeur"] = a.Value, ["suppose"] = IsGuessed(c, a.Key) }),
                ["personnalite"] = PromptTemplates.List(c.Personality, t => new Dictionary<string, object?> { ["trait"] = t.Key, ["score"] = t.Value }),
                ["evolution"] = RecentEvolution(c, lastPage),
                ["faits"] = PromptTemplates.List(RecentFacts(c, lastPage), f => f),
                // A locked secret is never sent: nothing of it can leak (P3, C10). Nor one told « on
                // directive » unless the page's directive allows a reveal: seen on the live benches of
                // 01/12 and 02/12/2026, the mother named the father on the page before the one whose
                // directive asked for it — the first time without a directive, the second with one
                // that only had her come by.
                ["secret"] = c.SecretPolicy == SecretPolicy.Verrouille || (c.SecretPolicy == SecretPolicy.SurConsigne && !revealAllowed)
                    ? string.Empty
                    : PromptTemplates.Trimmed(c.Secret),
                ["politique"] = c.SecretPolicy.ToString(),
            }),
        });
    }

    /// <summary>The recent facts of a character the narrator is reminded of.</summary>
    public const int NarratorFacts = 3;

    /// <summary>How many pages back a fact or an evolution is still « recent » (P5, audit C9).</summary>
    public const int RecentPages = 2;

    /// <summary>
    /// The character's latest facts, dated (« p. 4 : … »), from the last <see cref="RecentPages"/>
    /// pages only. Seen in the test of 30/11/2026: at page 5, « récemment » still told page 3. A
    /// sheet without dated facts (an older run) keeps its last facts, undated.
    /// </summary>
    private static IEnumerable<string> RecentFacts(CharacterProfile c, int? lastPage)
    {
        var dated = (c.History ?? []).Where(h => h.Kind == "fait" && !string.IsNullOrWhiteSpace(h.After)).ToList();
        if (lastPage is null || dated.Count == 0)
            return c.KeyFacts.TakeLast(NarratorFacts);

        return dated.Where(h => h.Page > lastPage - RecentPages).TakeLast(NarratorFacts).Select(h => $"p. {h.Page} : {h.After}");
    }

    /// <summary>Where the character stands, only when a recent page said so (an old one misleads more than it helps).</summary>
    private static string RecentEvolution(CharacterProfile c, int? lastPage)
    {
        if (lastPage is null)
            return PromptTemplates.Trimmed(c.Evolution);

        var last = (c.History ?? []).LastOrDefault(h => h.Kind == "évolution");
        return last is not null && last.Page > lastPage - RecentPages ? PromptTemplates.Trimmed(c.Evolution) : string.Empty;
    }

    /// <summary>What the characters of the scene wear, as facts for the consistency agent (lot 5).</summary>
    public static IEnumerable<string> AppearanceFacts(IReadOnlyList<CharacterProfile> characters)
        => characters
            .Select(c => (c.Name, Worn: (c.Appearance ?? new Dictionary<string, string>()).Where(a => !IsPlaceholder(a.Value) && !IsGuessed(c, a.Key)).ToList()))
            .Where(c => c.Worn.Count > 0)
            .Select(c => $"Au début de la page, {c.Name} porte : {string.Join(" ; ", c.Worn.Select(a => $"{a.Key} = {a.Value}"))}");

    // ---------- Full sheets before the first choice (author's rule of 29/11/2026) ----------

    /// <summary>An appearance field no page and no guess could fill: not empty, but nothing known.</summary>
    public const string Unspecified = "non précisé";

    /// <summary>The score of a trait the model could not infer: neither low nor high.</summary>
    public const int NeutralScore = 50;

    /// <summary>The most characters one call of the sheets agent asks about (a small model loses track beyond).</summary>
    public const int CompletedPerCall = 4;

    /// <summary>
    /// The sheets to complete after a page: on page 1, every sheet of the register (the player's
    /// first choice comes next); later, the characters met on this page for the first time (a value
    /// emptied since, by a gesture or by hand, stays empty). Only sheets with a missing field or
    /// trait; the played character first, then those present.
    /// </summary>
    public static IReadOnlyList<CharacterProfile> NeedingCompletion(
        IReadOnlyList<CharacterProfile> register, IReadOnlyList<CharacterProfile> before, int pageIndex,
        IReadOnlyList<string> traits, IReadOnlyList<string> fields, IReadOnlyList<string> present, string? played)
        => [.. register
            // Seen on the live bench of 01/12/2026: heirs only named in a conversation were dressed
            // (« Pull en cachemire bleu marine »), and the narrator was then told what they wore. A
            // sheet is completed once its character is in the scene (P5, audit C8).
            .Where(c => pageIndex <= 1
                || (c.Met && present.Contains(c.Name) && (!before.Any(b => b.Met && b.Name == c.Name) || NeverCompleted(c))))
            .Where(c => Lacks(c, traits, fields))
            .OrderByDescending(c => IsPlayed(c, played))
            .ThenByDescending(c => present.Contains(c.Name))];

    /// <summary>Why a value was guessed by the sheets agent, not shown by a page or set by the author.</summary>
    public const string Inferred = "valeur de départ déduite";

    /// <summary>Why a score is neutral: nothing to infer it from.</summary>
    public const string NeutralReason = "valeur neutre, non déduite";

    /// <summary>
    /// True when the sheets agent never filled this sheet and no page changed what it wears: a value
    /// missing from it was never there, not one a gesture took off.
    /// </summary>
    public static bool NeverCompleted(CharacterProfile c)
        => !(c.History ?? []).Any(h => h.Reason is Inferred or NeutralReason || h.Kind == "apparence");

    /// <summary>
    /// True when the sheet's value for an appearance field was guessed by the sheets agent and no
    /// page has shown it since: an idea, not a fact (P5, audit C8; seen on 30/11/2026, a guessed
    /// chignon imposed on a woman the page described with short hair).
    /// </summary>
    public static bool IsGuessed(CharacterProfile c, string field)
        => (c.History ?? []).LastOrDefault(h => h.Kind == "apparence" && string.Equals(h.Key, field, StringComparison.OrdinalIgnoreCase))
            is { Reason: Inferred };

    /// <summary>True when a field or a trait of the universe's lists has no value yet.</summary>
    public static bool Lacks(CharacterProfile c, IReadOnlyList<string> traits, IReadOnlyList<string> fields)
        => fields.Any(f => !HasValue(c.Appearance, f)) || traits.Any(t => !(c.Personality?.Keys.Any(k => string.Equals(k, t, StringComparison.OrdinalIgnoreCase)) ?? false));

    /// <summary>
    /// Fills the missing values of the sheets asked about: what the agent inferred first (a field or
    /// trait of the lists only, a score clamped to 0–100), then a neutral value for what is still
    /// missing, so no sheet is left with a hole. A value already there is never touched.
    /// </summary>
    public static IReadOnlyList<CharacterProfile> Complete(
        IReadOnlyList<CharacterProfile> register, IReadOnlyCollection<string> names, SheetCompletion? completion,
        IReadOnlyList<string> traits, IReadOnlyList<string> fields, int page, List<string> applied)
    {
        var list = register.ToList();
        for (var i = 0; i < list.Count; i++)
        {
            var entry = list[i];
            if (!names.Contains(entry.Name))
                continue;

            var answer = completion?.Characters?.FirstOrDefault(c => StoryCharacters.SameCharacter(c.Name ?? string.Empty, entry.Name));
            var appearance = new Dictionary<string, string>(entry.Appearance ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
            var scores = new Dictionary<string, int>(entry.Personality ?? new Dictionary<string, int>(), StringComparer.OrdinalIgnoreCase);
            var inferred = 0;
            var neutral = 0;

            foreach (var pair in answer?.Appearance ?? [])
            {
                if (FieldOf(pair.Field, fields) is not { } field || HasValue(appearance, field) || string.IsNullOrWhiteSpace(pair.Value))
                    continue;
                appearance[field] = Clip(pair.Value.Trim(), MaxValueLength);
                entry = Note(entry, new RegisterChange(page, "apparence", field, null, appearance[field], Inferred));
                inferred++;
            }

            foreach (var score in answer?.Personality ?? [])
            {
                if (TraitOf(score.Trait, traits) is not { } trait || scores.ContainsKey(trait))
                    continue;
                scores[trait] = Math.Clamp(score.Score, CharacterSheet.MinScore, CharacterSheet.MaxScore);
                entry = Note(entry, new RegisterChange(page, "trait", trait, null, scores[trait].ToString(CultureInfo.InvariantCulture), Inferred));
                inferred++;
            }

            foreach (var field in fields.Where(f => !HasValue(appearance, f)))
            {
                appearance[field] = Unspecified;
                neutral++;
            }

            foreach (var trait in traits.Where(t => !scores.ContainsKey(t)))
            {
                scores[trait] = NeutralScore;
                entry = Note(entry, new RegisterChange(page, "trait", trait, null, NeutralScore.ToString(CultureInfo.InvariantCulture), NeutralReason));
                neutral++;
            }

            list[i] = entry with { Appearance = appearance, Personality = scores };
            applied.Add($"{entry.Name} · fiche complétée : {inferred} valeur{(inferred > 1 ? "s" : string.Empty)} déduite{(inferred > 1 ? "s" : string.Empty)}"
                + (neutral > 0 ? $", {neutral} neutre{(neutral > 1 ? "s" : string.Empty)}" : string.Empty));
        }

        return list;
    }

    /// <summary>A placeholder rather than an item: « non précisé ».</summary>
    public static bool IsPlaceholder(string? value)
        => string.Equals(value?.Trim(), Unspecified, StringComparison.OrdinalIgnoreCase);

    private static bool HasValue(IReadOnlyDictionary<string, string>? appearance, string field)
        => appearance?.FirstOrDefault(a => string.Equals(a.Key, field, StringComparison.OrdinalIgnoreCase)) is { Value: { Length: > 0 } };

    // ---------- By hand (lot 6; decision Q6: correct, merge, remove) ----------

    /// <summary>The reason noted in the history of a change made by hand.</summary>
    public const string ByHand = "correction à la main";

    /// <summary>
    /// A correction by hand: the appearance fields, scores and evolution given replace the sheet's;
    /// an empty value clears it. Each change is noted in the history, like the agent's.
    /// </summary>
    public static IReadOnlyList<CharacterProfile> Correct(
        IReadOnlyList<CharacterProfile> register, string name, CharacterCorrection correction, int page)
    {
        var index = register.ToList().FindIndex(c => c.Name == name);
        if (index < 0)
            return register;

        var entry = register[index];
        var appearance = new Dictionary<string, string>(entry.Appearance ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
        foreach (var (field, value) in correction.Appearance ?? new Dictionary<string, string>())
        {
            appearance.TryGetValue(field, out var before);
            var after = Blank(value);
            if (string.Equals(Normalize(before), Normalize(after), StringComparison.Ordinal))
                continue;

            if (after is null)
                appearance.Remove(field);
            else
                appearance[field] = Clip(after, MaxValueLength * 2);
            entry = Note(entry, new RegisterChange(page, "apparence", field, Blank(before), after, ByHand));
        }

        var scores = new Dictionary<string, int>(entry.Personality ?? new Dictionary<string, int>(), StringComparer.OrdinalIgnoreCase);
        foreach (var (trait, value) in correction.Personality ?? new Dictionary<string, int?>())
        {
            int? before = scores.TryGetValue(trait, out var b) ? b : null;
            int? after = value is { } v ? Math.Clamp(v, CharacterSheet.MinScore, CharacterSheet.MaxScore) : null;
            if (before == after)
                continue;

            if (after is { } score)
                scores[trait] = score;
            else
                scores.Remove(trait);
            entry = Note(entry, new RegisterChange(
                page, "trait", trait, before?.ToString(CultureInfo.InvariantCulture), after?.ToString(CultureInfo.InvariantCulture), ByHand));
        }

        if (correction.Evolution is { } evolution && Blank(evolution) != Blank(entry.Evolution))
            entry = Note(entry with { Evolution = Blank(evolution) ?? string.Empty }, new RegisterChange(page, "évolution", "évolution", Blank(register[index].Evolution), Blank(evolution), ByHand));

        var updated = register.ToList();
        updated[index] = entry with
        {
            Appearance = appearance.Count > 0 ? appearance : null,
            Personality = scores.Count > 0 ? scores : null,
        };
        return updated;
    }

    /// <summary>
    /// Merges a duplicate into the sheet kept: its name and other names become other names of the
    /// kept one (so the agent finds them there next time), its facts and history join, and what the
    /// kept sheet lacks it takes from the other; what the kept sheet already has stays.
    /// </summary>
    public static IReadOnlyList<CharacterProfile> Merge(IReadOnlyList<CharacterProfile> register, string keep, string absorb, int page)
    {
        var list = register.ToList();
        var k = list.FindIndex(c => c.Name == keep);
        var a = list.FindIndex(c => c.Name == absorb);
        if (k < 0 || a < 0 || k == a)
            return register;

        var kept = list[k];
        var other = list[a];
        var aliases = (kept.Aliases ?? []).Concat([other.Name]).Concat(other.Aliases ?? [])
            .Where(n => !string.IsNullOrWhiteSpace(n) && !StoryCharacters.SameCharacter(n.Trim(), kept.Name))
            .Select(n => n.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var merged = StoryCharacters.Capped(kept with
        {
            Role = string.IsNullOrWhiteSpace(kept.Role) ? other.Role : kept.Role,
            Description = string.IsNullOrWhiteSpace(kept.Description) ? other.Description : kept.Description,
            Evolution = string.IsNullOrWhiteSpace(kept.Evolution) ? other.Evolution : kept.Evolution,
            KeyFacts = [.. kept.KeyFacts.Concat(other.KeyFacts).DistinctBy(StoryCharacters.Normalize, StringComparer.Ordinal)],
            Aliases = aliases.Count > 0 ? aliases : null,
            Summary = kept.Summary ?? other.Summary,
            Secret = kept.Secret ?? other.Secret,
            SecretPolicy = kept.Secret is null ? other.SecretPolicy : kept.SecretPolicy,
            Playable = kept.Playable || other.Playable,
            FromUniverse = kept.FromUniverse || other.FromUniverse,
            Met = kept.Met || other.Met,
            Place = kept.Place ?? other.Place,
            Appearance = Combine(other.Appearance, kept.Appearance),
            Personality = Combine(other.Personality, kept.Personality),
            History = [.. (other.History ?? []).Concat(kept.History ?? []).OrderBy(h => h.Page)],
        });
        merged = Note(merged, new RegisterChange(page, "fusion", other.Name, other.Name, kept.Name, ByHand));

        list[k] = merged;
        list.RemoveAt(a);
        return list;
    }

    /// <summary>Takes a sheet out of the register (an object taken for a character, a mistake).</summary>
    public static IReadOnlyList<CharacterProfile> Remove(IReadOnlyList<CharacterProfile> register, string name)
        => [.. register.Where(c => c.Name != name)];

    /// <summary>The scene once a sheet is merged into another (its name replaced) or removed (its name gone).</summary>
    public static SceneState RenameInScene(SceneState scene, string from, string? to)
    {
        var present = (scene.Present ?? []).Select(n => n == from ? to : n).OfType<string>().Distinct(StringComparer.Ordinal).ToList();
        return scene with { Present = present };
    }

    /// <summary>
    /// A sheet of the run, as the universe's sheet for the runs to come: summary, other names,
    /// description, secret, and its current appearance and personality as their starting values.
    /// </summary>
    public static WorldCharacter ToSheet(CharacterProfile c) => new(
        c.Name,
        string.IsNullOrWhiteSpace(c.Description) ? Blank(c.Role) : c.Description.Trim(),
        c.Playable,
        c.Aliases is { Count: > 0 } ? c.Aliases : null,
        Blank(c.Summary),
        Blank(c.Place),
        null,
        Blank(c.Secret),
        c.Personality is { Count: > 0 } ? c.Personality : null,
        c.Appearance is { Count: > 0 } ? c.Appearance : null,
        c.SecretPolicy);

    private static IReadOnlyDictionary<string, T>? Combine<T>(IReadOnlyDictionary<string, T>? under, IReadOnlyDictionary<string, T>? over)
    {
        var result = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in under ?? new Dictionary<string, T>())
            result[key] = value;
        foreach (var (key, value) in over ?? new Dictionary<string, T>())
            result[key] = value;
        return result.Count > 0 ? result : null;
    }

    /// <summary>
    /// The narrator's view of the scene: « Jour 3, soir · lieu : la Halle · présents : Ilse, le Maître »,
    /// then the universe's counters (« · Soupçons : 2 »).
    /// </summary>
    public static string? DescribeScene(SceneSettings settings, SceneState? scene, StoryDynamics? dynamics = null)
    {
        if (scene is null)
            return null;

        // The wording is in Prompts/commun/scene.prompty.
        var line = PromptTemplates.Text("commun/scene", new()
        {
            ["moment"] = StoryClock.Describe(settings, scene.ElapsedMinutes) ?? string.Empty,
            ["lieu"] = PromptTemplates.Blank(scene.Place),
            ["presents"] = PromptTemplates.List(scene.Present, p => p),
            ["compteurs"] = PromptTemplates.List(
                scene.CounterValues(dynamics), c => new Dictionary<string, object?> { ["nom"] = c.Name, ["valeur"] = c.Value }),
        });
        return line.Length == 0 ? null : line;
    }

    private static CharacterProfile FromSheet(WorldCharacter c) => new(
        c.Name.Trim(), string.Empty, c.Description ?? string.Empty, string.Empty, [],
        Aliases: c.Aliases, Summary: c.Summary, Secret: c.Secret, Playable: c.Playable, FromUniverse: true, SecretPolicy: c.SecretPolicy,
        Place: string.IsNullOrWhiteSpace(c.Place) ? null : c.Place.Trim(),
        Appearance: c.Appearance, Personality: c.Personality, History: []);

    /// <summary>A first appearance: the character is met, and takes the starting scores the sheet lacks.</summary>
    private static CharacterProfile FirstAppearance(
        CharacterProfile entry, IReadOnlyList<TraitScore>? initial, RegisterInput input, List<string> applied, List<string> rejected)
        => ApplyInitialTraits(entry with { Met = true }, initial, input, applied, rejected);

    /// <summary>
    /// The inventory of what a character wears, kept by code: each gesture, in page order, puts an
    /// item in a field (« met »), takes it out (« retire ») or replaces a single value (« change »).
    /// A gesture counts only if its passage is in the page and names the item (« gant » in « doigts
    /// gantés »), so an object only held, or a passage about something else, changes nothing.
    /// </summary>
    private static CharacterProfile ApplyGestures(
        CharacterProfile entry, IReadOnlyList<AppearanceGesture>? gestures, RegisterInput input, List<string> applied, List<string> rejected)
    {
        var appearance = new Dictionary<string, string>(entry.Appearance ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
        var changed = false;
        foreach (var gesture in gestures ?? [])
        {
            if (string.IsNullOrWhiteSpace(gesture.Item))
                continue;

            var item = Clip(gesture.Item.Trim().TrimEnd('.'), MaxValueLength);
            if (FieldOf(gesture.Field, input.AppearanceFields) is not { } field)
            {
                rejected.Add($"{entry.Name} · {item} rejeté : champ « {gesture.Field} » hors de la liste de l'univers");
                continue;
            }

            if (ActionOf(gesture.Action) is not { } action)
            {
                rejected.Add($"{entry.Name} · {item} rejeté : geste « {gesture.Action} » inconnu");
                continue;
            }

            if (!ProofHolds(gesture.Proof, input.PageText))
            {
                rejected.Add($"{entry.Name} · {item} ({action}) rejeté : passage cité introuvable dans la page{Quoted(gesture.Proof)}");
                continue;
            }

            // A change of hair or make-up may name the field rather than the new value (« ses cheveux se défont »).
            if (!NamesItem(gesture.Proof!, item) && !(action == Changed && NamesItem(gesture.Proof!, field)))
            {
                rejected.Add($"{entry.Name} · {item} ({action}) rejeté : le passage cité ne nomme pas l'objet{Quoted(gesture.Proof)}");
                continue;
            }

            appearance.TryGetValue(field, out var before);
            var items = Items(before);
            items.RemoveAll(IsPlaceholder); // « non précisé » gives way to what the page shows.
            string after;
            switch (action)
            {
                case Worn:
                    items.RemoveAll(i => SameItem(i, item));
                    items.Add(item);
                    after = string.Join(", ", items);
                    break;
                case Removed:
                    if (items.RemoveAll(i => SameItem(i, item)) == 0)
                        continue; // Nothing of the kind was recorded: nothing to take out.
                    after = string.Join(", ", items);
                    break;
                default:
                    after = item;
                    break;
            }

            if (string.Equals(Normalize(before), Normalize(after), StringComparison.Ordinal))
                continue;

            if (after.Length == 0)
                appearance.Remove(field);
            else
                appearance[field] = Clip(after, MaxValueLength * 2);
            changed = true;
            entry = Note(entry, new RegisterChange(input.PageIndex, "apparence", field, Blank(before), Blank(after), action, Blank(gesture.Proof)));
            applied.Add(action switch
            {
                Worn => $"{entry.Name} · {field} : + {item}",
                Removed => $"{entry.Name} · {field} : − {item}",
                _ => $"{entry.Name} · {field} : {item}",
            });
        }

        return changed ? entry with { Appearance = appearance } : entry;
    }

    private const string Worn = "met";
    private const string Removed = "retire";
    private const string Changed = "change";

    /// <summary>
    /// The gesture, whatever word the model used for it; null for none, or for two at once
    /// (« retire puis met » mixes two gestures: each must come on its own).
    /// </summary>
    private static string? ActionOf(string? action)
    {
        var actions = Regex.Split(Fold(action ?? string.Empty), @"[^\p{L}]+")
            .Select(word => word switch
            {
                "met" or "mettre" or "mis" or "remet" or "porte" or "porter" or "enfile" or "ajoute" or "observe" => Worn,
                "retire" or "retirer" or "enleve" or "enlever" or "ote" or "pose" or "perd" or "range" => Removed,
                "change" or "changer" or "remplace" or "modifie" => Changed,
                _ => null,
            })
            .OfType<string>()
            .Distinct()
            .ToList();
        return actions.Count == 1 ? actions[0] : null;
    }

    /// <summary>« gants de laine, lunettes » → the items of a field.</summary>
    private static List<string> Items(string? value)
        => string.IsNullOrWhiteSpace(value)
            ? []
            : [.. value.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(i => i.Length > 0)];

    /// <summary>Two items are the same thing when their head word is (« gants de laine », « gants de cuir »).</summary>
    private static bool SameItem(string a, string b)
        => HeadStem(a) is { } x && HeadStem(b) is { } y && x == y;

    /// <summary>The passage names the item: a word of it starts with the item's head stem (« gantés » for « gants »).</summary>
    private static bool NamesItem(string proof, string item)
        => HeadStem(item) is { } stem
           && Regex.Split(Fold(proof), @"[^\p{L}]+").Any(w => w.StartsWith(stem, StringComparison.Ordinal));

    private static readonly HashSet<string> NotHeadWords = new(StringComparer.Ordinal)
    {
        "le", "la", "les", "un", "une", "des", "du", "de", "d", "l", "sa", "son", "ses", "leur", "leurs", "paire", "deux",
        "petit", "petite", "petits", "petites", "grand", "grande", "grands", "grandes", "vieux", "vieille", "vieilles",
        "beau", "belle", "beaux", "belles", "joli", "jolie", "long", "longue", "longs", "longues", "fin", "fine", "fines",
        "nouveau", "nouvelle", "gros", "grosse", "simple", "simples",
    };

    /// <summary>The first meaningful word of an item, cut to four letters: « gants de laine » → « gant ».</summary>
    private static string? HeadStem(string item)
    {
        var head = Regex.Split(Fold(item), @"[^\p{L}]+").FirstOrDefault(w => w.Length >= 3 && !NotHeadWords.Contains(w));
        return head is null ? null : head[..Math.Min(4, head.Length)];
    }

    private static CharacterProfile ApplyInitialTraits(
        CharacterProfile entry, IReadOnlyList<TraitScore>? initial, RegisterInput input, List<string> applied, List<string> rejected)
    {
        var scores = new Dictionary<string, int>(entry.Personality ?? new Dictionary<string, int>(), StringComparer.OrdinalIgnoreCase);
        var started = new List<string>();
        foreach (var score in initial ?? [])
        {
            if (TraitOf(score.Trait, input.PersonalityTraits) is not { } trait)
            {
                rejected.Add($"{entry.Name} · « {score.Trait} » rejeté : trait hors de la liste de l'univers");
                continue;
            }

            if (scores.ContainsKey(trait))
                continue; // Already scored: only a bounded shift may move it.

            var value = Math.Clamp(score.Score, CharacterSheet.MinScore, CharacterSheet.MaxScore);
            scores[trait] = value;
            entry = Note(entry, new RegisterChange(input.PageIndex, "trait", trait, null, value.ToString(CultureInfo.InvariantCulture), "valeur de départ"));
            started.Add($"{trait} {value}");
        }

        if (started.Count > 0)
            applied.Add($"{entry.Name} · personnalité de départ : {string.Join(", ", started)}");
        return started.Count == 0 ? entry : entry with { Personality = scores };
    }

    private static CharacterProfile ApplyUpdate(
        CharacterProfile entry, CharacterUpdate update, RegisterInput input, IReadOnlyList<CharacterProfile> register,
        List<string> applied, List<string> rejected)
    {
        var page = input.PageIndex;
        var text = input.PageText;

        if (Blank(update.Evolution) is { } evolution && evolution != entry.Evolution)
        {
            // Dated, so the narrator is told only a recent one (P5, audit C9).
            entry = Note(entry with { Evolution = Clip(evolution, 240) }, new RegisterChange(page, "évolution", "évolution", Blank(entry.Evolution), Clip(evolution, 240)));
        }

        // Facts: at most three a page, never one already known.
        var known = entry.KeyFacts.Select(StoryCharacters.Normalize).ToHashSet(StringComparer.Ordinal);
        var facts = (update.NewFacts ?? [])
            .Select(f => f?.Trim())
            .Where(f => !string.IsNullOrWhiteSpace(f) && known.Add(StoryCharacters.Normalize(f!)))
            .Take(MaxNewFactsPerPage)
            .Cast<string>()
            .ToList();
        if (facts.Count > 0)
        {
            entry = StoryCharacters.Capped(entry with { KeyFacts = [.. entry.KeyFacts, .. facts] });
            foreach (var fact in facts)
                entry = Note(entry, new RegisterChange(page, "fait", "fait", null, fact));
            applied.Add($"{entry.Name} · {facts.Count} fait{(facts.Count > 1 ? "s" : string.Empty)} nouveau{(facts.Count > 1 ? "x" : string.Empty)}");
        }

        // Other names: only one the page actually uses, and nobody else's.
        foreach (var alias in update.NewAliases ?? [])
        {
            var name = alias?.Trim();
            if (string.IsNullOrWhiteSpace(name) || IndexOf(register, name) >= 0)
                continue;
            if (!Normalize(text).Contains(Normalize(name), StringComparison.Ordinal))
            {
                rejected.Add($"{entry.Name} · autre nom « {name} » rejeté : absent de la page");
                continue;
            }

            entry = Note(entry with { Aliases = MergeNames(entry.Aliases, [name]) }, new RegisterChange(page, "nom", "autre nom", null, name));
            applied.Add($"{entry.Name} · aussi appelé « {name} »");
        }

        // Appearance: the gestures of the page, applied in order to the inventory.
        entry = ApplyGestures(entry, update.Gestures, input, applied, rejected);

        // Personality: a bounded shift, with its passage, on a trait that has a score.
        var scores = new Dictionary<string, int>(entry.Personality ?? new Dictionary<string, int>(), StringComparer.OrdinalIgnoreCase);
        var scoresChanged = false;
        foreach (var shift in update.TraitShifts ?? [])
        {
            if (TraitOf(shift.Trait, input.PersonalityTraits) is not { } trait)
            {
                rejected.Add($"{entry.Name} · « {shift.Trait} » rejeté : trait hors de la liste de l'univers");
                continue;
            }

            if (shift.Delta == 0)
                continue;
            if (!scores.TryGetValue(trait, out var before))
            {
                rejected.Add($"{entry.Name} · {trait} rejeté : pas encore de valeur de départ");
                continue;
            }

            if (!ProofHolds(shift.Proof, text))
            {
                rejected.Add($"{entry.Name} · {trait} {Signed(shift.Delta)} rejeté : passage cité introuvable dans la page{Quoted(shift.Proof)}");
                continue;
            }

            var delta = Math.Clamp(shift.Delta, -MaxTraitShift, MaxTraitShift);
            var after = Math.Clamp(before + delta, CharacterSheet.MinScore, CharacterSheet.MaxScore);
            if (after == before)
                continue;

            scores[trait] = after;
            scoresChanged = true;
            entry = Note(entry, new RegisterChange(
                page, "trait", trait, before.ToString(CultureInfo.InvariantCulture), after.ToString(CultureInfo.InvariantCulture),
                Blank(shift.Reason), Blank(shift.Proof)));
            applied.Add($"{entry.Name} · {trait} {before} → {after} ({Signed(after - before)}{(delta != shift.Delta ? $", borné depuis {Signed(shift.Delta)}" : string.Empty)})");
        }

        return scoresChanged ? entry with { Personality = scores } : entry;
    }

    private static CharacterProfile Note(CharacterProfile entry, RegisterChange change)
    {
        var history = (entry.History ?? []).Append(change).ToList();
        return entry with { History = history.Count > MaxHistory ? history[^MaxHistory..] : history };
    }

    /// <summary>A universe place when the name matches one, else the free text (the story invents places too).</summary>
    /// <summary>The first words of a role that make a newcomer a place or a thing, not a being.</summary>
    private static readonly HashSet<string> PlaceOrThingRoles =
        ["lieu", "endroit", "salle", "piece", "batiment", "objet", "artefact", "passage", "escalier", "porte", "carte",
         // Seen on the live bench of 30/11/2026: « Fondation Morel », role « Organisme financier », got a sheet and an outfit.
         "organisme", "organisation", "fondation", "societe", "entreprise", "institution", "association", "banque", "fonds", "entite", "cabinet", "etude"];

    /// <summary>The first words of a name that make it an entity, not a person: « Fondation Morel ».</summary>
    private static readonly HashSet<string> EntityWords =
        ["fondation", "societe", "entreprise", "banque", "association", "institution", "organisation", "fonds", "cabinet", "etude", "groupe", "compagnie"];

    /// <summary>The first words of a name that make it a group: « Les sept cartographes ».</summary>
    private static readonly HashSet<string> GroupWords =
        ["les", "des", "ces", "quelques", "plusieurs", "tous", "toutes", "deux", "trois", "quatre", "cinq", "six", "sept", "huit", "neuf", "dix"];

    // Seen live on 29/11/2026: « Archives profondes », role « Lieu secret de la tour », became a
    // character, and the sheets agent then dressed it (« haut : obscurité dense »). A place of the
    // universe, the scene's place, or a role that opens on « lieu », « salle », « objet »… is none.
    // Nor is a group: « Les sept cartographes » got a sheet, one outfit for seven people.
    private static bool IsPlaceOrThing(string name, string? role, RegisterInput input)
    {
        var firstOfName = Regex.Split(Fold(name), @"[^\p{L}\p{N}]+").FirstOrDefault(w => w.Length > 0);
        if (firstOfName is not null && (GroupWords.Contains(firstOfName) || firstOfName.All(char.IsDigit)))
            return true;

        // « La Banque Rhône », « Fondation Morel »: the first word after an article.
        var noun = Regex.Split(Fold(name), @"[^\p{L}\p{N}]+").FirstOrDefault(w => w.Length > 0 && w is not ("la" or "le" or "l"));
        if (noun is not null && EntityWords.Contains(noun))
            return true;

        if (input.PlaceNames.Any(p => StoryCharacters.SameCharacter(p, name)))
            return true;
        if (input.SceneBefore.Place is { } place && StoryCharacters.SameCharacter(place, name))
            return true;

        var first = Regex.Split(Fold(role ?? string.Empty), @"[^\p{L}]+").FirstOrDefault(w => w.Length > 0);
        return first is not null && PlaceOrThingRoles.Contains(first);
    }

    private static string? PlaceOf(string? place, IReadOnlyList<string> placeNames)
    {
        if (string.IsNullOrWhiteSpace(place))
            return null;

        var name = Clip(place.Trim(), 80);
        return placeNames.FirstOrDefault(p => StoryCharacters.SameCharacter(p, name)) ?? name;
    }

    private static string? FieldOf(string? field, IReadOnlyList<string> fields)
        => string.IsNullOrWhiteSpace(field) ? null : fields.FirstOrDefault(f => string.Equals(Fold(f), Fold(field), StringComparison.Ordinal));

    private static string? TraitOf(string? trait, IReadOnlyList<string> traits)
        => string.IsNullOrWhiteSpace(trait) ? null : traits.FirstOrDefault(t => string.Equals(Fold(t), Fold(trait), StringComparison.Ordinal));

    private static IReadOnlyList<string>? MergeNames(IReadOnlyList<string>? a, IReadOnlyList<string>? b)
    {
        var names = (a ?? []).Concat(b ?? []).Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return names.Count > 0 ? names : null;
    }

    private static bool Mentioned(CharacterProfile c, string normalizedText)
        => Mentioned(c.Name, normalizedText) || (c.Aliases ?? []).Any(a => Mentioned(a, normalizedText));

    /// <summary>
    /// The name, or its first significant word (« Ilse » for « Ilse Varn », « maître » for « Le Maître
    /// cartographe »), appears in the page as a whole word. A false positive only shows the agent one
    /// sheet more.
    /// </summary>
    private static bool Mentioned(string name, string normalizedText)
    {
        var key = Normalize(StoryCharacters.NameKey(name));
        if (key.Length == 0)
            return false;
        if (WholeWord(key, normalizedText))
            return true;

        var first = key.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(w => w.Length >= 4);
        return first is not null && WholeWord(first, normalizedText);
    }

    private static bool WholeWord(string words, string text)
        => Regex.IsMatch(text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(words)}(?![\p{{L}}\p{{N}}])");

    /// <summary>
    /// Lower case, apostrophes and dashes made plain, quotes and emphasis dropped, spacing collapsed
    /// and French spacing before punctuation removed: « Tu es en retard », dit-il reads as the model
    /// quotes it, "Tu es en retard", dit-il.
    /// </summary>
    private static string Normalize(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        var sb = new StringBuilder(value.Length);
        foreach (var ch in value.ToLowerInvariant())
        {
            var c = ch switch
            {
                '’' or '‘' or 'ʼ' or '`' => '\'',
                '«' or '»' or '“' or '”' or '„' or '"' or '*' or '_' => '\0',
                '—' or '–' or '‑' => '-',
                _ => char.IsWhiteSpace(ch) ? ' ' : ch,
            };
            if (c != '\0')
                sb.Append(c);
        }

        var text = Regex.Replace(sb.ToString(), @"\s+", " ");
        text = Regex.Replace(text, @"\s+([,.;:!?…)])", "$1");
        return Regex.Replace(text, @"\(\s+", "(").Trim();
    }

    /// <summary>A key compared without case or accents (« Volonte » is « volonté »).</summary>
    private static string Fold(string value)
    {
        var decomposed = value.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                sb.Append(ch == '-' || ch == '_' ? ' ' : ch);
        }

        return Regex.Replace(sb.ToString(), @"\s+", " ");
    }

    /// <summary>The most a counter moves in one page.</summary>
    public const int MaxCounterStep = 3;

    /// <summary>
    /// The universe's counters after the page: those of the start of the page, moved by the passages
    /// the counters agent judged, each found in the page (the sum bounded, and never down for a counter
    /// that only goes up). Seen on the test of 30/11/2026: told to write « Soupçons : N » on its last
    /// line, the narrator forgot it on six pages out of ten, and once wrote its secret notes on it.
    /// </summary>
    private static IReadOnlyDictionary<string, int>? CountersAfter(
        RegisterInput input, IReadOnlyList<CounterReading>? readings, List<string> applied, List<string> rejected)
    {
        var counters = input.Counters ?? [];
        if (counters.Count == 0)
            return input.SceneBefore.Counters;

        var values = input.SceneBefore.CounterValues(new StoryDynamics(Counters: counters)).ToDictionary(c => c.Name, c => c.Value);
        foreach (var counter in counters)
        {
            // What the agent said of each counter, even nothing: the live bench of 01/12/2026 kept
            // « Soupçons » at 0 for ten pages, and the trace could not tell a judgement from a silence.
            var reading = (readings ?? []).FirstOrDefault(r => string.Equals(r.Name?.Trim(), counter.Name.Trim(), StringComparison.OrdinalIgnoreCase));
            if (reading is null)
            {
                rejected.Add($"{counter.Name} : l'agent n'en a rien dit, inchangé");
                continue;
            }

            var moments = (reading.Moments ?? []).DistinctBy(m => Normalize(m.Passage ?? string.Empty)).ToList();
            var aimed = NamedInRule(input.Register, counter.Rule).Select(c => c.Name).ToList();
            var answers = AboutAnswers(counter.Rule);
            var total = 0;
            var counted = 0;
            var refused = 0;
            foreach (var moment in moments.Where(m => m.Change != 0))
            {
                if (counter.OnlyUp && moment.Change < 0)
                {
                    rejected.Add($"{counter.Name} {Signed(moment.Change)} rejeté : il ne baisse jamais" + Quoted(moment.Passage));
                    refused++;
                }
                else if (!ProofHolds(moment.Passage, input.PageText))
                {
                    rejected.Add($"{counter.Name} {Signed(moment.Change)} rejeté : passage cité introuvable dans la page" + Quoted(moment.Passage));
                    refused++;
                }
                else if (aimed.Count > 0 && (IndexOf(input.Register, moment.Who ?? string.Empty) is var who && (who < 0 || !aimed.Contains(input.Register[who].Name))))
                {
                    // The live bench of 02/12/2026: a rule about Delorme's lies counted Hélène's and Hugo's.
                    rejected.Add($"{counter.Name} {Signed(moment.Change)} rejeté : la règle vise {string.Join(", ", aimed)}, pas {(string.IsNullOrWhiteSpace(moment.Who) ? "un personnage non nommé" : moment.Who.Trim())}" + Quoted(moment.Passage));
                    refused++;
                }
                else if (answers && !ProofHolds(moment.Question, input.PageText))
                {
                    // The live bench of 02/12/2026: « Soupçons » reached 12 on « Je compte sur vous pour
                    // m'épauler », which answered no question; the rule counts evasive answers.
                    rejected.Add($"{counter.Name} {Signed(moment.Change)} rejeté : la règle porte sur une réponse, et {(string.IsNullOrWhiteSpace(moment.Question) ? "aucune question n'est citée" : "la question citée est introuvable dans la page" + Quoted(moment.Question))}" + Quoted(moment.Passage));
                    refused++;
                }
                else
                {
                    applied.Add($"{counter.Name} {Signed(moment.Change)}{(string.IsNullOrWhiteSpace(moment.Reason) ? string.Empty : $" ({Clip(moment.Reason.Trim(), 60)})")}{Quoted(moment.Passage)}");
                    total += moment.Change;
                    counted++;
                }
            }

            if (counted == 0)
            {
                if (refused == 0)
                    applied.Add(moments.Count == 0
                        ? $"{counter.Name} : inchangé (aucun passage selon l'agent)"
                        : $"{counter.Name} : inchangé ({moments.Count} passage{(moments.Count > 1 ? "s" : string.Empty)} examiné{(moments.Count > 1 ? "s" : string.Empty)}, aucun ne compte)");
                continue;
            }

            var step = Math.Clamp(total, -MaxCounterStep, MaxCounterStep);
            var before = values[counter.Name];
            values[counter.Name] = before + step;
            applied.Add($"{counter.Name} : {before} → {before + step} ({Signed(step)}{(step == total ? string.Empty : $", borné depuis {Signed(total)}")})");
        }

        return values;
    }

    /// <summary>Whether a counter's rule is about answers (« esquive une question de Claire »): each passage then needs its question.</summary>
    public static bool AboutAnswers(string? rule) => Regex.IsMatch(Fold(rule ?? string.Empty), @"\bquestions?\b");

    /// <summary>
    /// The characters a counter's rule names, by their name or another name, word for word (« Maître
    /// Delorme » is Paul Delorme; « Claire » alone is not « Claire Morel »): the rule counts for them only.
    /// </summary>
    public static IReadOnlyList<CharacterProfile> NamedInRule(IReadOnlyList<CharacterProfile> register, string? rule)
    {
        var text = Normalize(rule);
        return text.Length == 0
            ? []
            : [.. register.Where(c => new[] { c.Name }.Concat(c.Aliases ?? []).Any(n => !string.IsNullOrWhiteSpace(n) && WholeWord(Normalize(n), text)))];
    }

    /// <summary>
    /// The passages the scene agent cited that are not in the page: a sign it described another page,
    /// or the one it expected. Seen on the live bench of 01/12/2026 (page 4): Claire at the reception
    /// with Inès, recorded twice as « bureau, Delorme et Hugo », backed by « Delorme consulte sa
    /// montre » and « Claire reste assise dans le fauteuil », in no page. Only the place's passage:
    /// the next run's time passages quoted the scene line (« lundi 16 novembre 2026, 9 h 30 ») or the
    /// instructions, and the one-hour bound already guards the clock.
    /// </summary>
    public static IReadOnlyList<string> InventedPassages(SceneUpdate scene, string pageText)
        => string.IsNullOrWhiteSpace(scene.PlaceProof) || ProofHolds(scene.PlaceProof, pageText) ? [] : [scene.PlaceProof.Trim()];

    // A voice that comes from elsewhere.
    private const string RemoteVoice = "téléphone|interphone|combiné|à travers la porte|derrière la porte";

    // Someone leaves, or « je » goes elsewhere: who spoke before it was in another scene, or is gone
    // (the live bench of 01/12/2026: Hélène spoke and then left; Claire left Hugo for the reception).
    // « Il ne la quitte pas des yeux » and « il sort un dossier du tiroir » are no departure; nor a
    // door closed behind someone (the live bench of 02/12/2026: « Je referme la porte derrière elle »
    // let Hélène in).
    private static readonly Regex Departure = new(
        @"\b(?:quitt(?:e|es|ent|ons|ez)\b(?!\s+(?:pas\s+)?(?:des yeux|du regard))|s'en (?:va|vont)\b|m'en vais\b|(?:s'|m')enfui(?:t|s|ent)\b|(?:s'|m')éloign(?:e|ent)\b|repart(?:ent|s)?\b|(?:il|elle|ils|elles|je) (?:part|partent|pars)\b|(?:sort|sortent|sors) (?:du|de la|de l')(?!\s*(?:poche|sac|tiroir|serviette|mallette))|(?:se|me) dirig\p{L}* vers la porte|franchi\p{L}* la porte)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // What a character does when they are in the scene: an incise (« dit Delorme ») or a gesture
    // (« Hugo se raidit », « Delorme hoche la tête »).
    private const string SpeechVerbs =
        "dit|répond|répondit|demande|murmure|ajoute|lance|coupe|reprend|souffle|répète|poursuit|insiste|explique|déclare|corrige|chuchote|s'exclame|soupire|ironise|tranche|conclut";

    private const string GestureVerbs =
        @"se \p{L}+|s'\p{L}+|hoche|sourit|fronce|pose|ouvre|referme|ferme|entre|tend|lève|baisse|croise|fixe|toussote|hésite|acquiesce|serre|recule|avance";

    /// <summary>
    /// The scene guard: the characters who speak or act in the page (« dit Delorme », « Hugo se
    /// raidit ») but are not in the agent's present list — a sign the scene was misread. Seen on the
    /// live bench of 01/12/2026: an office talk with Delorme and Hugo recorded as « accueil, Claire
    /// et Inès », and a night scene at the office as « appartement, Claire et Hélène ». A sentence
    /// heard on a phone, an intercom or through a door does not count; the played character neither;
    /// and only what follows the page's last departure counts (« Hélène prend son manteau et s'enfuit »).
    /// In a page with a phone or an intercom, someone whose place is another one is heard, not there
    /// (the live bench of 02/12/2026: Inès answered the intercom, which the page named only later).
    /// </summary>
    /// <param name="place">The place the scene agent gave for the end of the page.</param>
    public static IReadOnlyList<string> SpeakersLeftOut(
        IReadOnlyList<CharacterProfile> register, string pageText, IReadOnlyList<string>? present, string? played, string? place = null)
    {
        var remote = Regex.IsMatch(pageText, RemoteVoice, RegexOptions.IgnoreCase);
        var listed = (present ?? []).Select(n => IndexOf(register, n)).Where(i => i >= 0).Select(i => register[i].Name).ToHashSet(StringComparer.Ordinal);
        var all = Regex.Split(pageText, @"(?<=[.!?…»])\s+");
        var sentences = all.Skip(Array.FindLastIndex(all, Departure.IsMatch) + 1)
            .Where(s => !Regex.IsMatch(s, RemoteVoice, RegexOptions.IgnoreCase))
            .ToList();
        var leftOut = new List<string>();
        foreach (var c in register.Where(c => !listed.Contains(c.Name) && !IsPlayed(c, played)))
        {
            if (remote && !string.IsNullOrWhiteSpace(place) && !string.IsNullOrWhiteSpace(c.Place)
                && !string.Equals(c.Place.Trim(), place.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var forms = new[] { c.Name }.Concat(c.Aliases ?? [])
                .Where(f => !string.IsNullOrWhiteSpace(f) && f.Trim().Length >= 3)
                .Select(f => Regex.Escape(f.Trim()))
                .ToList();
            if (forms.Count == 0)
                continue;

            var name = $"(?:{string.Join('|', forms)})";
            // « La voix d'Inès s'élève » is her voice, often through the intercom, not her presence. A
            // name in any case: « maman » is « Maman se tient sur le palier » (the same bench).
            var acts = new Regex($@"\b(?:{SpeechVerbs})(?:-t-(?:il|elle))?\s+{name}\b|(?<!voix d'|voix de )\b{name}\s+(?:{SpeechVerbs}|{GestureVerbs})\b", RegexOptions.IgnoreCase);
            if (sentences.Any(acts.IsMatch))
                leftOut.Add(c.Name);
        }

        return leftOut;
    }

    /// <summary>The cited passage, for the Expert trace: «  — cité : « … » ».</summary>
    private static string Quoted(string? proof)
        => string.IsNullOrWhiteSpace(proof) ? " (aucun passage cité)" : $" — cité : « {Clip(proof.Trim(), 90)} »";

    private static string Signed(int value) => value > 0 ? $"+{value}" : value.ToString(CultureInfo.InvariantCulture);

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max].TrimEnd();
}

/// <summary>A correction made by hand under the page (lot 6).</summary>
/// <param name="Evolution">The new evolution, or null to leave it.</param>
/// <param name="Appearance">Appearance fields to set; an empty value clears one.</param>
/// <param name="Personality">Scores to set; null clears one.</param>
public sealed record CharacterCorrection(
    string? Evolution,
    IReadOnlyDictionary<string, string>? Appearance,
    IReadOnlyDictionary<string, int?>? Personality);

/// <summary>What <see cref="CharacterRegister.Apply"/> needs besides the agent's report.</summary>
/// <param name="Register">The register at the start of the page.</param>
/// <param name="SceneBefore">The scene at the start of the page.</param>
/// <param name="Settings">How the universe tells time.</param>
/// <param name="PageIndex">The page just written.</param>
/// <param name="PageText">Its text, against which every proof is checked.</param>
/// <param name="PersonalityTraits">The universe's traits.</param>
/// <param name="AppearanceFields">The universe's appearance fields.</param>
/// <param name="PlaceNames">The universe's places.</param>
/// <param name="PlayedCharacter">The character the player plays, if any (lot 4).</param>
public sealed record RegisterInput(
    IReadOnlyList<CharacterProfile> Register,
    SceneState SceneBefore,
    SceneSettings Settings,
    int PageIndex,
    string PageText,
    IReadOnlyList<string> PersonalityTraits,
    IReadOnlyList<string> AppearanceFields,
    IReadOnlyList<string> PlaceNames,
    string? PlayedCharacter = null,
    IReadOnlyList<StoryCounter>? Counters = null);

/// <summary>The register and scene after a page, and what was applied or rejected (Expert trace).</summary>
public sealed record RegisterOutcome(
    IReadOnlyList<CharacterProfile> Register,
    SceneState Scene,
    IReadOnlyList<string> Applied,
    IReadOnlyList<string> Rejected)
{
    /// <summary>The Expert trace: the scene, then each change applied and each one rejected.</summary>
    public string Describe(SceneSettings settings, StoryDynamics? dynamics = null)
    {
        var sb = new StringBuilder();
        sb.Append("Scène : ").Append(CharacterRegister.DescribeScene(settings, this.Scene, dynamics) ?? "inconnue");
        if (this.Applied.Count == 0 && this.Rejected.Count == 0)
            sb.Append("\nAucun changement pour les personnages.");
        foreach (var line in this.Applied)
            sb.Append("\n✓ ").Append(line);
        foreach (var line in this.Rejected)
            sb.Append("\n✗ ").Append(line);
        return sb.ToString();
    }
}
