/*
 * Listenarr - Audiobook Management System
 * Copyright (C) 2024-2026 Listenarr Contributors
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU Affero General Public License as published
 * by the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
 * GNU Affero General Public License for more details.
 *
 * You should have received a copy of the GNU Affero General Public License
 * along with this program. If not, see <https://www.gnu.org/licenses/>.
 */
using Listenarr.Domain.Audiobooks.Audit;
using Listenarr.Domain.Common;

namespace Listenarr.Domain.FoundBooks
{
    /// <summary>What comparing one thing about the files with the matched edition established.</summary>
    public enum FoundBookCheckOutcome
    {
        /// <summary>Nothing to compare, or nothing compared yet.</summary>
        Unknown,
        Agrees,
        Disagrees,

        /// <summary>
        /// Some of it agrees and the rest was not there to compare: the recording names
        /// the author and never the title. Not a tick, because a row of four ticks reads
        /// as a book confirmed, and this is the one check that confirms it.
        /// </summary>
        Partly
    }

    /// <summary>One check behind a row's match: what was compared, what came of it, and a sentence for the page.</summary>
    public sealed record FoundBookCheck(string Key, FoundBookCheckOutcome Outcome, string Detail);

    /// <summary>The checks a row's match is judged by, as the API spells them.</summary>
    public static class FoundBookCheckKeys
    {
        /// <summary>What the files' tags and folder call the book.</summary>
        public const string Names = "names";

        /// <summary>How long the files run against the edition's published runtime.</summary>
        public const string Length = "length";

        /// <summary>What the recording says it is, in its own spoken credits.</summary>
        public const string Heard = "heard";

        /// <summary>Who the recording says is reading.</summary>
        public const string Narrator = "narrator";
    }

    /// <summary>Where a row's match stands once every check has had its say.</summary>
    public enum FoundBookStanding
    {
        /// <summary>No edition has been matched to the row.</summary>
        Unmatched,

        /// <summary>Matched, with too little agreeing to lean on.</summary>
        Unconfirmed,

        /// <summary>The names and the length agree; the recording itself has not been heard to say so.</summary>
        Likely,

        /// <summary>The recording names this book.</summary>
        Confirmed,

        /// <summary>The recording names some other book. Nothing else outweighs that.</summary>
        DifferentBook
    }

    /// <summary>The standing as the API spells it.</summary>
    public static class FoundBookStandingNames
    {
        public static string Of(FoundBookStanding standing) => standing switch
        {
            FoundBookStanding.Unconfirmed => "unconfirmed",
            FoundBookStanding.Likely => "likely",
            FoundBookStanding.Confirmed => "confirmed",
            FoundBookStanding.DifferentBook => "different-book",
            _ => "unmatched"
        };
    }

    /// <summary>What the matched edition says the book is.</summary>
    public sealed record FoundBookClaim(
        string? Asin,
        string? Title,
        IReadOnlyList<string> Authors,
        IReadOnlyList<string> Narrators,
        double? RuntimeSeconds);

    /// <summary>What the files say for themselves: their tags and folder, their length, and what was heard in them.</summary>
    public sealed record FoundBookEvidence(
        string? Title,
        string? Author,
        string? Asin,
        double TotalDurationSeconds,
        string? Transcript);

    /// <param name="Confidence">How sure the match is, 0–1, every check counted.</param>
    /// <param name="Standing">The word for it.</param>
    /// <param name="Checks">Each check, in the order the page lists them.</param>
    public sealed record FoundBookIdentityVerdict(
        double Confidence,
        FoundBookStanding Standing,
        IReadOnlyList<FoundBookCheck> Checks);

