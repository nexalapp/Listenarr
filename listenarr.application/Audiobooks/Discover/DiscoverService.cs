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
using Listenarr.Application.Search.AbookLink;
using Listenarr.Application.Audiobooks.Suggestions;
using Listenarr.Domain.Audiobooks.Discover;

namespace Listenarr.Application.Audiobooks.Discover
{
    /// <summary>
    /// The two discovery tabs, answered from the cache.
    ///
    /// <para>
    /// A book already on the shelf is not a discovery, so held books are counted and
    /// left out rather than listed; so is anything the user has said no to on the
    /// Suggested page, because an ignored book is ignored wherever it turns up.
    /// </para>
    /// </summary>
    public sealed class DiscoverService(
        IDiscoverRepository discover,
        IAudiobookRepository repository,
        IConfigurationService configuration,
        IDiscoverRefreshService refresh,
        DiscoverSectionCatalogCache sectionCatalog,
        IEnumerable<IDiscoverSourceReader> readers,
        ISuggestionReleaseRepository? releases = null) : IDiscoverService
    {
        public async Task<DiscoverFeed> GetFeedAsync(string source, CancellationToken cancellationToken = default)
        {
            var reader = ReaderFor(source);
            var checks = await ChecksAsync(cancellationToken);
            var settings = await configuration.GetApplicationSettingsAsync();
            var selection = DiscoverSettings.Read(settings.DiscoverSettingsJson, source);
            var unavailable = await reader.UnavailableReasonAsync(cancellationToken);

            if (selection.Sections.Count == 0)
            {
                return new DiscoverFeed(
                    source, [], selection.PagesPerSection, unavailable is null, unavailable, refresh.StatusFor(source));
            }

            var feeds = await BuildSectionsAsync(
                source, selection, await BuildHeldAsync(settings, cancellationToken), checks, cancellationToken);

            return new DiscoverFeed(
                source, feeds, selection.PagesPerSection, unavailable is null, unavailable, refresh.StatusFor(source));
        }

        /// <summary>
        /// How many books each discovery tab is holding, so its button can carry the
        /// figure before anyone opens it.
        ///
        /// <para>
        /// Both sources are counted in one pass because the badges are drawn together
        /// and the expensive part — reading the whole library to know what is already
        /// held — is the same for both. Everything after it is a dictionary lookup per
        /// book.
        /// </para>
        /// </summary>
        public async Task<IReadOnlyList<DiscoverCounts>> GetCountsAsync(
            CancellationToken cancellationToken = default)
        {
            var checks = await ChecksAsync(cancellationToken);
            var settings = await configuration.GetApplicationSettingsAsync();
            HeldBooks? held = null;
            var counts = new List<DiscoverCounts>();

            foreach (var source in DiscoverSources.All)
            {
                var selection = DiscoverSettings.Read(settings.DiscoverSettingsJson, source);
                if (selection.Sections.Count == 0)
                {
                    counts.Add(new DiscoverCounts(source, 0, 0));
                    continue;
                }

                held ??= await BuildHeldAsync(settings, cancellationToken);
                var books = (await BuildSectionsAsync(source, selection, held, checks, cancellationToken))
                    .SelectMany(section => section.Books)
                    .ToList();

                counts.Add(new DiscoverCounts(
                    source,
                    // The same rule the tab filters by: a book is still worth looking at
                    // unless an indexer was asked and had nothing. One that has not been
                    // checked yet counts, because it may still turn out to be there.
                    books.Count(entry => entry.Book.Release is null or { Found: true }),
                    books.Count));
            }

            return counts;
        }

        /// <summary>
        /// What the release check has learned about these books.
        ///
        /// <para>
        /// Discover never read it, so every card on the page said "Checking indexers…"
        /// for ever - including books checked minutes earlier that nothing had. A list
        /// reading as permanently mid-check cannot be told from one that has been asked
        /// and answered, which is the difference between "wait" and "nobody has this".
        /// </para>
        /// </summary>
        private async Task<IReadOnlyDictionary<string, SuggestionRelease>> ChecksAsync(
            CancellationToken cancellationToken) =>
            releases is null
                ? new Dictionary<string, SuggestionRelease>(StringComparer.OrdinalIgnoreCase)
                : await releases.GetAllAsync(cancellationToken);

        /// <summary>
        /// One source's followed sections, each with the books it offers that the library
        /// does not already hold. Shared by the feed and the counts so a badge can never
        /// disagree with the list it sits above.
        /// </summary>
        private async Task<List<DiscoverSectionFeed>> BuildSectionsAsync(
            string source,
            DiscoverSelection selection,
            HeldBooks held,
            IReadOnlyDictionary<string, SuggestionRelease> checks,
            CancellationToken cancellationToken)
        {
            // A source read as one stream has moved each looked-up book under the
            // followed section it belongs in, so they are read back like any other
            // source's. What differs is where the reading progress is kept - against
            // the stream - and what a "page" of a section is.
            var reader = readers.FirstOrDefault(candidate => string.Equals(candidate.Source, source, StringComparison.Ordinal));
            var stream = reader?.Stream;
            var selectedIds = selection.Sections.Select(section => section.Id).ToList();
            var sections = (await discover.GetSectionsAsync(source, cancellationToken))
                .ToDictionary(section => section.SectionId, StringComparer.Ordinal);
            var items = await discover.GetItemsAsync(source, selectedIds, cancellationToken);

            var bySection = items
                .GroupBy(item => item.SectionId, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);

            var feeds = new List<DiscoverSectionFeed>();
            foreach (var selected in selection.Sections)
            {
                sections.TryGetValue(stream?.Id ?? selected.Id, out var state);
                bySection.TryGetValue(selected.Id, out var rows);

                var ordered = Order(source, rows ?? []);
                var books = new List<DiscoverEntry>();
                var heldCount = 0;
                var rank = 0;

                foreach (var item in ordered)
                {
                    rank++;
                    var book = item.Book;
                    if (!held.SpeaksLanguage(book.Language))
                    {
                        continue;
                    }

                    if (held.Contains(book.Asin, book.Isbn, book.Title, book.Authors)
                        || held.CoversSameStory(book.Title, book.Authors, book.Series, book.SeriesNumber))
                    {
                        heldCount++;
                        continue;
                    }

                    if (held.Ignored(book.Asin, book.Title, book.Authors))
                    {
                        continue;
                    }

                    books.Add(new DiscoverEntry(
                        // The chart's own place, not the place in what is left: a book
                        // ranked third stays third when the two above it are on the shelf.
                        source == DiscoverSources.AudibleCharts ? item.Rank : rank,
                        item.PostedAt,
                        // Kept as it was read; the old forum has since moved host.
                        AbookSites.Current(item.SourceUrl),
                        item.SourceNote,
                        item.Enriched,
                        WithRelease(DiscoverMapping.ToSuggestedBook(book), checks)));
                }

                feeds.Add(new DiscoverSectionFeed(
                    selected.Id,
                    stream is null && state?.SectionName is { Length: > 0 } name ? name : selected.Name,
                    // For a stream, how many pages of this section's own books it holds:
                    // the figure the page setting is compared with.
                    stream is null ? state?.PagesFetched ?? 0 : (rows?.Count ?? 0) / Math.Max(1, reader!.BooksAPage),
                    state?.TotalItems,
                    state?.LastFetchedAt,
                    state?.LastError,
                    heldCount,
                    books));
            }

            return feeds;
        }

        /// <summary>
        /// The book with whatever the release check found for it.
        ///
        /// A check that learned nothing is deliberately not reported: an indexer outage
        /// is not evidence that nobody has the book, and the card should go on saying it
        /// is still being looked for. Same rule as the suggestions page, which is where
        /// this came from - the two differed only because Discover never asked.
        /// </summary>
        private static SuggestedBook WithRelease(
            SuggestedBook book,
            IReadOnlyDictionary<string, SuggestionRelease> checks) =>
            book.Asin is { Length: > 0 } asin
            && checks.TryGetValue(asin.Trim(), out var check)
            && check.Status != SuggestionReleaseStatus.Unknown
                ? book with
                {
                    Release = new SuggestedRelease(
                        check.Status == SuggestionReleaseStatus.Found,
                        check.IndexerName,
                        check.ReleaseTitle,
                        check.SizeBytes,
                        check.CheckedAt,
                        check.Preparation != ReleasePreparationState.Unresolvable,
                        check.Preparation == ReleasePreparationState.NeedsMeteredIndex)
                }
                : book;

        public async Task<DiscoverSectionCatalog> GetSectionsAsync(string source, CancellationToken cancellationToken = default)
        {
            var reader = ReaderFor(source);
            var settings = await configuration.GetApplicationSettingsAsync();
            var selection = DiscoverSettings.Read(settings.DiscoverSettingsJson, source);
            var unavailable = await reader.UnavailableReasonAsync(cancellationToken);

            if (unavailable is not null)
            {
                return new DiscoverSectionCatalog(
                    source, [], selection.Sections.Select(s => s.Id).ToList(), selection.PagesPerSection, false, unavailable);
            }

            var options = await sectionCatalog.GetAsync(reader.Source, reader.ListSectionsAsync, cancellationToken);

            // A section that was chosen and has since vanished from the source's index
            // stays in the list, so unselecting it is possible and its books are explained.
            var known = options.Select(option => option.Id).ToHashSet(StringComparer.Ordinal);
            var merged = options
                .Concat(selection.Sections
                    .Where(section => !known.Contains(section.Id))
                    .Select(section => new DiscoverSectionOption(section.Id, section.Name, section.Slug)))
                .ToList();

            return new DiscoverSectionCatalog(
                source,
                merged,
                selection.Sections.Select(section => section.Id).ToList(),
                selection.PagesPerSection,
                true,
                null);
        }

        public async Task<DiscoverSelection> SaveSelectionAsync(
            string source,
            SaveDiscoverSelectionRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            var reader = ReaderFor(source);

            var settings = await configuration.GetApplicationSettingsAsync();
            var current = DiscoverSettings.Read(settings.DiscoverSettingsJson, source);
            var selection = DiscoverSettings.Sanitize(new DiscoverSelection(
                request.Sections ?? current.Sections,
                request.PagesPerSection ?? current.PagesPerSection));

            settings.DiscoverSettingsJson = DiscoverSettings.Write(settings.DiscoverSettingsJson, source, selection);
            await configuration.SaveApplicationSettingsAsync(settings);

            if (reader.Stream is { } stream)
            {
                // Nothing is forgotten: every post was read once and looked up once, and
                // a genre unticked today may be ticked again tomorrow. What changes is
                // where each one stands - under a followed genre, or back under the
                // stream with the rest.
                await discover.ShelveAsync(
                    source,
                    item => reader.StillLists(item)
                        ? reader.Shelve(item.Book, item.Enriched, selection.Sections) ?? stream.Id
                        : null,
                    null,
                    cancellationToken);
                return selection;
            }

            // Books cached for a section nobody follows any more are dead weight, and
            // leaving them would make reselecting it look instantly populated with
            // whatever was true months ago.
            await discover.PruneSectionsAsync(
                source,
                selection.Sections.Select(section => section.Id).ToList(),
                cancellationToken);

            return selection;
        }

        /// <summary>
        /// A chart is ordered by its own ranking; a board by when things were posted,
        /// newest first, since that is the whole point of the tab. A post with no date —
        /// a page we could not read a timestamp on — sorts by the order it was read in.
        /// </summary>
        private static List<DiscoverItem> Order(string source, List<DiscoverItem> items) =>
            source == DiscoverSources.AudibleCharts
                ? items.OrderBy(item => item.Rank).ToList()
                : items
                    .OrderByDescending(item => item.PostedAt ?? DateTime.MinValue)
                    .ThenBy(item => item.Rank)
                    .ToList();

        private async Task<HeldBooks> BuildHeldAsync(ApplicationSettings settings, CancellationToken cancellationToken)
        {
            var languages = LanguageFilter.Parse(LanguageFilter.FromSettings(settings));
            var aliases = AuthorAliases.Parse(settings.AuthorAliasesJson);
            var library = await repository.GetAllAsync();
            cancellationToken.ThrowIfCancellationRequested();
            var memberships = await repository.GetAllSeriesMembershipsGroupedByAudiobookIdAsync(cancellationToken);
            var dismissals = await repository.GetSuggestionDismissalsAsync(cancellationToken);
            var owned = await repository.GetAudiobookIdsWithFilesAsync(cancellationToken);
            return new HeldBooks(
                library, owned, memberships, dismissals.Select(dismissal => dismissal.Key), languages, aliases);
        }

        private IDiscoverSourceReader ReaderFor(string source) =>
            readers.FirstOrDefault(reader => string.Equals(reader.Source, source, StringComparison.Ordinal))
            ?? throw new ArgumentException($"Unknown discovery source '{source}'.", nameof(source));
    }
}
