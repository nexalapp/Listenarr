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
using Listenarr.Application.Common;
using Listenarr.Application.FoundBooks.Contracts;
using Listenarr.Domain.FoundBooks;
using Microsoft.Extensions.Logging;

namespace Listenarr.Application.FoundBooks.Services
{
    /// <summary>
    /// The automatic identification. A row's tags are asked first; when they give no
    /// match or only a near one, the book's own opening is listened to once and the
    /// spoken credits are asked instead. The best answer is written to the row so the
    /// Found tab shows it on load and the automatic add can act on it.
    /// </summary>
    /// <remarks>
    /// A row is listened to at most once: whisper's answer does not change, and a book
    /// whose credits name nothing useful should not cost a minute of CPU every scan.
    /// A row that already carries a sure match, from a person or an earlier pass, is
    /// left alone.
    /// </remarks>
    public sealed class FoundBookAutoMatchService(
        IFoundBookRepository repository,
        IFoundBookCatalogueMatcher matcher,
        IFoundBookMatchService matches,
        ILogger<FoundBookAutoMatchService> logger,
        FoundBookMatchMemory? memory = null) : IFoundBookAutoMatchService
    {
        private readonly FoundBookMatchMemory _memory = memory ?? new FoundBookMatchMemory();

        /// <summary>
        /// How many rows not yet asked about are put to the catalogue in one pass. This
        /// pass runs inside the scan, and when each question was put in the catalogue's
        /// qualified form a few hundred new rows held the scan for twenty-four minutes.
        /// In plain words a question takes about a second, so sixty is a minute or two;
        /// the rest are asked on later passes, and each row again once it has been heard.
        /// </summary>
        public const int AskedPerPass = 60;

        /// <summary>The confidence written for a match the matcher calls beyond doubt.</summary>
        public const double SureConfidence = 1.0;

        /// <summary>The confidence written for the matcher's nearest-but-not-exact answer.</summary>
        public const double NearConfidence = 0.5;

        /// <summary>
        /// How many matches made before the edition's facts were kept are asked about in
        /// one pass. A few hundred rows were matched that way; asked forty at a time they
        /// are done in a day of hourly scans without a burst at the catalogue.
        /// </summary>
        public const int FactsPerPass = 40;

        public async Task<FoundBookAutoMatchSummary> RunAsync(CancellationToken cancellationToken = default)
        {
            var notes = new List<string>();
            var all = await repository.GetAllAsync(cancellationToken);
            await FillMatchFactsAsync(all, cancellationToken);
            var rows = all
                .Where(Wanting)
                .Where(row => !_memory.AlreadyAsked(row))
                .Take(AskedPerPass)
                .ToList();

            var matched = 0;
            var listened = 0;
            foreach (var row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var (isMatched, didListen) = await IdentifyAsync(row, notes, cancellationToken);
                    if (isMatched)
                    {
                        matched++;
                    }

                    if (didListen)
                    {
                        listened++;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException && WorkerExceptionClassifier.IsNonFatal(ex))
                {
                    notes.Add($"{Describe(row)}: {ex.Message}");
                    logger.LogWarning(ex, "Automatic match failed for found book {Id}", row.Id);
                }
            }

            return new FoundBookAutoMatchSummary(rows.Count, matched, listened, notes);
        }

        /// <summary>
        /// A match chosen before the edition's runtime and narrators were kept has nothing
        /// for the files to be held against. The catalogue is asked once for each; an
        /// answer with no runtime is recorded as such, and no answer at all is asked again.
        /// </summary>
        private async Task FillMatchFactsAsync(IReadOnlyList<FoundBook> rows, CancellationToken cancellationToken)
        {
            var wanting = rows
                .Where(r => r.State is FoundBookState.Pending or FoundBookState.Blocked
                    && !string.IsNullOrWhiteSpace(r.MatchAsin)
                    && r.MatchRuntimeSeconds == null)
                .Take(FactsPerPass)
                .ToList();
            foreach (var row in wanting)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var metadata = await matcher.FetchAsync(row.MatchAsin!, row.MatchRegion, cancellationToken);
                    if (metadata == null)
                    {
                        continue;
                    }

                    await repository.UpdateAsync(row.Id, stored =>
                    {
                        stored.MatchRuntimeSeconds = metadata.Runtime is > 0 ? metadata.Runtime.Value * 60 : 0;
                        stored.MatchNarrators ??= FoundBookIdentityService.JoinNames(metadata.Narrators);
                    }, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException && WorkerExceptionClassifier.IsNonFatal(ex))
                {
                    logger.LogDebug(ex, "Could not read the edition matched to found book {Id}", row.Id);
                }
            }
        }

        public async Task<bool> IdentifyAsync(int id, CancellationToken cancellationToken = default)
        {
            var row = await repository.GetAsync(id, cancellationToken);
            if (row == null || !Wanting(row))
            {
                return false;
            }

            var (matched, _) = await IdentifyAsync(row, [], cancellationToken);
            return matched;
        }