    /// <summary>
    /// Whether the files on a Found on disk row are the edition they were matched to.
    ///
    /// <para>
    /// Until 2026-12-09 the percentage on a row was worked out in the browser from the
    /// title, the author and how near the runtime sat, and nothing heard in the audio
    /// counted: a one-minute intro file showed "85% confidence" on the strength of its
    /// folder's name. This is the one place that number is now decided, from every check
    /// there is, and the checks are kept beside it so the page can say why.
    /// </para>
    /// <para>
    /// Each agreeing check is evidence of its own, and they are combined as such: the
    /// match is wrong only if every one of them is misleading at once. That is why two
    /// middling signals together outrank either alone, and why the recording naming the
    /// book carries a row most of the way by itself. The strengths below are judgements,
    /// not measurements - what was measured is the order they come in, on this library:
    /// a wrong edition practically never lands within <see cref="EditionMatch.Tolerance"/>
    /// of the runtime, and a folder name is the easiest thing here to get wrong.
    /// </para>
    /// <para>
    /// Two things are not weighed but ruled on. A recording that introduces itself as
    /// another book is another book, whatever the tags say - the audit's own mismatch,
    /// from the same judge, so a book cannot pass here and fail after import. And hearing
    /// nothing is not a strike: plenty of recordings never name themselves, so silence
    /// only leaves the row short of confirmed.
    /// </para>
    /// </summary>
    public static partial class FoundBookIdentityJudge
    {
        /// <summary>The files carry the edition's own ASIN in their tags.</summary>
        public const double AsinStrength = 0.9;

        /// <summary>The title the files go by is the edition's.</summary>
        public const double TitleStrength = 0.35;

        /// <summary>The author the files go by is the edition's.</summary>
        public const double AuthorStrength = 0.3;

        /// <summary>The files run to the edition's published length.</summary>
        public const double LengthStrength = 0.5;

        /// <summary>
        /// How near the files must run to the edition's length to be that recording, not
        /// just that book. Measured on this library, 2026-12-15: of rows whose recording
        /// credits the edition's own narrator, 51 sit within 1% and 54 within 2%; of rows
        /// read by somebody else, none within 1% and 2 within 2% - against 16 within the 8%
        /// the audit uses, which was set to tell an abridgement from the full book, a
        /// different question. Between the two, the length says the book and not which
        /// reading of it.
        /// </summary>
        public const double SameRecordingTolerance = 0.02;

        /// <summary>The recording says the edition's title aloud.</summary>
        public const double HeardTitleStrength = 0.7;

        /// <summary>The recording says the edition's author aloud.</summary>
        public const double HeardAuthorStrength = 0.5;

        /// <summary>The recording credits the edition's narrator.</summary>
        public const double NarratorStrength = 0.4;

        /// <summary>
        /// What a disagreeing length or narrator leaves of the rest: the book may well be
        /// right and the edition wrong, which is still not the match on the row.
        /// </summary>
        public const double OtherEditionFactor = 0.8;

        /// <summary>The most a row is given once its recording has named another book.</summary>
        public const double DifferentBookCeiling = 0.15;

        /// <summary>From here up, unheard, a match is called likely.</summary>
        public const double LikelyFrom = 0.75;

        /// <summary>Every word of a title, as the matcher scores it.</summary>
        private const double WholeTitle = 0.999;

