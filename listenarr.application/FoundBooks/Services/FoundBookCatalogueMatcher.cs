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

        /// <summary>How many recordings of one title are read to tell them apart. Each is a catalogue lookup.</summary>
        private const int EditionsRead = 4;

        /// <summary>
        /// The regional catalogues asked, the configured one first.
        ///
        /// <para>
        /// A region lists the editions sold there and no others. This library is full of
        /// British recordings bought or ripped before the American ones replaced them: on
        /// 2026-12-10, 76 of 79 rows whose narrator disagreed with their match were read by
        /// someone else entirely, and "Second Son" read by Kerry Shale - the file on disk -
        /// was in the UK catalogue under an ASIN the US one answers nothing for.
        /// </para>
        /// </summary>
        public static IReadOnlyList<string> Regions(string? configured) =>
            new[] { configured, "us", "uk" }
                .Where(region => !string.IsNullOrWhiteSpace(region))
                .Select(region => region!.Trim().ToLowerInvariant())
                .Distinct(StringComparer.Ordinal)
                .ToList();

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

            // The next region is asked only when this one has left the question open: no
            // sure match, or a sure one read by somebody other than the narrator heard.
            // A book confirmed at home is not also looked for abroad.
            FoundBookCatalogueMatch? best = null;
            foreach (var region in Regions(settings.DefaultSearchRegion))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var match = await MatchInAsync(row, sources, region, cancellationToken);
                if (match == null)
                {
                    continue;
                }

                match = match with { Region = region };
                var readByTheNarratorHeard = ReadByTheNarratorHeard(match.Metadata.Narrators, row.HeardNarrator);
                if (match.HighConfidence && readByTheNarratorHeard != false)
                {
                    return match;
                }

                best = Better(best, match, row.HeardNarrator);
            }

            return best;
        }

        /// <summary>
        /// Whether an edition is read by the narrator the recording credits: true, false,
        /// or null when either side names nobody. Names are compared by sound, since one
        /// of them was written down by the transcriber.
        /// </summary>
        internal static bool? ReadByTheNarratorHeard(IReadOnlyList<string>? narrators, string? heardNarrator)
        {
            var heard = HeardNames(heardNarrator);
            if (heard.Count == 0 || narrators is not { Count: > 0 })
            {
                return null;
            }

            return heard.Any(name => SpokenNameSimilarity.IsAnyOf(name, narrators));
        }

        internal static List<string> HeardNames(string? heardNarrator) =>
            string.IsNullOrWhiteSpace(heardNarrator)
                ? []
                : [.. heardNarrator.Split([" and ", ",", "&", ";"], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(name => name.Length > 2)];

        /// <summary>A sure match over a guess; between two of a kind, the one read by the narrator heard, else the first found.</summary>
        private static FoundBookCatalogueMatch Better(FoundBookCatalogueMatch? held, FoundBookCatalogueMatch found, string? heardNarrator)
        {
            if (held == null)
            {
                return found;
            }

            if (held.HighConfidence != found.HighConfidence)
            {
                return held.HighConfidence ? held : found;
            }

            return ReadByTheNarratorHeard(held.Metadata.Narrators, heardNarrator) != true
                && ReadByTheNarratorHeard(found.Metadata.Narrators, heardNarrator) == true
                    ? found
                    : held;
        }

        private async Task<FoundBookCatalogueMatch?> MatchInAsync(
            FoundBook row,
            List<ApiConfiguration> sources,
            string region,
            CancellationToken cancellationToken)
        {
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

            // The tags as they stand, then with what is plainly not the title taken off,
            // then what the recording said. The first answer that agrees on title and
            // author is the match; failing one, the nearest thing the most literal
            // question found, which is what a person is shown to choose from.
            FoundBookCatalogueMatch? nearest = null;
            foreach (var term in FoundBookSearchTerms.For(row.DetectedTitle, row.DetectedAuthor, row.HeardTitle, row.HeardAuthor, row.HeardNarrator))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var match = await MatchByNameAsync(term.Title, term.Author, row, sources, region, cancellationToken);
                if (match == null)
                {
                    continue;
                }

                if (term.FromCredits)
                {
                    match = match with { Reason = match.Reason + " (from the spoken credits)" };
                }

                if (match.HighConfidence)
                {
                    return match;
                }

                nearest ??= match;
            }

            return nearest;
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
        internal static string? ChooseEdition(
            IReadOnlyList<EditionCandidate> editions,
            double fileSeconds,
            string? heardNarrator)
        {
            if (editions.Count < 2 || fileSeconds <= 0)
            {
                return null;
            }

            var heard = string.IsNullOrWhiteSpace(heardNarrator) ? null : new[] { heardNarrator };
            var judged = EditionMatch.Judge(fileSeconds / 60.0, null, editions, heard);
            return judged is { Outcome: EditionMatchOutcome.OtherEdition, Best: { } best } ? best.Id : null;
        }

        /// <summary>
        /// Whether a catalogue entry goes by this title: as a whole, or as the part in
        /// front of its own subtitle, or as the part after a prefix and a colon.
        ///
        /// <para>
        /// The catalogue dresses its titles. The UK one lists the file on disk as "Second
        /// Son: (Jack Reacher Short Story)", "Deep Down (A Jack Reacher short story)" and
        /// "High Heat: (A Jack Reacher Novella)"; the US one has "VanOps: The Lost Power"
        /// and "Agatha Christie: The Lost Plays". Held to the letter, none of those was
        /// the book asked for, and each fell back to being the nearest guess.
        /// </para>
        /// </summary>
        internal static bool IsTitled(string? catalogued, string titleKey)
        {
            if (string.IsNullOrWhiteSpace(catalogued) || titleKey.Length == 0)
            {
                return false;
            }

            if (string.Equals(FoundBookLibraryMatcher.TitleKey(catalogued), titleKey, StringComparison.Ordinal))
            {
                return true;
            }

            var cut = catalogued.IndexOfAny([':', '(']);
            var dash = catalogued.IndexOf(" - ", StringComparison.Ordinal);
            if (dash > 0 && (cut < 0 || dash < cut))
            {
                cut = dash;
            }

            if (cut > 0 && string.Equals(FoundBookLibraryMatcher.TitleKey(catalogued[..cut]), titleKey, StringComparison.Ordinal))
            {
                return true;
            }

            var colon = catalogued.IndexOf(':', StringComparison.Ordinal);
            return colon > 0
                && colon < catalogued.Length - 1
                && string.Equals(FoundBookLibraryMatcher.TitleKey(catalogued[(colon + 1)..]), titleKey, StringComparison.Ordinal);
        }

        public async Task<AudibleBookMetadata?> FetchAsync(string asin, string? region = null, CancellationToken cancellationToken = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(asin);
            var sources = await searchService.GetEnabledMetadataSourcesAsync();
            if (sources.Count == 0)
            {
                return null;
            }

            // The catalogue the match came from first, then the others: a match made
            // before regions were kept does not say where it was found.
            var settings = await configurationService.GetApplicationSettingsAsync();
            foreach (var asked in Regions(region ?? settings.DefaultSearchRegion).Concat(Regions(settings.DefaultSearchRegion)).Distinct(StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (metadata, _) = await metadataCoordinator.FetchMetadataAsync(asin, sources, null, asked);
                if (metadata != null)
                {
                    return metadata;
                }
            }

            return null;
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

            // In plain words, not as "AUTHOR:x TITLE:y". The qualified form wants the
            // title spelled as the catalogue spells it - "Hells Faire" and "Callys War"
            // found nothing, where the plain form found "Hell's Faire" and "Cally's War" at
            // once - and takes up to half a minute to say no. Measured on a dozen rows on
            // 2026-12-09: the plain form found everything the qualified one did. Whether a
            // result is the book is decided below, on its title and author, either way.
            var query = string.IsNullOrWhiteSpace(author) ? title! : $"{author} {title}";
            var results = await searchService.IntelligentSearchAsync(
                query,
                candidateLimit: CandidateLimit,
                returnLimit: CandidateLimit,
                region: region,
                ct: cancellationToken);

            var authorKey = FileUtils.NormalizeComparisonValue(author);
            var editions = results.Where(r =>
                !string.IsNullOrWhiteSpace(r.Asin)
                && IsTitled(r.Title, titleKey)
                && (authorKey.Length == 0
                    || FoundBookLibraryMatcher.AuthorsAgree(FileUtils.NormalizeComparisonValue(r.Author), authorKey)))
                .ToList();
            // A search result lists one author. A book by two is listed under either, so
            // an exact title under another name is read before it is passed over.
            var titled = results.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.Asin) && IsTitled(r.Title, titleKey));
            var candidate = editions.FirstOrDefault() ?? titled ?? results.FirstOrDefault();
            if (candidate == null || string.IsNullOrWhiteSpace(candidate.Asin))
            {
                return null;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var (metadata, metadataSource) = await metadataCoordinator.FetchMetadataAsync(candidate.Asin, sources, null, region);

            // Several entries with this title by this author are several recordings of
            // it. A search result does not say how long each runs - only the full record
            // does - so the first few are read, and the one the files run to is taken.
            if (editions.Count > 1 && row.TotalDurationSeconds > 0)
            {
                var read = new List<(AudibleBookMetadata Metadata, string? Source)>();
                if (metadata != null)
                {
                    read.Add((metadata, metadataSource));
                }

                foreach (var edition in editions.Skip(1).Take(EditionsRead - 1))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var (other, otherSource) = await metadataCoordinator.FetchMetadataAsync(edition.Asin!, sources, null, region);
                    if (other != null)
                    {
                        read.Add((other, otherSource));
                    }
                }

                var chosen = ChooseEdition(
                    [.. read.Select(r => new EditionCandidate(r.Metadata.Asin ?? string.Empty, r.Metadata.Title, r.Metadata.Narrators ?? [], r.Metadata.Publisher, r.Metadata.Runtime))],
                    row.TotalDurationSeconds,
                    row.HeardNarrator);
                if (chosen != null)
                {
                    (metadata, metadataSource) = read.First(r => string.Equals(r.Metadata.Asin, chosen, StringComparison.OrdinalIgnoreCase));
                }
            }

            if (metadata == null)
            {
                return null;
            }

            // A title-only exact match with no author on either side is not beyond doubt:
            // there is more than one "Us".
            var byThisAuthor = editions.Count > 0
                || (ReferenceEquals(candidate, titled)
                    && (metadata.Authors ?? []).Any(name => FoundBookLibraryMatcher.AuthorsAgree(FileUtils.NormalizeComparisonValue(name), authorKey)));
            var high = byThisAuthor && authorKey.Length > 0;
            return new FoundBookCatalogueMatch(
                metadata,
                high,
                high
                    ? $"Title and author agree with {metadata.Asin}."
                    : $"Nearest catalogue result is {metadata.Asin}; not exact.",
                metadata.Source ?? metadataSource);
        }
    }
}
