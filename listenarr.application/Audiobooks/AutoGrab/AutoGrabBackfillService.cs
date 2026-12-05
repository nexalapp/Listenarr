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
using Listenarr.Application.Search.Guards;
using Listenarr.Application.Audiobooks.Suggestions;
using Microsoft.Extensions.Logging;

namespace Listenarr.Application.Audiobooks.AutoGrab
{
    /// <param name="Considered">Books wanted with a release already found for them.</param>
    /// <param name="Sent">How many went to the download client.</param>
    /// <param name="Skipped">How many could not be sent, with the reason in the log.</param>
    /// <param name="SentTitles">What went, for the page that asked.</param>
    public sealed record AutoGrabBackfillReport(
        int Considered,
        int Sent,
        int Skipped,
        IReadOnlyList<string> SentTitles);

    public interface IAutoGrabBackfillService
    {
        /// <summary>
        /// Sends the release already found for every monitored book that has no file and
        /// no download, up to <paramref name="limit"/>.
        /// </summary>
        Task<AutoGrabBackfillReport> RunAsync(int limit, CancellationToken cancellationToken = default);

        /// <summary>
        /// Sends the release already found for one library book, with the same guards the
        /// sweep keeps: nothing is sent twice over, and nothing is sent to a book that has
        /// already failed its allowance of automatic grabs today.
        ///
        /// <para>
        /// The queue calls this directly, because a runner holds a book through every step
        /// it needs and sending is the last of them. The sweep above remains for the books
        /// that reach that state by some other route.
        /// </para>
        /// </summary>
        /// <param name="audiobookId"></param>
        /// <param name="cancellationToken"></param>
        /// <param name="releaseKey">
        /// The key the stored answer was filed under, where the caller knows it. A
        /// suggestion for a book with no ASIN is filed under a derived key, so looking it
        /// up by the audiobook's ASIN finds nothing and the send abandons in silence.
        /// </param>
        Task<bool> SendForAsync(
            int audiobookId,
            CancellationToken cancellationToken = default,
            string? releaseKey = null);
    }