        /// <summary>
        /// A row this pass has something to do for: on offer, new to the library, and
        /// not already carrying a match the matcher called sure.
        ///
        /// <para>
        /// Whether it is all there does not come into it. It did - only rows the scan
        /// called complete were matched - and that left every "unverified" row, which is
        /// most of a watch folder, with no match unless someone opened the page. What a
        /// book is and whether it is whole are separate questions; the automatic add
        /// still asks both before it moves anything.
        /// </para>
        /// </summary>
        /// <remarks>
        /// A match already on the row is looked at again in two cases only: it is this
        /// matcher's own nearest guess, or the recording has since credited a narrator the
        /// matched edition does not have. Otherwise a match somebody chose, or the page
        /// found, is theirs - asking again about those would mean a title-and-author hit
        /// quietly replacing an edition picked on purpose. What may replace what is
        /// decided in <see cref="MayReplace"/>.
        /// </remarks>
        private static bool Wanting(FoundBook row) =>
            row.State == FoundBookState.Pending
            && row.Completeness != FoundBookCompleteness.Corrupt
            && row.LibraryStatus == FoundBookLibraryStatus.New
            && (string.IsNullOrWhiteSpace(row.MatchAsin)
                || row.MatchConfidence == NearConfidence
                || ReadBySomeoneElse(row));

        /// <summary>
        /// Whether an answer from the catalogue may take the place of the match on the row.
        ///
        /// <para>
        /// A row with no match takes any answer. This matcher's own nearest guess gives
        /// way to a sure answer, or to another guess that is read by the narrator heard
        /// when it is not. Anything else on the row - a sure match, the page's, a
        /// person's - gives way only to a sure answer read by the narrator heard: the
        /// recording itself saying which edition it is, which is the one thing a choice
        /// made from a list could not have known. On 2026-12-10 that was the Reacher
        /// stories, matched to a Dick Hill collection while every file said "read by Kerry
        /// Shale", the edition the UK catalogue sells.
        /// </para>
        /// </summary>
        internal static bool MayReplace(FoundBook row, FoundBookCatalogueMatch match)
        {
            if (string.IsNullOrWhiteSpace(row.MatchAsin))
            {
                return true;
            }

            var sameEdition = string.Equals(row.MatchAsin, match.Metadata.Asin, StringComparison.OrdinalIgnoreCase);
            var readByTheNarratorHeard = FoundBookCatalogueMatcher.ReadByTheNarratorHeard(match.Metadata.Narrators, row.HeardNarrator) == true;
            if (row.MatchConfidence == NearConfidence)
            {
                return match.HighConfidence || (!sameEdition && readByTheNarratorHeard && ReadBySomeoneElse(row));
            }

            return match.HighConfidence && !sameEdition && readByTheNarratorHeard;
        }

        /// <summary>
        /// A row whose recording credits a narrator its matched edition does not have.
        /// Title and author may agree and it is still the wrong recording - the usual
        /// reason being that the right one is sold in another region.
        /// </summary>
        private static bool ReadBySomeoneElse(FoundBook row) =>
            FoundBookIdentityService.Checks(row.IdentityChecksJson)
                .Any(check => check.Key == FoundBookCheckKeys.Narrator && check.Outcome == "disagrees");

        private async Task<(bool Matched, bool Listened)> IdentifyAsync(FoundBook row, List<string> notes, CancellationToken cancellationToken)
        {
            // Nothing is listened to here. It was once - a row the tags could not place
            // was heard on the spot - but every row is heard now, by a worker of its own,
            // and listening inside the scan held the scan's gate for the length of it.
            // The matcher reads whatever credits are already on the row, and the listener
            // asks for the row again the moment it has some.
            var match = await matcher.MatchAsync(row, cancellationToken);
            // Asked, whatever came of it. The same tags get the same answer, so the row
            // is not put to the catalogue again until there is something new to ask by.
            _memory.Remember(row);
            const bool listened = false;
            _ = notes;
            if (match == null)
            {
                return (false, listened);
            }

            if (!MayReplace(row, match))
            {
                return (false, listened);
            }

            await matches.SetMatchAsync(row.Id, new FoundBookMatchChoice(
                match.Metadata.Asin,
                match.Metadata.Title,
                FoundBookIdentityService.JoinAuthors(match.Metadata.Authors),
                match.Source ?? match.Metadata.Source,
                match.Metadata.ImageUrl,
                match.HighConfidence ? SureConfidence : NearConfidence,
                match.Metadata.Runtime is > 0 ? match.Metadata.Runtime.Value * 60 : null,
                match.Metadata.Narrators,
                match.Region), cancellationToken);
            logger.LogInformation(
                "Found book {Id} matched to {Asin}: {Reason}",
                row.Id,
                match.Metadata.Asin,
                match.Reason);
            return (true, listened);
        }

        private static string Describe(FoundBook row) =>
            string.IsNullOrWhiteSpace(row.DetectedTitle) ? row.BookFolder : row.DetectedTitle;
    }
}