        public static FoundBookIdentityVerdict Judge(
            FoundBookEvidence evidence,
            FoundBookClaim claim,
            IReadOnlyList<AuthorAlias>? aliases = null,
            IReadOnlyList<string>? knownNarrators = null)
        {
            ArgumentNullException.ThrowIfNull(evidence);
            ArgumentNullException.ThrowIfNull(claim);

            var doubt = 1.0;
            var checks = new List<FoundBookCheck>(4);

            checks.Add(Names(evidence, claim, ref doubt));
            var length = Length(evidence, claim, ref doubt);
            checks.Add(length);

            AudioAuditResult? audit = string.IsNullOrWhiteSpace(evidence.Transcript)
                ? null
                // Listened for by its name alone: nobody reads "(2nd Edition)" aloud, and
                // with it in the title "Titan" was only half heard.
                : AudioIdentityMatcher.Judge(evidence.Transcript, ComparableTitle(claim.Title, claim.Authors), claim.Authors, claim.Narrators, aliases, knownNarrators);
            var (heard, titleHeard) = Heard(audit, claim, evidence.Transcript, ref doubt);
            checks.Add(heard);
            var narrator = Narrator(audit, claim, ref doubt);
            checks.Add(narrator);

            var confidence = 1 - doubt;
            if (length.Outcome == FoundBookCheckOutcome.Disagrees)
            {
                confidence *= OtherEditionFactor;
            }

            if (narrator.Outcome == FoundBookCheckOutcome.Disagrees)
            {
                confidence *= OtherEditionFactor;
            }

            // The recording naming another book rules; naming another title by the same
            // author only counts against the edition, because a collection announces its
            // first piece and an omnibus its first novel.
            var differentBook = audit?.Verdict == AudioAuditVerdict.Mismatch && heard.Outcome == FoundBookCheckOutcome.Disagrees;
            if (heard.Outcome == FoundBookCheckOutcome.Disagrees && !differentBook)
            {
                confidence *= OtherEditionFactor;
            }

            var standing = differentBook
                ? FoundBookStanding.DifferentBook
                : titleHeard
                    ? FoundBookStanding.Confirmed
                    : confidence >= LikelyFrom ? FoundBookStanding.Likely : FoundBookStanding.Unconfirmed;
            if (differentBook)
            {
                confidence = Math.Min(confidence, DifferentBookCeiling);
            }

            return new FoundBookIdentityVerdict(Math.Round(confidence, 2), standing, checks);
        }