    /// <summary>
    /// Catches up the books that were added but never downloaded.
    ///
    /// Adding a book and sending its release are two steps, and for a long while the
    /// second could fail without saying so - the add reported itself a success, the book
    /// sat monitored and empty, and nothing retried it until the six-hourly search came
    /// round. This walks that backlog deliberately.
    ///
    /// It costs the forum nothing it has not already paid: the posts behind these books
    /// have been thanked, so their payload is visible and the resolver reads it without
    /// pressing the button again. A book whose post was never thanked goes through the
    /// thank budget like any other.
    /// </summary>
    public sealed class AutoGrabBackfillService(
        ILibraryListService library,
        IAudiobookRepository audiobooks,
        IDownloadRepository downloads,
        ISuggestionReleaseRepository checks,
        ISuggestionReleaseService releases,
        IConfigurationService configuration,
        TimeProvider time,
        ILogger<AutoGrabBackfillService> logger,
        NzbKingOutage? meteredOutage = null) : IAutoGrabBackfillService
    {
        /// <summary>
        /// A download in any of these is already answering the book, so the book is not
        /// waiting for anything. Wanted does not say this - it is monitored, fileless and
        /// obtainable, all of which stay true while the download runs - so run on a timer
        /// without this the backfill sends every book again on every cycle.
        /// </summary>
        private static readonly DownloadStatus[] AlreadyAnswering =
        {
            DownloadStatus.Queued,
            DownloadStatus.Downloading,
            DownloadStatus.Paused,
            DownloadStatus.Processing,
            DownloadStatus.Completed,
            DownloadStatus.Ready,
            DownloadStatus.ImportPending
        };

        private async Task<bool> HasExhaustedDailyAttemptsAsync(
            int audiobookId, CancellationToken cancellationToken)
        {
            var since = time.GetUtcNow().UtcDateTime.AddDays(-1);
            var recent = await downloads.GetByAudiobookIdAsync(audiobookId, cancellationToken);
            return recent.Count(entry =>
                entry.Status == DownloadStatus.Failed
                && entry.StartedAt >= since) >= DownloadFailurePolicy.MaxAutomaticAttemptsPerDay;
        }

        /// <summary>
        /// One book's check out of a set already in hand. The sweep below pairs every
        /// library book with its check, so it loads the set once rather than querying per
        /// book; SendForAsync wants a single row and asks for that one instead.
        /// </summary>
        /// <summary>
        /// Whether the NZB a prepared release holds is the metered index's own, and so
        /// can only be fetched from it.
        /// </summary>
        private static bool ResolvedByTheMeteredIndex(SuggestionRelease check) =>
            string.Equals(check.ResolvedVia, NzbKingOutage.ResolverName, StringComparison.OrdinalIgnoreCase);

        private static SuggestionRelease? CheckFor(
            IReadOnlyDictionary<string, SuggestionRelease> checks, string asin) =>
            checks.TryGetValue(asin.Trim(), out var check) ? check : null;

        public async Task<bool> SendForAsync(
            int audiobookId,
            CancellationToken cancellationToken = default,
            string? releaseKey = null)
        {
            var audiobook = await audiobooks.GetByIdAsync(audiobookId);
            if (audiobook is null)
            {
                return false;
            }

            // Already being answered: a book with a download in flight does not want a
            // second one, and the queue can reach a book again before the first has landed.
            var inFlight = await downloads.GetActiveAudiobookIdsAsync(AlreadyAnswering);
            if (inFlight.Contains(audiobookId))
            {
                return false;
            }

            // The same two states the sweep refuses. A release the free indexes could not
            // resolve has nothing to send, and asking anyway spends a runner to be told so.
            //
            // By ASIN, not the whole table. This read the entire stored-check set - 26,041
            // rows and growing with every book checked - to pick one row out of it, once
            // per grab and four runners at a time. Nothing else here wants the rest of it.
            // The caller's key first. A book with no ASIN of its own has its answer filed
            // under a derived key, so asking by the audiobook's ASIN found nothing and
            // this returned false without a word: measured 2026-12-01, one download in a
            // day while thousands of Ready releases were offered and dropped here.
            var check = releaseKey is { Length: > 0 } key
                ? await checks.GetAsync(key.Trim(), cancellationToken)
                : null;
            if (check is null && audiobook.Asin is { Length: > 0 } asin)
            {
                check = await checks.GetAsync(asin.Trim(), cancellationToken);
            }
            // Unresolvable is terminal; NeedsMeteredIndex is not. It records that the
            // metered index was never asked, which is a question the setting answers - so
            // skipping it whatever the setting says leaves a book that one request would
            // settle sitting for ever. Measured 2026-11-19: 4,264 books held that verdict,
            // most of them written before the setting was turned on six days earlier, and
            // three checked by hand were on the index all along.
            var settings = await configuration.GetApplicationSettingsAsync();
            var mayAskMetered = settings.PrepareReleasesMayUseMeteredIndexes;
            if (check is null
                || check.Preparation == ReleasePreparationState.Unresolvable
                || (check.Preparation == ReleasePreparationState.NeedsMeteredIndex && !mayAskMetered))
            {
                return false;
            }

            // Ready is the condition, not Found - the same rule the check runner states.
            // A release with no NZB in hand is resolved by the download path, which asks
            // the metered index, and a book sent in that state when the budget is spent
            // throws, is caught, logged with a stack, and tried again next pass. Measured
            // 2026-12-02: 1,513 unprepared releases produced 65,423 of those and 197,967
            // budget denials in a day, for four tokens actually spent, while 7,758 Ready
            // releases with their NZB already in hand waited behind them. Preparation is
            // what moves a Found release on; a grab is not.
            if (check.Preparation != ReleasePreparationState.Ready)
            {
                return false;
            }

            if (await HasExhaustedDailyAttemptsAsync(audiobookId, cancellationToken))
            {
                logger.LogInformation(
                    "Not grabbing '{Title}' again: {Limit} automatic grabs have already failed for it today",
                    audiobook.Title,
                    DownloadFailurePolicy.MaxAutomaticAttemptsPerDay);
                return false;
            }

            return await releases.GrabStoredAsync(
                audiobook, cancellationToken, automatic: true, releaseKey: check.Asin);
        }

        public async Task<AutoGrabBackfillReport> RunAsync(
            int limit, CancellationToken cancellationToken = default)
        {
            var inFlight = (await downloads.GetActiveAudiobookIdsAsync(AlreadyAnswering)).ToHashSet();
            var prepared = await checks.GetAllAsync(cancellationToken);

            // Found does not mean obtainable. A Found verdict says abook.link holds a post
            // for the book; whether the Usenet articles it points at are still carried by
            // any index is a separate question, and for an old post they usually are not.
            // Measured 2026-11-03 over the first two cycles: 29 attempted, one sent, the
            // rest "no index holds this release". Walking the library in order spent every
            // cycle on long-owned series whose posts have aged out.
            //
            // So only the ones an NZB is already in hand for go. This used to let the
            // unprepared through behind them, "in library order", and that sent each
            // one down the download path to be resolved there - which reads the post,
            // presses thank if it is gated, and asks the metered index whatever the
            // setting says, because that path is the one a person's own grab takes.
            // Nothing it learned was written down, so the same fifteen came round every
            // ten minutes. It is how 151 thanks were pressed with preparation switched
            // off, and on 2026-12-05, the first cycle after the forum came back, it is
            // what asked NZBKing three times with the metered index switched off: 757
            // waiting, none sent, fifteen skipped.
            //
            // Ready is the condition, the same one SendForAsync states below.
            // Preparation is what moves a Found release on - under the thank budget,
            // with the metered setting honoured, and with its answer recorded.
            //
            // And only books a release was actually found for. This filtered on the
            // preparation state alone at first, which let through every book whose last
            // check said NotFound - books nobody holds. Measured 2026-11-04: seven cycles
            // in a row reported fifteen skipped and nothing sent, because the front of the
            // queue was Buying Time, Harvest of Stars, Fantastic Beasts and the rest of
            // the unobtainable, each one skipped in silence, while 524 books that did have
            // a release were never reached. A grab needs a release to grab.
            //
            // One kind of Ready release still cannot be sent: one the metered index
            // resolved, whose NZB is fetched from that index. With the index switched
            // off or not answering the fetch is refused, every cycle, ahead of the
            // books that can go.
            var settings = await configuration.GetApplicationSettingsAsync();
            var mayFetchFromMetered = settings.PrepareReleasesMayUseMeteredIndexes
                && meteredOutage?.IsResting(time.GetUtcNow().UtcDateTime) != true;

            var waiting = (await library.GetAllAsync())
                .Where(item => item.Wanted
                    && !string.IsNullOrWhiteSpace(item.Asin)
                    && !inFlight.Contains(item.Id))
                .Select(item => (Item: item, Check: CheckFor(prepared, item.Asin!)))
                .Where(pair => pair.Check is { Status: SuggestionReleaseStatus.Found }
                    && pair.Check.Preparation == ReleasePreparationState.Ready
                    && (mayFetchFromMetered || !ResolvedByTheMeteredIndex(pair.Check)))
                .Select(pair => pair.Item)
                .ToList();

            var sent = new List<string>();
            var skipped = 0;

            foreach (var item in waiting.Take(Math.Max(1, limit)))
            {
                cancellationToken.ThrowIfCancellationRequested();

                var audiobook = await audiobooks.GetByIdAsync(item.Id);
                if (audiobook is null)
                {
                    skipped++;
                    continue;
                }

                // The same cap the failure path keeps. Running on a timer, this is what
                // stops a loop whatever the blocklist makes of a release: Under Fire was
                // grabbed eight times in ninety minutes because its block was recorded
                // from NZBgeek's size and the stored release carries abook.link's, 11%
                // apart. The tolerance is wider now, and this holds whether or not the
                // next disagreement fits inside it.
                if (await HasExhaustedDailyAttemptsAsync(item.Id, cancellationToken))
                {
                    logger.LogInformation(
                        "Not grabbing '{Title}' again: {Limit} automatic grabs have already failed for it today",
                        item.Title,
                        DownloadFailurePolicy.MaxAutomaticAttemptsPerDay);
                    skipped++;
                    continue;
                }

                try
                {
                    if (await releases.GrabStoredAsync(audiobook, cancellationToken, automatic: true))
                    {
                        sent.Add(item.Title ?? item.Asin!);
                    }
                    else
                    {
                        skipped++;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException && ex is not OutOfMemoryException && ex is not StackOverflowException)
                {
                    // One book that will not send is not a reason to abandon the rest.
                    logger.LogWarning(
                        ex, "Backfill could not send '{Title}' ({Asin})", item.Title, item.Asin);
                    skipped++;
                }
            }

            logger.LogInformation(
                "Auto-grab backfill: {Considered} with a release found, {Sent} sent, {Skipped} skipped",
                waiting.Count, sent.Count, skipped);

            return new AutoGrabBackfillReport(waiting.Count, sent.Count, skipped, sent);
        }
    }
}
