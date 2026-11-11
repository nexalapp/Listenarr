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

using Listenarr.Application.Audiobooks.AutoGrab;
using Listenarr.Domain.Audiobooks.Discover;
using Listenarr.Application.Audiobooks.Discover;
using Listenarr.Application.Audiobooks.Suggestions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.Library.Suggestions.Workers
{
    /// <summary>
    /// Works through the Suggested page one book at a time, asking the indexers whether
    /// a release of it exists, so the page can show only books that can be had and adding
    /// one can grab it at once.
    ///
    /// Separate from the catalog worker on purpose: that one paces Audible and this one
    /// paces abook.link and the Newznab indexers, and neither should wait on the other.
    /// </summary>
    public class SuggestionReleaseCheckBackgroundService(
        ILogger<SuggestionReleaseCheckBackgroundService> logger,
        ISuggestionReleaseCheckProcessor processor,
        IWorkerCycleRunner cycleRunner) : BackgroundService
    {
        /// <summary>How often the loop wakes to see whether a check is due.</summary>
        private static readonly TimeSpan Tick = TimeSpan.FromSeconds(5);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            logger.LogInformation("SuggestionReleaseCheckBackgroundService started");

            await cycleRunner.RunPeriodicAsync(
                nameof(SuggestionReleaseCheckBackgroundService),
                initialDelay: TimeSpan.FromMinutes(3),
                intervalProvider: () => Tick,
                runCycle: processor.RunCycleAsync,
                stoppingToken,
                // Two thousand books nobody has asked for yet. A monitored book whose download
                // failed and needs another source must not queue behind the lot.
                LanePriority.Exploring);

            logger.LogInformation("SuggestionReleaseCheckBackgroundService stopped");
        }
    }

    /// <summary>One book to ask the indexers about, wherever it came from.</summary>
    /// <param name="Asin">The book being asked about.</param>
    /// <param name="Title">Its title, as the release match and the queue page need it.</param>
    /// <param name="Authors">Its authors, for the same two.</param>
    /// <param name="SeriesNumber">Its place in its series, where it has one.</param>
    /// <param name="RuntimeMinutes">Its runtime, which sizes the candidates it accepts.</param>
    /// <param name="AudiobookId">The library row, when this is a book already wanted.</param>
    /// <param name="SourceKey">
    /// Which followed list this book came from, keyed "kind" or "kind:sectionId" exactly
    /// as auto-grab keys its sources - so the order a person sets in the grab-order modal
    /// can be applied here too. Null for the library's own missing books, which are not a
    /// followed list and are checked first regardless.
    /// </param>
    internal sealed record AvailabilityCheckTarget(
        string Asin,
        string Title,
        IReadOnlyList<string> Authors,
        string? SeriesNumber = null,
        int? RuntimeMinutes = null,
        int? AudiobookId = null,
        string? SourceKey = null);

    /// <param name="Asin">The book being checked.</param>
    /// <param name="Title">Its title, so a page need not look it up.</param>
    /// <param name="SourceKey">The followed list it came from, or null for a library book.</param>
    public sealed record AvailabilityCheckInFlight(string Asin, string Title, string? SourceKey);

    public interface ISuggestionReleaseCheckProcessor
    {
        Task RunCycleAsync(CancellationToken cancellationToken);

        /// <summary>
        /// What is being checked at this moment. Empty between batches.
        ///
        /// Published because "Checking indexers" on a card meant only "no verdict yet",
        /// which covers both the book being asked about right now and the sixteen
        /// hundredth in a queue - two very different things to someone watching.
        /// </summary>
        IReadOnlyList<AvailabilityCheckInFlight> InFlight { get; }

        /// <summary>How many books are queued behind what is in flight.</summary>
        int Queued { get; }
    }

    public class SuggestionReleaseCheckProcessor(
        ILogger<SuggestionReleaseCheckProcessor> logger,
        IServiceScopeFactory serviceScopeFactory,
        IAutoGrabTrigger autoGrab,
        TimeProvider timeProvider) : ISuggestionReleaseCheckProcessor
    {
        /// <summary>
        /// How long a book nothing held is left before asking again, when the setting is
        /// missing or nonsense. A day is the floor: anything less is a checking loop.
        /// </summary>
        internal static readonly TimeSpan DefaultNotFoundRecheck = TimeSpan.FromDays(7);
        internal static readonly TimeSpan MinimumNotFoundRecheck = TimeSpan.FromDays(1);

        /// <summary>A found release is confirmed again after this long; posts get pulled.</summary>
        internal static readonly TimeSpan FoundRecheck = TimeSpan.FromDays(30);

        /// <summary>
        /// A check that learned nothing is tried again after this long: an indexer outage
        /// is usually over in hours, and until it is there is no point asking again every
        /// cycle - nor waiting a week, which is the answer for a book nobody holds.
        /// </summary>
        internal static readonly TimeSpan UnknownRecheck = TimeSpan.FromHours(6);

        /// <summary>
        /// How long the list of books still to check is trusted. Building it reads the
        /// whole library and every cached catalog, which is too much to do per check.
        /// </summary>
        private static readonly TimeSpan WorkListLifetime = TimeSpan.FromMinutes(10);

        private readonly Queue<AvailabilityCheckTarget> _work = new();
        private DateTime? _workBuiltAt;
        private DateTime? _lastCheckAt;
        private volatile IReadOnlyList<AvailabilityCheckTarget> _inFlight = [];

        /// <summary>How many books are still queued behind what is in flight.</summary>
        public int Queued => _work.Count;

        public async Task RunCycleAsync(CancellationToken cancellationToken)
        {
            using var scope = serviceScopeFactory.CreateScope();
            var settings = await scope.ServiceProvider
                .GetRequiredService<IConfigurationService>()
                .GetApplicationSettingsAsync();
            var interval = settings.SuggestionReleaseCheckIntervalSeconds;
            if (interval < 0)
            {
                return;
            }

            var now = timeProvider.GetUtcNow().UtcDateTime;
            if (interval > 0
                && _lastCheckAt.HasValue
                && now - _lastCheckAt.Value < TimeSpan.FromSeconds(interval))
            {
                return;
            }

            var notFoundRecheck = NotFoundRecheckFrom(settings.UnobtainableRecheckDays);

            if (_work.Count == 0 || _workBuiltAt is null || now - _workBuiltAt.Value > WorkListLifetime)
            {
                var snapshot = await scope.ServiceProvider
                    .GetRequiredService<ISuggestionService>()
                    .GetAsync(cancellationToken);
                // The snapshot does not report a check that learned nothing, so the stored
                // checks are read directly to pace those apart from the books nobody holds.
                var checks = await scope.ServiceProvider
                    .GetRequiredService<ISuggestionReleaseRepository>()
                    .GetAllAsync(cancellationToken);
                var library = await scope.ServiceProvider
                    .GetRequiredService<ILibraryListService>()
                    .GetAllAsync();
                var discover = scope.ServiceProvider.GetRequiredService<IDiscoverService>();
                var discovered = new List<(SuggestedBook Book, string SourceKey)>();
                foreach (var source in new[] { DiscoverSources.AudibleCharts, DiscoverSources.AbookLink })
                {
                    // The section is kept, not flattened away: it is what ties a
                    // discovered book to the followed list the grab order names.
                    var kind = source == DiscoverSources.AudibleCharts
                        ? AutoGrabSources.Discover
                        : AutoGrabSources.AbookLink;
                    var feed = await discover.GetFeedAsync(source, cancellationToken);
                    discovered.AddRange(feed.Sections.SelectMany(section =>
                        section.Books.Select(entry =>
                            (entry.Book, SourceKey: $"{kind}:{section.SectionId}"))));
                }

                _work.Clear();
                // The library's own missing books lead: there are far fewer of them than
                // there are suggestions, and their answer decides whether a book stands in
                // the Wanted list or sits in the collapsed group beneath it.
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                // Everything after them is checked in the order the grab-order modal sets.
                // That order was always meant to govern this queue as well as auto-grab's;
                // it governed only auto-grab's, so a person who put a board first saw it
                // checked whenever this list happened to reach it. A list not named keeps
                // its place behind the ones that are.
                var order = AutoGrabSettingsJson.Read(settings.AutoGrabSettingsJson).Sources
                    .Select((source, index) => (Key: KeyOf(source), Index: index))
                    .ToDictionary(pair => pair.Key, pair => pair.Index, StringComparer.OrdinalIgnoreCase);
                // Discover and Newly posted come last. They are the longest lists and the
                // least urgent - nobody is waiting on a chart entry the way they wait on a
                // gap in a series they have started - but they were in no list at all, so
                // a book that appeared only there was never asked about and sat on
                // "Checking indexers" for as long as it was offered. Measured 2026-11-03:
                // 2,444 of 2,633 discovered books had never been checked.
                var followed = Due(snapshot, checks, now, notFoundRecheck)
                    .Concat(DueInDiscover(discovered, checks, now, notFoundRecheck))
                    .OrderBy(target => Rank(target.SourceKey, order));

                foreach (var target in DueInLibrary(library, checks, now, notFoundRecheck)
                    .Concat(followed))
                {
                    if (seen.Add(target.Asin))
                    {
                        _work.Enqueue(target);
                    }
                }

                _workBuiltAt = now;
            }

            // As many as the ceiling allows, together. Each one waits on the lanes and
            // budgets it actually needs - two abook.link reads, four indexer queries, a
            // thank allowance, a token - so a book resolving on NZBgeek is never held up
            // by a spent thank budget. The ceiling bounds how many may be queued against
            // those limits at once; it is not a rate.
            var batch = new List<AvailabilityCheckTarget>();
            var ceiling = ConcurrencyFrom(settings);
            while (batch.Count < ceiling && _work.TryDequeue(out var queued))
            {
                batch.Add(queued);
            }

            if (batch.Count == 0)
            {
                return;
            }

            _lastCheckAt = now;
            _inFlight = batch;
            try
            {
                await Task.WhenAll(batch.Select(target =>
                    CheckOneAsync(target, settings.PrepareReleasesEnabled, cancellationToken)));
            }
            finally
            {
                _inFlight = [];
            }
        }

        /// <summary>How many checks may be in flight, clamped; one is still a valid choice.</summary>
        internal static int ConcurrencyFrom(ApplicationSettings? settings) =>
            Math.Clamp(settings?.SuggestionReleaseCheckConcurrency ?? 4, 1, 16);

        /// <summary>What is being checked right now, for the page that shows the queue.</summary>
        public IReadOnlyList<AvailabilityCheckInFlight> InFlight =>
            [.. _inFlight.Select(target =>
                new AvailabilityCheckInFlight(target.Asin, target.Title, target.SourceKey))];

        /// <summary>
        /// Asks whether this book can be had, and finishes answering before moving on.
        ///
        /// <para>
        /// The check used to stop at "a post exists", which is not the question. A post
        /// exists for thousands of books whose articles have expired, and the only way to
        /// know is to resolve the NZB - so the verdict was recorded half-made and a second
        /// worker finished it later, one book every forty-five seconds. Against a check
        /// rate of about five hundred an hour that backlog could only grow: measured
        /// 2026-11-10, 15,724 books sat found-but-unresolved, eight days of preparation
        /// behind the queue feeding it. Resolving here costs the same requests at the same
        /// budgets and leaves one answer instead of half of two.
        /// </para>
        /// </summary>
        private async Task CheckOneAsync(
            AvailabilityCheckTarget next,
            bool mayPrepare,
            CancellationToken cancellationToken)
        {
            using var scope = serviceScopeFactory.CreateScope();
            try
            {
                var release = await scope.ServiceProvider
                    .GetRequiredService<ISuggestionReleaseService>()
                    .CheckAsync(
                        next.Asin, next.Title, next.Authors, cancellationToken,
                        next.SeriesNumber, next.RuntimeMinutes, next.AudiobookId);
                logger.LogDebug(
                    "Release availability check for '{Title}' ({Asin}): {Status} {Detail}",
                    next.Title, next.Asin, release.Status, release.Detail);

                if (release.Status != SuggestionReleaseStatus.Found)
                {
                    return;
                }

                // Not resolving leaves the book exactly where the split used to leave it:
                // found, unresolved, and waiting on the standalone worker. That is the
                // right answer when an operator has switched preparation off, and the
                // wrong one to arrive at by accident, so it is read from the setting and
                // from nothing else.
                var prepared = mayPrepare
                    ? await scope.ServiceProvider
                        .GetRequiredService<IReleasePreparationService>()
                        .PrepareAsync(next.Asin, cancellationToken)
                    : ReleasePreparationState.NotPrepared;

                if (mayPrepare)
                {
                    logger.LogDebug(
                        "Resolved '{Title}' ({Asin}) on the same pass: {State}",
                        next.Title, next.Asin, prepared);
                }

                // Auto-grab is woken for a book it can actually send.
                //
                // It used to be woken on Found, which is how the backfill came to report
                // fifteen skipped and nothing sent, cycle after cycle: the event it was
                // told about was not the event it acts on. Ready is. With preparation
                // switched off there is no Ready to wait for, and Found is the best that
                // will ever be known, so that is the signal instead.
                if (prepared == ReleasePreparationState.Ready || !mayPrepare)
                {
                    autoGrab.RunNow();
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (WorkerExceptionClassifier.IsNonFatal(ex))
            {
                logger.LogWarning(ex, "Release availability check failed for '{Title}' ({Asin})", next.Title, next.Asin);
            }
        }

        /// <summary>
        /// The books to check: series gaps first, because a missing book in a series the
        /// library has started is the likeliest add and there are far fewer of them, then
        /// author catalogs, each in the order the page shows them. Each book once, however
        /// many groups list it.
        /// </summary>
        internal static IEnumerable<AvailabilityCheckTarget> Due(
            SuggestionSnapshot snapshot,
            IReadOnlyDictionary<string, SuggestionRelease> checks,
            DateTime now,
            TimeSpan notFoundRecheck)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return snapshot.Series.SelectMany(group => group.Missing)
                    .Select(book => (Book: book, Key: AutoGrabSources.Series))
                .Concat(snapshot.Authors.SelectMany(group => group.Missing)
                    .Select(book => (Book: book, Key: AutoGrabSources.Authors)))
                .Where(pair => !string.IsNullOrWhiteSpace(pair.Book.Asin) && seen.Add(pair.Book.Asin.Trim()))
                .Where(pair => IsDue(pair.Book.Asin!.Trim(), checks, now, notFoundRecheck))
                .Select(pair => new AvailabilityCheckTarget(
                    pair.Book.Asin!.Trim(), pair.Book.Title, pair.Book.Authors,
                    pair.Book.SeriesNumber, pair.Book.Runtime, SourceKey: pair.Key));
        }

        /// <summary>
        /// The library's own books that are monitored and have no file: the ones whose
        /// answer decides whether they stand in the Wanted list or in the collapsed group
        /// of books nothing holds. A book with no ASIN cannot be asked about by ASIN and
        /// is left to a manual search.
        /// </summary>
        internal static IEnumerable<AvailabilityCheckTarget> DueInLibrary(
            IEnumerable<LibraryAudiobookListItem> library,
            IReadOnlyDictionary<string, SuggestionRelease> checks,
            DateTime now,
            TimeSpan notFoundRecheck)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return library
                .Where(item => item.Wanted || item.Unobtainable)
                .Where(item => !string.IsNullOrWhiteSpace(item.Asin) && seen.Add(item.Asin!.Trim()))
                .Where(item => IsDue(item.Asin!.Trim(), checks, now, notFoundRecheck))
                .Select(item => new AvailabilityCheckTarget(
                    item.Asin!.Trim(),
                    item.Title ?? string.Empty,
                    item.Authors ?? [],
                    item.SeriesNumber,
                    item.Runtime,
                    item.Id));
        }

        /// <summary>
        /// The books the discovery tabs offer. They are asked about on the same terms as
        /// anything else; what kept them out was simply that nothing put them in the
        /// queue.
        /// </summary>
        internal static IEnumerable<AvailabilityCheckTarget> DueInDiscover(
            IEnumerable<(SuggestedBook Book, string SourceKey)> discovered,
            IReadOnlyDictionary<string, SuggestionRelease> checks,
            DateTime now,
            TimeSpan notFoundRecheck)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return discovered
                .Where(pair => !string.IsNullOrWhiteSpace(pair.Book.Asin) && seen.Add(pair.Book.Asin!.Trim()))
                .Where(pair => IsDue(pair.Book.Asin!.Trim(), checks, now, notFoundRecheck))
                .Select(pair => new AvailabilityCheckTarget(
                    pair.Book.Asin!.Trim(), pair.Book.Title, pair.Book.Authors,
                    pair.Book.SeriesNumber, pair.Book.Runtime, SourceKey: pair.SourceKey));
        }

        /// <summary>A followed list's key, as auto-grab and the grab-order modal key it.</summary>
        private static string KeyOf(AutoGrabSource source) =>
            string.IsNullOrWhiteSpace(source.SectionId)
                ? source.Kind
                : $"{source.Kind}:{source.SectionId}";

        /// <summary>
        /// Where a book's list sits in the order. A list the order does not name goes
        /// after every list it does, rather than ahead of them: an unticked board should
        /// not outrank the ones somebody chose.
        /// </summary>
        private static int Rank(string? sourceKey, IReadOnlyDictionary<string, int> order) =>
            sourceKey is not null && order.TryGetValue(sourceKey, out var index)
                ? index
                : int.MaxValue;

        /// <summary>The recheck window for a book nothing held, as the settings ask for it.</summary>
        internal static TimeSpan NotFoundRecheckFrom(int configuredDays)
        {
            if (configuredDays <= 0)
            {
                return DefaultNotFoundRecheck;
            }

            var requested = TimeSpan.FromDays(configuredDays);
            return requested < MinimumNotFoundRecheck ? MinimumNotFoundRecheck : requested;
        }

        /// <summary>
        /// Whether this ASIN is due another check: never checked, or checked long enough
        /// ago for the answer it gave to be worth asking again.
        /// </summary>
        internal static bool IsDue(
            string asin,
            IReadOnlyDictionary<string, SuggestionRelease> checks,
            DateTime now,
            TimeSpan notFoundRecheck)
        {
            if (!checks.TryGetValue(asin, out var check))
            {
                return true;
            }

            var after = check.Status switch
            {
                SuggestionReleaseStatus.Found => FoundRecheck,
                SuggestionReleaseStatus.Unknown => UnknownRecheck,
                _ => notFoundRecheck
            };

            return now - check.CheckedAt > after;
        }
    }
}