        private static FoundBookCheck Names(FoundBookEvidence evidence, FoundBookClaim claim, ref double doubt)
        {
            if (!string.IsNullOrWhiteSpace(evidence.Asin)
                && string.Equals(evidence.Asin.Trim(), claim.Asin?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                doubt *= 1 - AsinStrength;
                return new(FoundBookCheckKeys.Names, FoundBookCheckOutcome.Agrees, $"The files are tagged with this edition's ASIN, {claim.Asin}.");
            }

            if (string.IsNullOrWhiteSpace(evidence.Title) || string.IsNullOrWhiteSpace(claim.Title))
            {
                return new(FoundBookCheckKeys.Names, FoundBookCheckOutcome.Unknown, "The files and their folder give no title to compare.");
            }

            // Every word of one within the other: "Pyramids" in "DW07 - Pyramids", "The
            // Zero Night" in its own subtitle. Most of the words is not enough - "Ten
            // Little Indians" shares two of three with "Five Little Indians", which was
            // the nearest thing the catalogue had and is another book altogether.
            var titleAgrees = GoesBy(evidence.Title, evidence.Author, claim);
            // "Read by Dick Hill" in the author tag names the reader. It is not an author
            // to hold against the edition's, and saying the files are "by Read by Dick
            // Hill" is not a sentence.
            var authorNamed = !string.IsNullOrWhiteSpace(evidence.Author) && !FoundBookSearchTerms.IsReaderCredit(evidence.Author);
            var authorAgrees = authorNamed && claim.Authors.Any(author => FileUtils.ValuesOverlap(author, evidence.Author));
            if (authorNamed && !authorAgrees && SpokenNameSimilarity.IsAnyOf(evidence.Author, claim.Narrators))
            {
                // The edition's narrator in the author tag, unlabelled: "Kerry Shale" on a
                // Lee Child story he reads. That is the reader again, and not a
                // disagreement about who wrote the book.
                authorNamed = false;
            }

            var called = authorNamed ? $"\"{evidence.Title}\" by {evidence.Author}" : $"\"{evidence.Title}\"";

            if (!titleAgrees)
            {
                return new(FoundBookCheckKeys.Names, FoundBookCheckOutcome.Disagrees, $"The files go by {called}, not \"{claim.Title}\".");
            }

            doubt *= 1 - TitleStrength;
            if (authorNamed && claim.Authors.Count > 0 && !authorAgrees)
            {
                return new(FoundBookCheckKeys.Names, FoundBookCheckOutcome.Disagrees, $"The files go by {called}; the edition is by {Join(claim.Authors)}.");
            }

            if (authorAgrees)
            {
                doubt *= 1 - AuthorStrength;
            }

            return new(FoundBookCheckKeys.Names, FoundBookCheckOutcome.Agrees, $"The files go by {called}.");
        }

        private static FoundBookCheck Length(FoundBookEvidence evidence, FoundBookClaim claim, ref double doubt)
        {
            if (claim.RuntimeSeconds is not > 0)
            {
                return new(FoundBookCheckKeys.Length, FoundBookCheckOutcome.Unknown, "The edition gives no running time to compare.");
            }

            if (evidence.TotalDurationSeconds <= 0)
            {
                return new(FoundBookCheckKeys.Length, FoundBookCheckOutcome.Unknown, "The files' length could not be measured.");
            }

            var runtime = claim.RuntimeSeconds.Value;
            var files = FoundBookCompletenessAnalyzer.Clock(evidence.TotalDurationSeconds);
            var edition = FoundBookCompletenessAnalyzer.Clock(runtime);
            var gap = Math.Abs(evidence.TotalDurationSeconds - runtime) / runtime;
            if (gap <= SameRecordingTolerance)
            {
                doubt *= 1 - LengthStrength;
                return new(FoundBookCheckKeys.Length, FoundBookCheckOutcome.Agrees, $"{files} of audio; the edition runs {edition}.");
            }

            if (gap <= EditionMatch.Tolerance)
            {
                // Close enough to be the book, not close enough to be this recording.
                doubt *= 1 - (LengthStrength / 2);
                return new(
                    FoundBookCheckKeys.Length,
                    FoundBookCheckOutcome.Partly,
                    $"{files} of audio against the edition's {edition}: the book, but perhaps another reading of it.");
            }

            return new(
                FoundBookCheckKeys.Length,
                FoundBookCheckOutcome.Disagrees,
                $"{files} of audio against the edition's {edition}: another edition, or not all of this one.");
        }

        /// <summary>
        /// What the recording says it is.
        ///
        /// <para>
        /// Confirmed means the title was heard, and heard properly: every word of it, or
        /// most of it together with the author. The author alone is every other book
        /// they wrote - "Second Son" matched to the collection it appears in, "Planet of
        /// Exile" to the omnibus, each announcing its own title in its first breath. And
        /// most of a title alone is how "Ten Little Indians", read aloud, confirmed a
        /// match to "Five Little Indians" by somebody else: two words of three, which is
        /// enough for an audit holding a record it has reason to trust and not for a
        /// match the catalogue offered as its nearest guess.
        /// </para>
        /// </summary>
        private static (FoundBookCheck Check, bool TitleHeard) Heard(AudioAuditResult? audit, FoundBookClaim claim, string? transcript, ref double doubt)
        {
            if (audit == null)
            {
                return (new(FoundBookCheckKeys.Heard, FoundBookCheckOutcome.Unknown, "Not listened to yet."), false);
            }

            var authorHeard = audit.AuthorScore >= AudioIdentityMatcher.HeardThreshold
                || SpokenNameSimilarity.IsAnyOf(audit.Credits.Author, claim.Authors);
            // The catalogue dresses its titles and nobody reads the dressing aloud: "Blood
            // Money: Jane Whitefield, Book 5" opens "Blood Money, a Novel, by Thomas Perry".
            // Listened for whole, that was two words of five and "no title was heard" - on a
            // row whose every other check agreed, which then read 93% and not confirmed. So
            // the title also counts as heard when the recording announces it under the name
            // it goes by, or says every word of that name alongside the author.
            var names = TitleNames(claim);
            var announced = !string.IsNullOrWhiteSpace(audit.Credits.Title)
                && names.Any(name => SameWords(name, audit.Credits.Title!));

            // Asked before a mismatch is believed: the audit listened for the whole dressed
            // title, and with the author unheard would call "Blood Money" another book.
            if (audit.Verdict == AudioAuditVerdict.Mismatch && !announced)
            {
                return (new(FoundBookCheckKeys.Heard, FoundBookCheckOutcome.Disagrees, audit.Reason), false);
            }

            var said = authorHeard
                && names.Skip(1).Any(name =>
                    AudioIdentityMatcher.Tokens(name) is { Length: >= 2 } words
                    && AudioIdentityMatcher.Containment(words, AudioIdentityMatcher.Tokens(transcript ?? string.Empty)) >= WholeTitle);
            var titleHeard = audit.TitleScore >= WholeTitle
                || (audit.TitleScore >= AudioIdentityMatcher.HeardThreshold && authorHeard)
                || announced
                || said;
            if (titleHeard)
            {
                doubt *= 1 - HeardTitleStrength;
                if (authorHeard)
                {
                    doubt *= 1 - HeardAuthorStrength;
                }

                return (new(
                    FoundBookCheckKeys.Heard,
                    FoundBookCheckOutcome.Agrees,
                    authorHeard ? "The recording names the title and the author." : "The recording names the title."), true);
            }

            if (authorHeard)
            {
                var another = audit.Credits.Title;
                if (!string.IsNullOrWhiteSpace(another)
                    && !AudioIdentityMatcher.SameTitle(claim.Title, another, WholeTitle)
                    && !AudioIdentityMatcher.SameTitle(another, claim.Title, WholeTitle))
                {
                    return (new(
                        FoundBookCheckKeys.Heard,
                        FoundBookCheckOutcome.Disagrees,
                        $"The recording introduces itself as \"{another}\", by the same author, not as \"{claim.Title}\"."), false);
                }

                doubt *= 1 - HeardAuthorStrength;
                return (new(FoundBookCheckKeys.Heard, FoundBookCheckOutcome.Partly, "The recording names the author, but no title was heard."), false);
            }

            // Somebody else credited, and this book's author not: another writer's book.
            var credited = audit.Credits.Author;
            if (!string.IsNullOrWhiteSpace(credited)
                && claim.Authors.Count > 0
                && audit.AuthorScore < AudioIdentityMatcher.PartlyHeardThreshold
                && !SpokenNameSimilarity.IsAnyOf(credited, claim.Authors))
            {
                return (new(
                    FoundBookCheckKeys.Heard,
                    FoundBookCheckOutcome.Disagrees,
                    $"The recording credits {credited}, not {Join(claim.Authors)}."), false);
            }

            return (new(
                FoundBookCheckKeys.Heard,
                FoundBookCheckOutcome.Unknown,
                audit.TitleScore >= AudioIdentityMatcher.PartlyHeardThreshold
                    ? "Only part of the title was heard, and not the author."
                    : audit.Reason), false);
        }

        private static FoundBookCheck Narrator(AudioAuditResult? audit, FoundBookClaim claim, ref double doubt)
        {
            if (claim.Narrators.Count == 0)
            {
                return new(FoundBookCheckKeys.Narrator, FoundBookCheckOutcome.Unknown, "The edition names no narrator.");
            }

            if (audit == null)
            {
                return new(FoundBookCheckKeys.Narrator, FoundBookCheckOutcome.Unknown, $"The edition is read by {Join(claim.Narrators)}; not listened to yet.");
            }

            if (string.IsNullOrWhiteSpace(audit.Credits.Narrator))
            {
                return new(FoundBookCheckKeys.Narrator, FoundBookCheckOutcome.Unknown, "No narrator was credited aloud.");
            }

            var agrees = audit.NarratorScore >= AudioIdentityMatcher.PartlyHeardThreshold
                || SpokenNameSimilarity.IsAnyOf(audit.Credits.Narrator, claim.Narrators);
            if (agrees)
            {
                doubt *= 1 - NarratorStrength;
                return new(FoundBookCheckKeys.Narrator, FoundBookCheckOutcome.Agrees, $"Read by {audit.Credits.Narrator}, as the edition says.");
            }

            return new(
                FoundBookCheckKeys.Narrator,
                FoundBookCheckOutcome.Disagrees,
                $"Read by {audit.Credits.Narrator}; the edition is read by {Join(claim.Narrators)}.");
        }

        private static string Join(IReadOnlyList<string> names) => names.Count switch
        {
            0 => "nobody named",
            1 => names[0],
            2 => $"{names[0]} and {names[1]}",
            _ => $"{string.Join(", ", names.Take(names.Count - 1))} and {names[^1]}"
        };
    }
}
