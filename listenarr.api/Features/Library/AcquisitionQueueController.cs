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
        // Absent when the background loops are switched off, which is a real state and
        // not an error: nothing is being checked, so the honest answer is an empty queue
        // rather than a failed request.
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
            var intervalSeconds = settings.SuggestionReleaseCheckIntervalSeconds;
            var concurrency = Math.Clamp(settings.SuggestionReleaseCheckConcurrency, 1, 16);

            // What each list will be asked about next, grouped by the list it came from.
            //
            // The work list alone could not answer this: it holds only what is due this
            // second and drains within the cycle, so measured against the live instance
            // it was empty on all 43 polls of a two-and-a-half-minute sample. The
            // forecast keeps the same order with the due filter lifted, so a section has
            // something true to show between batches.
            var dueNow = (checker?.Upcoming ?? [])
                .Select(book => book.Asin)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            // Kept in the processor's own order - grab rank, then soonest due within a
            // list - and numbered within each list. A number spanning every list implied
            // one queue they all draw from, so a book sitting at 90 under the list ranked
            // first read as skipped when it was simply not due for another five days.
            var totals = checker?.ForecastTotals
                ?? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            // Numbered by its place in the whole forecast, which is the order the work
            // list takes books in: library first, then the lists in grab order, each by
            // soonest due. A number within one list could not answer "where am I in the
            // queue", which is the question being asked of it.
            var upcoming = (checker?.Forecast ?? [])
                .Select((book, index) => (book, index))
                .GroupBy(x => x.book.SourceKey ?? LibraryKey, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => group.ToList(),
                    StringComparer.OrdinalIgnoreCase);

            var all = await checks.GetAllAsync(cancellationToken);
            var now = DateTime.UtcNow;
            var hour = now.AddHours(-1);
            var checkedLastHour = all.Values.Count(r => r.CheckedAt > hour);
            var foundLastHour = all.Values.Count(r => r.CheckedAt > hour && r.Status == SuggestionReleaseStatus.Found);

            return Ok(new
            {
                // What is happening this second.
                checking = checker is not null,
                inFlight = (checker?.InFlight ?? []).Select(x =>
                {
                    // The step comes from the check itself; a book in flight that has not
                    // reported one yet is still starting, which is a true answer and not
                    // an empty cell.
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
                queued = checker?.Queued ?? 0,

                // What paces it: the interval the loop honours, when it last took a
                // batch, and therefore when it may take the next. At interval 0 there is
                // no wait to count down - the honest answer is "as soon as work is due" -
                // so nextCheckAt is null rather than now, which would tick to zero and
                // sit there looking stuck.
                concurrency = concurrency,
                intervalSeconds = intervalSeconds,
                lastCheckAt = checker?.LastCheckAt,
                nextCheckAt = intervalSeconds > 0 && checker?.LastCheckAt is DateTime last
                    ? last.AddSeconds(intervalSeconds)
                    : (DateTime?)null,

                // What is holding it back, if anything. Each budget pauses only the books
                // that need it: a run of NZBgeek books is not stopped by a spent thank
                // allowance, so "blocked" is per-constraint and never global.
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
                        // One token returns per key per hour, so this is the sustained rate.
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

                // What is actually asked about next, across every list.
                //
                // A list's own order is not the order of the run: the checker takes
                // whatever has fallen due, and the grab order only breaks ties among
                // those. So the book at the top of the first list read as "next" when it
                // was 587th by due time, five days out. This answers the question the
                // lists cannot.
                nextUp = (checker?.Forecast ?? [])
                    .OrderBy(book => book.DueAt)
                    .Take(NextUpCount)
                    .Select(book => new
                    {
                        asin = book.Asin,
                        title = book.Title,
                        sourceKey = book.SourceKey,
                        dueAt = book.DueAt == DateTime.MinValue ? (DateTime?)null : book.DueAt,
                        dueNow = book.DueAt <= DateTime.UtcNow
                    }),

                // How fast it is going, for the header and for each section.
                rates = new
                {
                    checkedLastHour,
                    foundLastHour
                },

                // The sections in the order the grab-order modal sets, which is now the
                // order they are checked in as well.
                sections = order.Sources.Select((source, index) =>
                {
                    var key = string.IsNullOrWhiteSpace(source.SectionId)
                        ? source.Kind
                        : $"{source.Kind}:{source.SectionId}";
                    upcoming.TryGetValue(key, out var queueForSection);
                    var rows = queueForSection ?? [];
                    var total = totals.TryGetValue(key, out var exact) ? exact : rows.Count;
                    return new
                    {
                        key,
                        kind = source.Kind,
                        sectionId = source.SectionId,
                        position = index + 1,
                        enabled = source.Enabled,
                        queued = total,
                        // Capped: a section can hold thousands and a page cannot show
                        // them, but "next" is the question being asked, so the first
                        // handful in order answers it and the count carries the rest.
                        next = rows.Take(UpcomingPerSection).Select(x => new
                        {
                            asin = x.book.Asin,
                            title = x.book.Title,
                            // Its place in the whole run, not just this section, so two
                            // sections' lists can be read against each other.
                            position = x.index + 1,
                            dueAt = x.book.DueAt == DateTime.MinValue ? (DateTime?)null : x.book.DueAt,
                            dueNow = dueNow.Contains(x.book.Asin) || x.book.DueAt <= DateTime.UtcNow
                        })
                    };
                }),

                // Books queued from the library itself belong to no followed list, so
                // they would otherwise be invisible on a page made of sections.
                library = new
                {
                    queued = totals.TryGetValue(string.Empty, out var libraryTotal)
                        ? libraryTotal
                        : (upcoming.TryGetValue(LibraryKey, out var fromLibrary) ? fromLibrary.Count : 0),
                    next = (upcoming.TryGetValue(LibraryKey, out var libraryRows) ? libraryRows : [])
                        .Take(UpcomingPerSection)
                        .Select(x => new
                        {
                            asin = x.book.Asin,
                            title = x.book.Title,
                            position = x.index + 1,
                            dueAt = x.book.DueAt == DateTime.MinValue ? (DateTime?)null : x.book.DueAt,
                            dueNow = dueNow.Contains(x.book.Asin) || x.book.DueAt <= DateTime.UtcNow
                        })
                }
            });
        }

        /// <summary>
        /// How many of a list's coming books the queue response carries.
        ///
        /// <para>
        /// Only the first page: the rest is fetched by <c>GET queue/books</c> as the page
        /// scrolls, so a list of thousands costs the same first paint as a list of ten.
        /// </para>
        /// </summary>
        private const int UpcomingPerSection = 20;

        /// <summary>How many of the soonest-due books to name as coming next.</summary>
        private const int NextUpCount = 8;

        /// <summary>The largest page <c>GET queue/books</c> will return.</summary>
        private const int MaxPageSize = 200;

        /// <summary>The bucket for books queued from the library rather than a followed list.</summary>
        private const string LibraryKey = "__library";

        /// <summary>
        /// One page of a list's coming books, so a list of thousands can be scrolled
        /// rather than truncated to whatever the queue response had room for.
        /// </summary>
        /// <param name="section">The list's key, or <c>__library</c> for the library's own books.</param>
        /// <param name="skip">How many to pass over.</param>
        /// <param name="take">How many to return, capped.</param>
        [HttpGet("books")]
        public ActionResult<object> Books(
            [FromQuery] string section,
            [FromQuery] int skip = 0,
            [FromQuery] int take = 50)
        {
            if (string.IsNullOrWhiteSpace(section))
            {
                return BadRequest(new { message = "A list is named by its key." });
            }

            var wanted = string.Equals(section, LibraryKey, StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : section;
            // The index is taken before filtering, so a row's number is its place in the
            // whole queue rather than in the page or the list.
            var rows = (checker?.Forecast ?? [])
                .Select((book, index) => (book, index))
                .Where(x => string.Equals(x.book.SourceKey ?? string.Empty, wanted, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var from = Math.Max(0, skip);
            var count = Math.Clamp(take, 1, MaxPageSize);
            var now = DateTime.UtcNow;
            return Ok(new
            {
                section,
                total = rows.Count,
                skip = from,
                // The page numbers each row by its place in this list, which is the order
                // the list is taken in. A number across every list implied one queue they
                // all draw from, and there is no such queue.
                books = rows.Skip(from).Take(count).Select(x => new
                {
                    asin = x.book.Asin,
                    title = x.book.Title,
                    position = x.index + 1,
                    dueAt = x.book.DueAt == DateTime.MinValue ? (DateTime?)null : x.book.DueAt,
                    dueNow = x.book.DueAt <= now
                })
            });
        }

        /// <summary>The thank ceiling as the settings ask for it, defaulted the same way the budget does.</summary>
        private static int ThankCeiling(ApplicationSettings settings) =>
            settings.AbookThanksPerHour is > 0 ? settings.AbookThanksPerHour : 60;
    }
}
