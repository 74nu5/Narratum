namespace Narratum.Web.Models;

/// <summary>
/// The consistency agent's answer (lot 10): the sentences of the page that contradict what is
/// established, each with its correction. The code checks each one before touching the page.
/// </summary>
/// <param name="Issues">The inconsistencies found; empty when there are none.</param>
/// <param name="DirectiveFollowed">When the author gave a directive: « oui », « en partie » or « non » (audit C15).</param>
/// <param name="DirectiveNote">What the page misses of the directive, in one sentence.</param>
public sealed record ConsistencyReport(
    IReadOnlyList<Inconsistency>? Issues,
    string? DirectiveFollowed = null,
    string? DirectiveNote = null);

/// <summary>An inconsistency in the page.</summary>
/// <param name="Sentence">The faulty sentence, copied word for word from the page.</param>
/// <param name="Contradicts">The fact it contradicts, and where it comes from.</param>
/// <param name="Correction">The same sentence, corrected with as few changes as possible.</param>
public sealed record Inconsistency(string Sentence, string Contradicts, string Correction);

/// <summary>
/// A sentence the consistency agent corrected in a page (decision Q15): shown under the page,
/// and undone by the author if they disagree.
/// </summary>
/// <param name="Original">The sentence the narrator wrote.</param>
/// <param name="Corrected">The sentence now in the page.</param>
/// <param name="Reason">The fact it contradicted.</param>
/// <param name="Undone">True once the author put the original back.</param>
public sealed record PageCorrection(string Original, string Corrected, string Reason, bool Undone = false);
