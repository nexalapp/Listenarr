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
using Listenarr.Application.Audiobooks.Suggestions;
using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.Library.Suggestions.Workers
{
    public partial class SuggestionReleaseCheckProcessor(
        ILogger<SuggestionReleaseCheckProcessor> logger,
        IServiceScopeFactory serviceScopeFactory,
        IGrabQueuePace pace,
        TimeProvider timeProvider,
        ICheckProgress? progress = null) : ISuggestionReleaseCheckProcessor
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

        /// <summary>
        /// The least time between two builds of the work list. A spent list is a reason
        /// to look for more work, not a reason to read the library twelve times a minute.
        /// </summary>
        private static readonly TimeSpan RebuildFloor = TimeSpan.FromSeconds(30);


        private readonly Queue<AvailabilityCheckTarget> _work = new();

        /// <summary>
        /// A copy of <see cref="_work"/> for readers. The queue itself is touched only by
        /// the cycle, and <see cref="Queue{T}"/> is not safe to enumerate while it is
        /// being dequeued, so the page reads this instead.
        /// </summary>
        private volatile IReadOnlyList<AvailabilityCheckTarget> _upcoming = [];

        /// <summary>What each list will be asked about next, due or not. Built with the work list.</summary>
        private volatile IReadOnlyList<UpcomingBook> _forecast = [];

        /// <summary>
        /// How many each list really holds, before the forecast is capped.
        ///
        /// <para>
        /// Counting the capped list instead reported the cap: every list of more than a
        /// dozen books said "12 waiting", which is the display limit wearing a number's
        /// clothes.
        /// </para>
        /// </summary>
        private volatile IReadOnlyDictionary<string, int> _forecastTotals =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// A ceiling on the whole forecast, not on each list.
        ///
        /// <para>
        /// Capping per list meant a list of three thousand reported twelve, and a page
        /// could never show more than the cap however far it scrolled. The whole thing is
        /// kept instead - four fields a book, so even the full catalogue is a megabyte or
        /// so - and this only stops a pathological catalogue from growing without bound.
        /// </para>
        /// </summary>
        private const int ForecastCeiling = 20000;
        private DateTime? _workBuiltAt;
        private DateTime? _lastCheckAt;
        /// <summary>
        /// What the runners are holding. A dictionary rather than a list because every
        /// runner adds and removes its own entry from whatever thread its work finished
        /// on, and two of them finishing together would lose an entry from a list
        /// rebuilt in place.
        /// </summary>
        private readonly ConcurrentDictionary<string, AvailabilityCheckTarget> _inFlight =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>How many books are still queued behind what is in flight.</summary>
        public int Queued => _work.Count;

        /// <summary>When the last batch was taken, for a page that counts down to the next.</summary>
        public DateTime? LastCheckAt => _lastCheckAt;

        /// <summary>What each list will be asked about next, soonest first.</summary>
        public IReadOnlyList<UpcomingBook> Forecast => _forecast;

        /// <summary>How many each list really holds, keyed by source, before the cap.</summary>
        public IReadOnlyDictionary<string, int> ForecastTotals => _forecastTotals;

        /// <summary>The next books in the order they will be taken.</summary>
        public IReadOnlyList<AvailabilityCheckInFlight> Upcoming =>
            [.. _upcoming.Select(target =>
                new AvailabilityCheckInFlight(target.Asin, target.Title, target.SourceKey))];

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
            // Whether a book waiting on the metered index, or on a thank, is work this
            // queue can do right now.
            var (mayUseMetered, thanksOpen) = await GatesAsync(scope.ServiceProvider, settings, now, cancellationToken);

            // Rebuilt when the list is spent or stale - but not oftener than the floor
            // below. Building it reads the whole library, every cached catalogue and both
            // discovery feeds; with the queue drained and nothing due, the empty-list
            // condition alone had it doing all of that every five seconds.
            if (_workBuiltAt is null
                || now - _workBuiltAt.Value > WorkListLifetime
                || (_work.Count == 0 && now - _workBuiltAt.Value > RebuildFloor))
            {
                await ReopenUnaskedAsync(scope.ServiceProvider, now, cancellationToken);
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
                var (discovered, postedAt, listedAt) = await DiscoveredAsync(scope.ServiceProvider, cancellationToken);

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
                foreach (var target in InGrabOrder(
                    DueInLibrary(library, checks, now, order, notFoundRecheck, mayUseMetered, thanksOpen: thanksOpen),
                    Due(snapshot, checks, now, order, notFoundRecheck, mayUseMetered, thanksOpen: thanksOpen)
                        .Concat(DueInDiscover(
                            discovered, checks, now, order, notFoundRecheck, mayUseMetered,
                            thanksOpen: thanksOpen, postedAt: postedAt, listedAt: listedAt)),
                    order,
                    checks))
                {
                    // A book in two lists is one target, and the list that won it may not
                    // be the one that knows its post.
                    _work.Enqueue(target.ListedAt is null && listedAt.TryGetValue(target.Asin, out var address)
                        ? target with { ListedAt = address }
                        : target);
                }

                _workBuiltAt = now;
                _upcoming = [.. _work];

                // How long the list took to build and how much it found. Four runners can
                // only be busy while there is something to dequeue, so a build that costs
                // more than the queue takes to drain is the whole of the idle time.
                logger.LogInformation(
                    "Check work list rebuilt in {Seconds:F1}s with {Count} book(s)",
                    (timeProvider.GetUtcNow().UtcDateTime - now).TotalSeconds,
                    _work.Count);

                // The same candidates and the same order, with the due filter lifted, so
                // a list can show what it will ask about next rather than only what it
                // happens to be asking about this second. Capped per list: a discover
                // section holds thousands and the page wants the front of the line.
                var byBook = InGrabOrder(
                        DueInLibrary(library, checks, now, order, notFoundRecheck, mayUseMetered, dueOnly: false),
                        Due(snapshot, checks, now, order, notFoundRecheck, mayUseMetered, dueOnly: false)
                            .Concat(DueInDiscover(discovered, checks, now, order, notFoundRecheck, mayUseMetered, dueOnly: false)),
                        order,
                        checks)
                    .Select(target => new UpcomingBook(
                        target.Asin,
                        target.Title,
                        target.SourceKey,
                        DueAtFor(target.Asin, target.SourceKey, checks, order, notFoundRecheck),
                        DateTime.MinValue))
                    .ToList();

                // How fast it is actually going, from the checks themselves, so the
                // projection below is measured rather than hoped for.
                var checksLastHour = checks.Values.Count(check => check.CheckedAt > now.AddHours(-1));
                var projected = WithEta(byBook, order, now, checksLastHour);

                // Ordered by when each will be reached, which is the order the checker
                // serves them in: a book becomes eligible, and among those eligible the
                // grab order decides. Grouping by list afterwards keeps every list's own
                // rows increasing, instead of "due now" repeated down the page.
                var byList = projected
                    .GroupBy(book => book.SourceKey ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                _forecastTotals = byList.ToDictionary(
                    group => group.Key,
                    group => group.Count(),
                    StringComparer.OrdinalIgnoreCase);
                // InGrabOrder already put these in the order the work list takes them -
                // library first, then the lists by rank - and GroupBy keeps the order the
                // keys first appeared in, so the groups are not re-sorted here.
                //
                // Re-sorting them by Rank was wrong: the library's group is keyed on the
                // empty string, which is in no grab order, so it ranked last and the
                // forecast disagreed with the queue about what comes first.
                // The flat order is the projected service order, so a position means
                // "this many books are served before it" and the ETAs increase with it.
                _forecast = [.. projected.Take(ForecastCeiling)];
            }

            // Runners, not batches.
            //
            // This used to take the ceiling's worth of books, run them together and wait
            // for all of them before taking any more - so a check that answered in three
            // seconds left its runner idle until the ninety-second one beside it
            // finished. Watched on the live instance that is what "3 of 4" meant most of
            // the time: not three books' worth of work, but one slow book and two
            // finished ones waiting on it.
            //
            // A runner now takes the next book the moment it is free, which is how a
            // download client's queue behaves and what the page has always claimed to
            // show. Each one still waits on the lanes and budgets it actually needs - two
            // abook.link reads, four indexer queries, a thank allowance, a token - so a
            // book resolving on NZBgeek is never held up by a spent thank budget.
            var ceiling = ConcurrencyFrom(settings);
            var running = new List<Task>(ceiling);

            while (!cancellationToken.IsCancellationRequested)
            {
                // The list goes stale while the runners are still working it.
                //
                // A cycle serves until the queue drains, which against two thousand books
                // is days - so the staleness check at the top of the cycle, which is what
                // picks up newly due books and changed settings, did not run again for as
                // long as that took. Switching the metered index on changed nothing for
                // fifteen minutes and would have changed nothing for days: the books it
                // made eligible could not get into a list nothing was rebuilding.
                //
                // So the cycle ends when its list is stale and hands back to the next one,
                // which rebuilds from what is true now. In flight work is finished first;
                // a runner is never abandoned mid-book.
                var stale = _workBuiltAt is { } built
                    && timeProvider.GetUtcNow().UtcDateTime - built > WorkListLifetime;

                if (!stale)
                {
                    while (running.Count < ceiling && _work.TryDequeue(out var queued))
                    {
                        _lastCheckAt = timeProvider.GetUtcNow().UtcDateTime;
                        running.Add(RunOneAsync(queued, settings.PrepareReleasesEnabled, cancellationToken));
                    }
                }

                _upcoming = [.. _work];

                if (running.Count == 0)
                {
                    logger.LogInformation(
                        "Check cycle ending: queue holds {Queued}, list {Age:F0}s old",
                        _work.Count,
                        _workBuiltAt is { } at
                            ? (timeProvider.GetUtcNow().UtcDateTime - at).TotalSeconds
                            : -1);
                    // Nothing in flight, and either nothing queued or a list too old to
                    // trust. The cycle ends and the next one rebuilds it.
                    return;
                }

                var finished = await Task.WhenAny(running);
                running.Remove(finished);
                // Faults are swallowed inside, but observing the task keeps a surprise
                // from being lost rather than logged.
                await finished;
            }
        }

        /// <summary>
        /// One book, held by a runner from the moment it is taken until every step it
        /// needs is done, so a free runner always means there is nothing left to start.
        /// </summary>
        private async Task RunOneAsync(
            AvailabilityCheckTarget target,
            bool mayPrepare,
            CancellationToken cancellationToken)
        {
            _inFlight[target.Asin] = target;
            try
            {
                await CheckOneAsync(target, mayPrepare, cancellationToken);
            }
            finally
            {
                _inFlight.TryRemove(target.Asin, out _);
                // Whatever the answer was. A check that found nothing held this runner
                // for as long as one that did, and the next book waited for it either
                // way, so it is what the queue's pace is made of.
                pace.Served();
            }
        }

        /// <summary>How many checks may be in flight, clamped; one is still a valid choice.</summary>
        internal static int ConcurrencyFrom(ApplicationSettings? settings) =>
            Math.Clamp(settings?.SuggestionReleaseCheckConcurrency ?? 4, 1, 16);

        /// <summary>What is being checked right now, for the page that shows the queue.</summary>
        public IReadOnlyList<AvailabilityCheckInFlight> InFlight =>
            [.. _inFlight.Values.Select(target =>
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
            progress?.Begin(next.Asin, next.Title, next.SourceKey);
            try
            {
                // A book whose verdict still stands is here for its grab, not to be asked
                // about again: the answer is written down, and six more queries would buy
                // the same one. This is the backlog's route through the queue - 1,941
                // books found and never taken, from when grabbing was a run of its own.
                var release = next.NeedsCheck
                    ? await scope.ServiceProvider
                        .GetRequiredService<ISuggestionReleaseService>()
                        .CheckAsync(
                            next.Asin, next.Title, next.Authors, cancellationToken,
                            next.SeriesNumber, next.RuntimeMinutes, next.AudiobookId, next.ListedAt)
                    : await scope.ServiceProvider
                        .GetRequiredService<ISuggestionReleaseRepository>()
                        .GetAsync(next.Asin, cancellationToken);

                if (release is null)
                {
                    return;
                }

                logger.LogDebug(
                    "Release availability for '{Title}' ({Asin}): {Status} {Detail} (asked: {Asked})",
                    next.Title, next.Asin, release.Status, release.Detail, next.NeedsCheck);

                if (release.Status != SuggestionReleaseStatus.Found)
                {
                    return;
                }

                // Not resolving leaves the book exactly where the split used to leave it:
                // found, unresolved, and waiting on the standalone worker. That is the
                // right answer when an operator has switched preparation off, and the
                // wrong one to arrive at by accident, so it is read from the setting and
                // from nothing else.
                if (mayPrepare)
                {
                    progress?.Step(next.Asin, CheckSteps.Resolving);
                }

                // A release already resolved is not resolved again. Preparing fetches the
                // post and asks the indexes for its articles, which is the whole cost of
                // this step, and the answer is already written down - so repeating it buys
                // nothing and risks losing the book: a second attempt that comes back
                // anything but Ready, because the thank allowance is spent or an index is
                // briefly down, abandons a grab that was ready to go.
                //
                // Measured 2026-11-18: 218 books carried a Ready release and none was sent.
                // All four runners sat in "resolving", re-asking about books whose answer
                // was in hand, and the queue managed one download in twenty minutes.
                var prepared = release.Preparation == ReleasePreparationState.Ready
                    ? ReleasePreparationState.Ready
                    : mayPrepare && !await HeldForAThankAsync(scope.ServiceProvider, release, cancellationToken)
                        ? await scope.ServiceProvider
                            .GetRequiredService<IReleasePreparationService>()
                            .PrepareAsync(next.Asin, cancellationToken, next.PostedAt)
                        : ReleasePreparationState.NotPrepared;

                if (mayPrepare)
                {
                    logger.LogDebug(
                        "Resolved '{Title}' ({Asin}) on the same pass: {State}",
                        next.Title, next.Asin, prepared);
                }

                // And the grab, here, on the same runner, before it is free again.
                //
                // This used to wake a separate worker, which then walked its own list of
                // every candidate from end to end on its own timer. Two queues pacing
                // each other is how a book could be found in seconds and sent hours
                // later, and why nothing on the page could say which book was next. A
                // runner now holds a book until there is nothing left to do to it.
                //
                // Ready is the condition, not Found. Found says abook.link has a post;
                // whether the articles still exist is what resolving answers, and sending
                // on Found alone is how the backfill came to report fifteen skipped and
                // nothing sent, cycle after cycle.
                //
                // With preparation switched off this used to fall back to Found, as the
                // best that would ever be known. Measured 2026-12-04, the one time it was
                // switched off: 787 books added to the library in three hours on nothing
                // but a post existing, 755 of which no index could then supply, and 151
                // thanks pressed to find that out. Off now means nothing is sent that has
                // not been resolved - which is what somebody switching it off wants.
                if (prepared != ReleasePreparationState.Ready)
                {
                    return;
                }

                progress?.Step(next.Asin, CheckSteps.Grabbing);
                await GrabAsync(scope, next, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (WorkerExceptionClassifier.IsNonFatal(ex))
            {
                logger.LogWarning(ex, "Release availability check failed for '{Title}' ({Asin})", next.Title, next.Asin);
            }
            finally
            {
                // In a finally so a cancelled or failed check cannot leave a row on the
                // page for ever, claiming to be working on a book nothing is working on.
                progress?.End(next.Asin);
            }
        }
    }
}
