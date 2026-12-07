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

using Listenarr.Application.Audiobooks.Discover;
using Listenarr.Domain.Audiobooks.Discover;
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.Library.Discover
{
    /// <summary>
    /// What differs for a source read as one stream (<see cref="IDiscoverSourceReader.Stream"/>):
    /// what is read, how deep, and where a post stands once it has been looked up.
    ///
    /// <para>
    /// The page count a person sets is per section for every source. A chart category
    /// or a board is read that many pages deep. A stream's sections cannot be read at
    /// all - a post's section is only known once the catalogue has been asked - so the
    /// stream is read on until every followed section holds that many pages of its own
    /// books. A narrow genre therefore takes far more reading than a broad one: at a
    /// twentieth of what is posted, a hundred books are two thousand posts looked up.
    /// </para>
    /// </summary>
    public sealed partial class DiscoverRefreshService
    {
        /// <summary>
        /// The most pages of a stream that are ever read: some ninety thousand posts of
        /// the own index. A followed genre almost nothing is posted in would otherwise
        /// have every post in the group looked up on its account.
        /// </summary>
        private const int MostStreamPages = 400;

        /// <summary>
        /// Lookups a background cycle does for a stream. One a cycle is the pace a
        /// forum's twenty topics a page were given; a page of a stream is two hundred
        /// posts, none of which can be shelved until it is looked up, and at that pace
        /// a single page would take most of a day.
        /// </summary>
        private const int StreamLookupsPerCycle = 10;

        /// <summary>
        /// What following these sections means reading: the sections themselves, or the
        /// source's one stream when that is what all of them are drawn from.
        /// </summary>
        private static IReadOnlyList<DiscoverSelectedSection> ToRead(
            IDiscoverSourceReader reader,
            DiscoverSelection selection) =>
            reader.Stream is { } stream && selection.Sections.Count > 0 ? [stream] : selection.Sections;

        /// <summary>Whether a page may be read when somebody asks for more.</summary>
        private static bool MayReadPage(
            SourceContext context,
            DiscoverSelection selection,
            DiscoverSection? state,
            int next) =>
            state?.Exhausted != true
            && next <= (context.Reader.Stream is null ? selection.PagesPerSection : MostStreamPages);

        /// <summary>
        /// Whether the background should read a page: for a stream, while any followed
        /// section is still short of its pages. Asked only once nothing is waiting to
        /// be looked up, so the counts are of everything read so far.
        /// </summary>
        private static async Task<bool> WantsPageAsync(
            SourceContext context,
            string source,
            DiscoverSelection selection,
            DiscoverSection? state,
            int next,
            CancellationToken cancellationToken)
        {
            if (!MayReadPage(context, selection, state, next))
            {
                return false;
            }

            if (context.Reader.Stream is null)
            {
                return true;
            }

            var held = await context.Discover.CountBySectionAsync(source, cancellationToken);
            var full = selection.PagesPerSection * Math.Max(1, context.Reader.BooksAPage);
            return selection.Sections.Any(section => held.GetValueOrDefault(section.Id) < full);
        }

        /// <summary>
        /// A page of a stream without what the source already holds. A looked-up post
        /// has moved to its own section, so it is no longer where a re-read of the
        /// stream would find it - and would be added again, and looked up again.
        /// </summary>
        private static async Task<List<DiscoverItem>> NewToTheStreamAsync(
            SourceContext context,
            string source,
            List<DiscoverItem> rows,
            CancellationToken cancellationToken)
        {
            if (context.Reader.Stream is null)
            {
                return rows;
            }

            var known = await context.Discover.GetExternalIdsAsync(source, cancellationToken);
            return [.. rows
                .Where(row => !known.Contains(row.ExternalId))
                .DistinctBy(row => row.ExternalId, StringComparer.Ordinal)];
        }

        /// <summary>Moves a post just looked up to the followed section it belongs in, if any.</summary>
        private static async Task ShelveAsync(SourceContext context, DiscoverItem item, CancellationToken cancellationToken)
        {
            if (context.Reader.Stream is not { } stream)
            {
                return;
            }

            var selection = await context.SelectionAsync(cancellationToken);
            await context.Discover.ShelveAsync(
                item.Source,
                row => context.Reader.Shelve(row.Book, row.Enriched, selection.Sections) ?? stream.Id,
                item.Id,
                cancellationToken);
        }

        private readonly HashSet<string> _tidied = new(StringComparer.Ordinal);

        /// <summary>
        /// Once after each start, puts everything a stream holds where it now belongs
        /// and drops what its reader would no longer list. A row can be left standing
        /// in the wrong place by a stop between its lookup and its shelving, or by a
        /// build that shelved differently; and a name rule found too loose has let in
        /// rows nothing would otherwise ever take out again.
        /// </summary>
        private async Task TidyStreamOnceAsync(string source, CancellationToken cancellationToken)
        {
            lock (_tidied)
            {
                if (!_tidied.Add(source))
                {
                    return;
                }
            }

            using var scope = scopeFactory.CreateScope();
            var context = Resolve(scope, source);
            if (context.Reader.Stream is not { } stream)
            {
                return;
            }

            var selection = await context.SelectionAsync(cancellationToken);
            var changed = await context.Discover.ShelveAsync(
                source,
                row => context.Reader.StillLists(row)
                    ? context.Reader.Shelve(row.Book, row.Enriched, selection.Sections) ?? stream.Id
                    : null,
                null,
                cancellationToken);
            if (changed > 0)
            {
                logger.LogInformation("Discovery: {Source} had {Count} item(s) moved to where they belong or dropped", source, changed);
            }
        }

        /// <summary>The rest of a background cycle's lookups for a stream, after the first.</summary>
        private async Task LookUpRestOfBatchAsync(string source, CancellationToken cancellationToken)
        {
            List<DiscoverItem> pending;
            using (var scope = scopeFactory.CreateScope())
            {
                var context = Resolve(scope, source);
                if (context.Reader.Stream is null)
                {
                    return;
                }

                pending = [.. await context.Discover.GetUnresolvedAsync(source, StreamLookupsPerCycle - 1, cancellationToken)];
            }

            _states[source].AddToTotal(pending.Count);
            foreach (var item in pending)
            {
                await Task.Delay(PauseBetweenLookups, cancellationToken);
                await RunUnitAsync(source, new WorkItem(null, 0, item), cancellationToken);
            }
        }
    }
}
