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

using Listenarr.Application.Search.Strategies;
using Listenarr.Domain.Audiobooks.Audit;
using Listenarr.Domain.Common;
using Listenarr.Domain.FoundBooks;
using Microsoft.Extensions.Logging;

namespace Listenarr.Application.FoundBooks.Services
{
    /// <summary>An edition that fits the files better than the one matched, and why.</summary>
    public sealed record FoundBookEditionFound(AudibleBookMetadata Metadata, string Region, string Reason);

    public interface IFoundBookEditionFinder
    {
        /// <summary>
        /// The edition of the row's matched book that its files are, when that is not the
        /// one matched and the catalogue has it; otherwise null.
        /// </summary>
        Task<FoundBookEditionFound?> FindAsync(FoundBook row, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Finds the recording a found book's files actually are, among every edition of the
    /// book the catalogue sells.
    ///
    /// <para>
    /// A title and an author name a book; a narrator and a running time name a recording
    /// of it. On 2026-12-15, 316 rows that were the right book were matched to the wrong
    /// recording - 150 whose recording credited somebody other than the edition's narrator,
    /// 166 more than 8% off its length - because the match was made from the title. So
    /// every edition of the title by that author is looked at, in each regional catalogue,
    /// and the one read by the narrator heard and running to the files' length is taken.
    /// </para>
    /// <para>
    /// A search result names its narrator but not its length, so it is the narrator that
    /// narrows the field, and only the editions left are read in full for their running
    /// time. With no narrator heard, the length alone has to decide, and then only an
    /// edition within 2% - one recording - counts, and only when it is the only one.
    /// </para>
    /// </summary>
    public sealed class FoundBookEditionFinder(
        ISearchService searchService,
        MetadataStrategyCoordinator metadataCoordinator,
        IConfigurationService configurationService,
        ILogger<FoundBookEditionFinder> logger) : IFoundBookEditionFinder
    {
        /// <summary>Editions read in full per region. Each is a catalogue lookup of several seconds.</summary>
        public const int EditionsRead = 4;

        public async Task<FoundBookEditionFound?> FindAsync(FoundBook row, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(row);
            var title = MainName(row.MatchTitle);
            var author = FoundBookIdentityService.SplitAuthors(row.MatchAuthor).FirstOrDefault();
            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(author) || row.TotalDurationSeconds <= 0)
            {
                return null;
            }

            var sources = await searchService.GetEnabledMetadataSourcesAsync();
            if (sources.Count == 0)
            {
                return null;
            }

            var heard = FoundBookCatalogueMatcher.HeardNames(row.HeardNarrator);
            var titleKey = FoundBookLibraryMatcher.TitleKey(title);
            var authorKey = FileUtils.NormalizeComparisonValue(author);
            var settings = await configurationService.GetApplicationSettingsAsync();
            var read = new List<(AudibleBookMetadata Metadata, string Region, double Gap, bool Voice)>();
            foreach (var region in FoundBookCatalogueMatcher.Regions(settings.DefaultSearchRegion))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var results = await searchService.IntelligentSearchAsync(
                    $"{author} {title}", candidateLimit: 10, returnLimit: 10, region: region, ct: cancellationToken);
                var editions = results
                    .Where(r => !string.IsNullOrWhiteSpace(r.Asin)
                        && FoundBookCatalogueMatcher.IsTitled(r.Title, titleKey)
                        && FoundBookLibraryMatcher.AuthorsAgree(FileUtils.NormalizeComparisonValue(r.Author), authorKey))
                    .Where(r => heard.Count == 0 || ReadBy(r.Narrator, heard))
                    .GroupBy(r => r.Asin!, StringComparer.OrdinalIgnoreCase)
                    .Select(g => g.First())
                    .Take(EditionsRead)
                    .ToList();
                foreach (var edition in editions)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var (metadata, _) = await metadataCoordinator.FetchMetadataAsync(edition.Asin!, sources, null, region);
                    if (metadata?.Runtime is not > 0)
                    {
                        continue;
                    }

                    var gap = Math.Abs(row.TotalDurationSeconds - (metadata.Runtime.Value * 60.0)) / (metadata.Runtime.Value * 60.0);
                    read.Add((metadata, region, gap, heard.Count > 0));
                }
            }

            var chosen = Choose(read.Select(r => (r.Metadata.Asin ?? string.Empty, r.Gap)).ToList(), heard.Count > 0, CurrentGap(row));
            if (chosen == null || string.Equals(chosen, row.MatchAsin, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var pick = read.First(r => string.Equals(r.Metadata.Asin, chosen, StringComparison.OrdinalIgnoreCase));
            var reason = heard.Count > 0
                ? $"read by {string.Join(" and ", heard)}, as the recording says, and {pick.Gap:P1} from the files' length"
                : $"the only edition within {FoundBookIdentityJudge.SameRecordingTolerance:P0} of the files' length";
            logger.LogInformation("Found book {Id}: edition {Asin} ({Region}) fits the files - {Reason}", row.Id, chosen, pick.Region, reason);
            return new FoundBookEditionFound(pick.Metadata, pick.Region, reason);
        }

        /// <summary>
        /// Which edition to take, given each one's distance from the files' length. With the
        /// narrator heard (every candidate is already read by them) the nearest within 8%
        /// wins, so long as it is nearer than the edition matched now. Without one, only a
        /// lone edition within 2%.
        /// </summary>
        internal static string? Choose(IReadOnlyList<(string Asin, double Gap)> editions, bool narratorHeard, double? currentGap)
        {
            if (narratorHeard)
            {
                var near = editions.Where(e => e.Gap <= EditionMatch.Tolerance).OrderBy(e => e.Gap).FirstOrDefault();
                return near.Asin is { Length: > 0 } && (currentGap is not { } now || near.Gap < now) ? near.Asin : null;
            }

            var one = editions.Where(e => e.Gap <= FoundBookIdentityJudge.SameRecordingTolerance).Select(e => e.Asin).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return one.Count == 1 && (currentGap is not { } current || current > FoundBookIdentityJudge.SameRecordingTolerance) ? one[0] : null;
        }

        private static double? CurrentGap(FoundBook row) =>
            row.MatchRuntimeSeconds is > 0 && row.TotalDurationSeconds > 0
                ? Math.Abs(row.TotalDurationSeconds - row.MatchRuntimeSeconds.Value) / row.MatchRuntimeSeconds.Value
                : null;

        private static bool ReadBy(string? narrators, IReadOnlyList<string> heard) =>
            !string.IsNullOrWhiteSpace(narrators)
            && heard.Any(name => SpokenNameSimilarity.IsAnyOf(name, narrators.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));

        /// <summary>The name a catalogue title goes by: in front of its own subtitle.</summary>
        internal static string? MainName(string? title)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return null;
            }

            var cut = title.IndexOfAny([':', '(']);
            return (cut > 0 ? title[..cut] : title).Trim();
        }
    }
}
