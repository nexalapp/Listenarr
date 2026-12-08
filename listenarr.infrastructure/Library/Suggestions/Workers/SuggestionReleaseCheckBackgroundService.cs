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

using Listenarr.Application.Audiobooks.Suggestions;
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
    /// <param name="NeedsCheck">
    /// Whether the indexers still have to be asked. False for a book whose verdict
    /// stands and which is in the queue only to be grabbed: re-asking would spend six
    /// queries to learn what is already written down.
    /// </param>
    /// <param name="Book">
    /// The suggested book in full, for the grab that follows a found release: adding it
    /// needs its metadata, not just enough of it to search with. Null for a library book,
    /// which is already on the shelf and only needs its release sent.
    /// </param>
    /// <param name="PostedAt">
    /// When the post went up, for a book from a board that says. A post too new to have
    /// been indexed is asked about again sooner, and is not given up on.
    /// </param>
    /// <param name="ListedAt">
    /// The address of the forum post the book was listed from, when it was. That post is
    /// the book's release, so the check reads it and searches for nothing.
    /// </param>
    internal sealed record AvailabilityCheckTarget(
        string Asin,
        string Title,
        IReadOnlyList<string> Authors,
        string? SeriesNumber = null,
        int? RuntimeMinutes = null,
        int? AudiobookId = null,
        string? SourceKey = null,
        SuggestedBook? Book = null,
        bool NeedsCheck = true,
        DateTime? PostedAt = null,
        string? ListedAt = null);

    /// <param name="Asin">The book being checked.</param>
    /// <param name="Title">Its title, so a page need not look it up.</param>
    /// <param name="SourceKey">The followed list it came from, or null for a library book.</param>
    public sealed record AvailabilityCheckInFlight(string Asin, string Title, string? SourceKey);

    /// <param name="Asin">The book.</param>
    /// <param name="Title">Its title, so a page need not look it up.</param>
    /// <param name="SourceKey">The followed list it came from, or null for a library book.</param>
    /// <param name="DueAt">When it next falls due. In the past for one already due.</param>
    /// <param name="EtaAt">
    /// When the checker is expected to reach it, not merely when it becomes eligible.
    ///
    /// <para>
    /// Due time alone collapsed every overdue book to "due now" - ninety of them at once
    /// across several lists - which reads as no ordering at all and claims a throughput
    /// nothing has. This is a projection: a book cannot be checked before it is due, nor
    /// before everything ahead of it has been.
    /// </para>
    /// </param>
    public sealed record UpcomingBook(
        string Asin,
        string Title,
        string? SourceKey,
        DateTime DueAt,
        DateTime EtaAt);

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

        /// <summary>
        /// The books the work list will take next, in the order it will take them.
        ///
        /// <para>
        /// The count alone said "1,600 queued" and nothing about which, so a page could
        /// not answer "when does it get to mine". These are the actual next entries, so
        /// a section can show its own.
        /// </para>
        /// </summary>
        IReadOnlyList<AvailabilityCheckInFlight> Upcoming { get; }

        /// <summary>When the last batch was taken, for a page that counts down to the next.</summary>
        DateTime? LastCheckAt { get; }

        /// <summary>
        /// What each list will be asked about next, soonest first, whether or not it is
        /// due yet.
        ///
        /// <para>
        /// <see cref="Upcoming"/> holds only what is due this moment, and measured
        /// against the live instance that is empty almost always - 43 polls over two and
        /// a half minutes never caught a book waiting - because the work list is built
        /// from what has fallen due and drained within the same cycle. A page asking
        /// "what is next for this list" would show nothing nearly every time it was
        /// looked at. This answers that question instead.
        /// </para>
        /// </summary>
        IReadOnlyList<UpcomingBook> Forecast { get; }

        /// <summary>How many each list really holds, before the forecast is capped.</summary>
        IReadOnlyDictionary<string, int> ForecastTotals { get; }
    }

}
