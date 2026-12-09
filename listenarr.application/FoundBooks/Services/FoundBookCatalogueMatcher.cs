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
using Listenarr.Application.FoundBooks.Contracts;
using Listenarr.Application.Search.Strategies;
using Listenarr.Domain.Common;
using Listenarr.Domain.Audiobooks.Audit;
using Listenarr.Domain.FoundBooks;
using Microsoft.Extensions.Logging;

namespace Listenarr.Application.FoundBooks.Services
{
    public sealed class FoundBookCatalogueMatcher(
        ISearchService searchService,
        MetadataStrategyCoordinator metadataCoordinator,
        IConfigurationService configurationService,
        ILogger<FoundBookCatalogueMatcher> logger) : IFoundBookCatalogueMatcher
    {
        private const int CandidateLimit = 10;

        public async Task<FoundBookCatalogueMatch?> MatchAsync(FoundBook row, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(row);
            var sources = await searchService.GetEnabledMetadataSourcesAsync();
            if (sources.Count == 0)
            {
                logger.LogDebug("No metadata sources are enabled; cannot match found book {Id}", row.Id);
                return null;
            }

            var settings = await configurationService.GetApplicationSettingsAsync();
            var region = settings.DefaultSearchRegion;

            if (!string.IsNullOrWhiteSpace(row.DetectedAsin))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (byAsin, byAsinSource) = await metadataCoordinator.FetchMetadataAsync(row.DetectedAsin, sources, null, region);
                if (byAsin != null)
                {
                    return new FoundBookCatalogueMatch(
                        byAsin, true, $"ASIN {row.DetectedAsin} from the files' tags.",
                        byAsin.Source ?? byAsinSource);
                }
            }

            // The tags first; what the narrator said second. A heard title is a fallback
            // because whisper mishears names, but it beats a folder called by a hash.
            var fromTags = await MatchByNameAsync(row.DetectedTitle, row.DetectedAuthor, row, sources, region, cancellationToken);
            if (fromTags is { HighConfidence: true } || string.IsNullOrWhiteSpace(row.HeardTitle))
            {
                return fromTags;
            }

            var fromEar = await MatchByNameAsync(row.HeardTitle, row.HeardAuthor ?? row.DetectedAuthor, row, sources, region, cancellationToken);
            if (fromEar == null)
            {
                return fromTags;
            }

            return fromEar.HighConfidence || fromTags == null
                ? fromEar with { Reason = fromEar.Reason + " (from the spoken credits)" }
                : fromTags;
        }

        /// <summary>
        /// Of several catalogue entries that all agree on title and author, the one the
        /// files are: the edition whose published runtime they run to, and where two run
        /// alike, the one read by the narrator heard. Null when that cannot be said -
        /// nothing near the files' length, a tie the voice does not break, or length and
        /// voice pointing at different editions - and the first is taken as before.
        ///
        /// <para>
        /// A title and an author name a book, not a recording of it. Taking the first
        /// that agreed matched an abridgement to the unabridged entry and one reader's
        /// Earthsea to another's, which the row then showed as a length that disagreed
        /// with its own match. The rule is the audit's (<see cref="EditionMatch"/>), which
        /// refuses far more often than it chooses.
        /// </para>
        /// </summary>
        internal static MetadataSearchResult? ChooseEdition(
            IReadOnlyList<MetadataSearchResult> editions,
            double fileSeconds,
            string? heardNarrator)
        {
            if (editions.Count < 2 || fileSeconds <= 0)
            {
                return null;
            }

            var candidates = editions
                .Where(edition => !string.IsNullOrWhiteSpace(edition.Asin))
                .Select(edition => new EditionCandidate(
                    edition.Asin!,
                    edition.Title,
                    [.. (edition.Narrator ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)],
                    edition.Publisher,
                    edition.Runtime))
                .ToList();
            var heard = string.IsNullOrWhiteSpace(heardNarrator) ? null : new[] { heardNarrator };
            var judged = EditionMatch.Judge(fileSeconds / 60.0, null, candidates, heard);
            return judged is { Outcome: EditionMatchOutcome.OtherEdition, Best: { } best }
                ? editions.First(edition => string.Equals(edition.Asin, best.Id, StringComparison.OrdinalIgnoreCase))
                : null;
        }

        public async Task<AudibleBookMetadata?> FetchAsync(string asin, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(asin);
            var sources = await searchService.GetEnabledMetadataSourcesAsync();
            if (sources.Count == 0)
            {
                return null;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var settings = await configurationService.GetApplicationSettingsAsync();
            var (metadata, _) = await metadataCoordinator.FetchMetadataAsync(asin, sources, null, settings.DefaultSearchRegion);
            return metadata;
        }

        private async Task<FoundBookCatalogueMatch?> MatchByNameAsync(
            string? title,
            string? author,
            FoundBook row,
            List<ApiConfiguration> sources,
            string region,
            CancellationToken cancellationToken)
        {
            var titleKey = FoundBookLibraryMatcher.TitleKey(title);
            if (titleKey.Length == 0)
            {
                return null;
            }

            var query = string.IsNullOrWhiteSpace(author)
                ? $"TITLE:{title}"
                : $"AUTHOR:{author} TITLE:{title}";
            var results = await searchService.IntelligentSearchAsync(
                query,
                candidateLimit: CandidateLimit,
                returnLimit: CandidateLimit,
                region: region,
                ct: cancellationToken);

            var authorKey = FileUtils.NormalizeComparisonValue(author);
            var editions = results.Where(r =>
                string.Equals(FoundBookLibraryMatcher.TitleKey(r.Title), titleKey, StringComparison.Ordinal)
                && (authorKey.Length == 0
                    || FoundBookLibraryMatcher.AuthorsAgree(FileUtils.NormalizeComparisonValue(r.Author), authorKey)))
                .ToList();
            var exact = ChooseEdition(editions, row.TotalDurationSeconds, row.HeardNarrator) ?? editions.FirstOrDefault();
            var candidate = exact ?? results.FirstOrDefault();
            if (candidate == null || string.IsNullOrWhiteSpace(candidate.Asin))
            {
                return null;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var (metadata, metadataSource) = await metadataCoordinator.FetchMetadataAsync(candidate.Asin, sources, null, region);
            if (metadata == null)
            {
                return null;
            }

            // A title-only exact match with no author on either side is not beyond doubt:
            // there is more than one "Us".
            var high = exact != null && authorKey.Length > 0;
            return new FoundBookCatalogueMatch(
                metadata,
                high,
                high
                    ? $"Title and author agree with {candidate.Asin}."
                    : $"Nearest catalogue result is {candidate.Asin}; not exact.",
                metadata.Source ?? metadataSource);
        }
    }
}
