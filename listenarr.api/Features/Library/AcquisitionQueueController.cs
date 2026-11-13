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
using Listenarr.Infrastructure.Library.Suggestions.Workers;
using Microsoft.AspNetCore.Mvc;

namespace Listenarr.Api.Features.Library
{
    /// <summary>
    /// What the acquisition pipeline is doing, and why it is or is not doing it.
    ///
    /// <para>
    /// The page this serves exists because "Checking indexers…" on a card said only that
    /// no verdict had been recorded - true of the book being asked about this second and
    /// of the sixteen hundredth in the queue alike. Nothing could tell them apart, and
    /// nothing could say that the queue had stopped because an hourly thank allowance was
    /// spent. Both facts existed; neither was anywhere a person could see.
    /// </para>
    /// </summary>
    [ApiController]
    [Route("api/v{version:apiVersion}/autograb/queue")]
    [Tags("AutoGrab")]
    public sealed class AcquisitionQueueController(
        ISuggestionReleaseRepository checks,
        IAbookThankBudget thanks,
        INzbKingTokenBudget tokens,
        ILaneRegistry lanes,
        IConfigurationService configuration,
        IGrabQueuePace pace,
        ISuggestionReleaseCheckProcessor? checker = null,
        ICheckProgress? progress = null) : ControllerBase
    {
        [HttpGet]
        public async Task<ActionResult<object>> Get(CancellationToken cancellationToken)
        {
            var settings = await configuration.GetApplicationSettingsAsync();
            var order = AutoGrabSettingsJson.Read(settings.AutoGrabSettingsJson);

            var thankDecision = await thanks.CheckAsync(cancellationToken);
            var (thanksHour, thanksDay) = await thanks.CountsAsync(cancellationToken);

            var pool = await tokens.GetConfiguredPoolStatusAsync(cancellationToken);
            var live = pool.Where(key => !key.KeyDeleted).ToList();

            var steps = progress?.Snapshot() ?? [];

            var all = await checks.GetAllAsync(cancellationToken);
            var now = DateTime.UtcNow;
            var hour = now.AddHours(-1);
            var checkedLastHour = all.Values.Count(r => r.CheckedAt > hour);
            var foundLastHour = all.Values.Count(r => r.CheckedAt > hour && r.Status == SuggestionReleaseStatus.Found);

            var queue = QueueOf(all);
            var etas = EtasFor(queue, settings, thanksHour);

            return Ok(new
            {
                // Grabbing is what this page is about; checking is how books reach it.
                enabled = AutoGrabSettingsJson.Read(settings.AutoGrabSettingsJson).Enabled,

                // What is being looked at this second, with the step each one is on.
                checking = checker is not null,
                inFlight = (checker?.InFlight ?? []).Select(x =>
                {
                    var step = steps.FirstOrDefault(entry =>
                        string.Equals(entry.Asin, x.Asin, StringComparison.OrdinalIgnoreCase));
                    return new
                    {
                        asin = x.Asin,
                        title = x.Title,
                        sourceKey = x.SourceKey,
                        step = step?.Step ?? CheckSteps.Starting,
                        detail = step?.Detail,
                        startedAt = step?.StartedAt,
                        stepAt = step?.StepAt,
                        indexersAsked = step?.IndexersAsked ?? 0,
                        indexersTotal = step?.IndexersTotal ?? 0
                    };
                }),
                concurrency = Math.Clamp(settings.SuggestionReleaseCheckConcurrency, 1, 16),

                budgets = new
                {
                    abookThanks = new
                    {
                        usedThisHour = thanksHour,
                        usedToday = thanksDay,
                        perHour = ThankCeiling(settings),
                        allowed = thankDecision.Allowed,
                        reason = thankDecision.Reason,
                        nextAllowedAt = thankDecision.NextAllowedAt
                    },
                    nzbKing = new
                    {
                        keys = live.Count,
                        tokens = live.Sum(key => key.EstimatedBalance),
                        perHour = live.Count,
                        nextRefillAt = live.Count == 0
                            ? (DateTime?)null
                            : live.Min(key => key.NextRefillAt)
                    },
                    lanes = (await lanes.SnapshotAsync(cancellationToken)).Select(lane => new
                    {
                        key = lane.Definition.Key,
                        label = lane.Definition.Label,
                        limit = lane.Definition.Limit,
                        running = lane.Running,
                        waiting = lane.Waiting,
                        note = lane.Note
                    })
                },

                // What the pipeline is really managing, which is what the ETAs are
                // projected from rather than from what a run could do in principle.
                rates = new
                {
                    checkedLastHour,
                    foundLastHour,
                    // Books the runners finished in the last hour, which is what the ETAs
                    // below are projected at.
                    servedLastHour = pace.PerHour
                },

                // The queue itself, in the order the runners will take it. Not a list of
                // lists: there is one queue, and a book's place in it is the only thing
                // that says when it will be reached.
                queued = queue.Count,
                queue = queue.Take(QueuePageSize).Select((item, index) => Row(item, index, etas[index])),

                // The queue's own groups, in the order it serves them, so the grab order
                // can be read off the page instead of taken on trust. A group's "from" is
                // where it starts in the one numbering, which is the only way to see that
                // a list placed third really is third - and how far down that is.
                lists = Groups(queue)
            });
        }

        /// <summary>
        /// The queue, as the runners will take it.
        ///
        /// <para>
        /// This is the worker's own list, not a second one built here: what the page
        /// shows and what the runners serve have to be the same thing, or a position on
        /// the page means nothing. Empty when the background loops are off, which is a
        /// real state and not an error.
        /// </para>
        /// </summary>
        private IReadOnlyList<QueuedBook> QueueOf(IReadOnlyDictionary<string, SuggestionRelease> checks)
        {
            var running = (checker?.InFlight ?? [])
                .Select(book => book.Asin)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            return
            [
                .. (checker?.Upcoming ?? [])
                    .Where(book => !running.Contains(book.Asin))
                    .Select(book =>
                    {
                        checks.TryGetValue(book.Asin, out var check);
                        return new QueuedBook(
                            book.Asin,
                            book.Title,
                            book.SourceKey,
                            check?.Status == SuggestionReleaseStatus.Found ? check.ReleaseTitle : null,
                            check?.Status == SuggestionReleaseStatus.Found ? check.IndexerName : null,
                            check?.Status == SuggestionReleaseStatus.Found ? check.SizeBytes : null,
                            NeedsThank(check));
                    })
            ];
        }

        /// <summary>
        /// The queue's groups, in the order the runners reach them.
        ///
        /// <para>
        /// Grouped by walking the queue rather than by sorting it: the order is the work
        /// list's own, so a group is simply a run of books from the same list, and the
        /// first one's position is where that list begins. Sorting here would have
        /// invented a second opinion about the order, which is the bug that put a list
        /// of eighteen books at position seven thousand.
        /// </para>
        /// </summary>
        private static IReadOnlyList<object> Groups(IReadOnlyList<QueuedBook> queue)
        {
            var groups = new List<object>();
            var index = 0;

            while (index < queue.Count)
            {
                var key = queue[index].SourceKey ?? string.Empty;
                var from = index;
                while (index < queue.Count
                    && string.Equals(queue[index].SourceKey ?? string.Empty, key, StringComparison.OrdinalIgnoreCase))
                {
                    index++;
                }

                groups.Add(new
                {
                    key,
                    position = groups.Count + 1,
                    from = from + 1,
                    waiting = index - from
                });
            }

            return groups;
        }

        /// <summary>One book waiting its turn, with whatever is known about it so far.</summary>
        private sealed record QueuedBook(
            string Asin,
            string Title,
            string? SourceKey,
            string? ReleaseTitle,
            string? IndexerName,
            long? SizeBytes,
            bool NeedsThank);

        /// <summary>
        /// Whether this book's turn will cost a thank, as far as anything knows yet. A
        /// book nobody has checked might turn out to need one; it is not assumed to,
        /// because assuming it would hold the whole queue behind an allowance it may
        /// never touch.
        /// </summary>
        private static bool NeedsThank(SuggestionRelease? check) =>
            check is { Status: SuggestionReleaseStatus.Found }
            && string.Equals(
                check.IndexerName, AutoGrabCandidate.AbookLinkIndexerName, StringComparison.OrdinalIgnoreCase);

        /// <summary>One book as the queue shows it: what will be sent, from where, and when.</summary>
        private static object Row(QueuedBook book, int order, DateTime? etaAt) => new
        {
            asin = book.Asin,
            title = book.Title,
            sourceKey = book.SourceKey,
            list = string.IsNullOrEmpty(book.SourceKey) ? "Your library" : book.SourceKey,
            releaseTitle = book.ReleaseTitle,
            indexer = book.IndexerName,
            sizeBytes = book.SizeBytes,
            needsThank = book.NeedsThank,
            position = order + 1,
            etaAt
        };

        /// <summary>
        /// When each book in the queue is expected to be reached, at the pace the runners
        /// are really going and under the allowance a thanked book cannot outrun.
        /// </summary>
        private IReadOnlyList<DateTime?> EtasFor(
            IReadOnlyList<QueuedBook> queue, ApplicationSettings settings, int usedThisHour)
        {
            var perHour = ThankCeiling(settings);
            return AutoGrabEta.Project(
                [.. queue.Select(book => book.NeedsThank)],
                DateTime.UtcNow,
                pace.PerHour,
                perHour - usedThisHour,
                perHour);
        }

        /// <summary>
        /// One page of the queue, so a queue of thousands can be scrolled rather than
        /// truncated.
        /// </summary>
        [HttpGet("books")]
        public async Task<ActionResult<object>> Books(
            [FromQuery] int skip = 0,
            [FromQuery] int take = 50,
            CancellationToken cancellationToken = default)
        {
            var settings = await configuration.GetApplicationSettingsAsync();
            var (thanksHour, _) = await thanks.CountsAsync(cancellationToken);
            var queue = QueueOf(await checks.GetAllAsync(cancellationToken));
            var etas = EtasFor(queue, settings, thanksHour);

            var from = Math.Max(0, skip);
            var count = Math.Clamp(take, 1, MaxPageSize);
            return Ok(new
            {
                total = queue.Count,
                skip = from,
                books = queue
                    .Select((book, index) => (book, index))
                    .Skip(from)
                    .Take(count)
                    .Select(x => Row(x.book, x.index, etas[x.index]))
            });
        }

        /// <summary>How much of the queue travels with it; the rest pages in.</summary>
        private const int QueuePageSize = 50;

        /// <summary>The largest page <c>GET queue/books</c> will return.</summary>
        private const int MaxPageSize = 200;

        /// <summary>The thank ceiling as the settings ask for it, defaulted the same way the budget does.</summary>
        private static int ThankCeiling(ApplicationSettings settings) =>
            settings.AbookThanksPerHour is > 0 ? settings.AbookThanksPerHour : 60;
    }
}
