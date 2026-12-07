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
using Listenarr.Domain.Audiobooks.Discover;
using Microsoft.EntityFrameworkCore;

namespace Listenarr.Infrastructure.Persistence.Repositories
{
    /// <summary>
    /// The discovery cache. Rows are small and are read a section at a time, so
    /// everything here is a straightforward query; the one piece of care is that an
    /// item keeps the moment it was first offered when it is seen again.
    /// </summary>
    public sealed class EfDiscoverRepository(ListenArrDbContext db) : IDiscoverRepository
    {
        public async Task<IReadOnlyList<DiscoverSection>> GetSectionsAsync(
            string source,
            CancellationToken cancellationToken = default) =>
            await db.DiscoverSections
                .AsNoTracking()
                .Where(section => section.Source == source)
                .OrderBy(section => section.Id)
                .ToListAsync(cancellationToken);

        public async Task SaveSectionAsync(
            string source,
            string sectionId,
            string sectionName,
            int pagesFetched,
            int? totalItems,
            bool exhausted,
            string? lastError,
            DateTime fetchedAt,
            CancellationToken cancellationToken = default)
        {
            var section = await db.DiscoverSections
                .FirstOrDefaultAsync(
                    row => row.Source == source && row.SectionId == sectionId, cancellationToken);

            if (section is null)
            {
                section = new DiscoverSection { Source = source, SectionId = sectionId };
                db.DiscoverSections.Add(section);
            }

            section.SectionName = sectionName;
            section.PagesFetched = pagesFetched;
            section.TotalItems = totalItems;
            section.Exhausted = exhausted;
            section.LastError = lastError;
            section.LastFetchedAt = fetchedAt;

            await db.SaveChangesAsync(cancellationToken);
            db.Entry(section).State = EntityState.Detached;
        }

        public async Task<IReadOnlyList<DiscoverItem>> GetItemsAsync(
            string source,
            IReadOnlyCollection<string> sectionIds,
            CancellationToken cancellationToken = default)
        {
            if (sectionIds.Count == 0)
            {
                return [];
            }

            var ids = sectionIds.ToList();
            return await db.DiscoverItems
                .AsNoTracking()
                .Where(item => item.Source == source && ids.Contains(item.SectionId))
                .OrderBy(item => item.Rank)
                .ToListAsync(cancellationToken);
        }

        public async Task<int> UpsertItemsAsync(
            string source,
            string sectionId,
            IReadOnlyList<DiscoverItem> items,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(items);

            var existing = await db.DiscoverItems
                .Where(item => item.Source == source && item.SectionId == sectionId)
                .ToListAsync(cancellationToken);
            var byExternalId = existing.ToDictionary(item => item.ExternalId, StringComparer.Ordinal);

            var added = 0;
            foreach (var incoming in items)
            {
                if (byExternalId.TryGetValue(incoming.ExternalId, out var row))
                {
                    // Seen before: where it sits and what it says can change, when it
                    // first turned up cannot.
                    row.Rank = incoming.Rank;
                    row.Page = incoming.Page;
                    row.UpdatedAt = incoming.UpdatedAt;
                    row.PostedAt = incoming.PostedAt ?? row.PostedAt;
                    row.SourceUrl = incoming.SourceUrl ?? row.SourceUrl;
                    row.SourceNote = incoming.SourceNote ?? row.SourceNote;

                    // A row already looked up keeps the record that lookup found; the
                    // source's own description would overwrite it with less.
                    if (!row.Enriched)
                    {
                        row.Book = incoming.Book;
                        row.Enriched = incoming.Enriched;
                    }

                    // Held under this name and under its former one as well: the row
                    // from before the move is the same post, so the two become one,
                    // keeping when it was first seen and whatever was looked up for it.
                    if (SamePostUnderAnotherName(existing, incoming) is { } twin && !ReferenceEquals(twin, row))
                    {
                        row.FirstSeenAt = twin.FirstSeenAt < row.FirstSeenAt ? twin.FirstSeenAt : row.FirstSeenAt;
                        if (twin.Enriched && !row.Enriched)
                        {
                            row.Book = twin.Book;
                            row.Enriched = true;
                        }

                        existing.Remove(twin);
                        byExternalId.Remove(twin.ExternalId);
                        db.DiscoverItems.Remove(twin);
                    }

                    continue;
                }

                // Not seen under this name, but perhaps under another: a forum that
                // moved gave every post a new number and kept its subject line. That
                // row is the same post, so it takes the new name and address and keeps
                // what was already found out about it, where a second row would show
                // the book twice.
                if (SamePostUnderAnotherName(existing, incoming) is { } moved)
                {
                    byExternalId.Remove(moved.ExternalId);
                    moved.ExternalId = incoming.ExternalId;
                    moved.Rank = incoming.Rank;
                    moved.Page = incoming.Page;
                    moved.UpdatedAt = incoming.UpdatedAt;
                    moved.SourceUrl = incoming.SourceUrl ?? moved.SourceUrl;
                    byExternalId[moved.ExternalId] = moved;
                    continue;
                }

                // The section a row belongs to is this call's, not whatever the
                // caller happened to put on the object.
                incoming.Source = source;
                incoming.SectionId = sectionId;
                db.DiscoverItems.Add(incoming);
                added++;
            }

            await db.SaveChangesAsync(cancellationToken);
            foreach (var entry in db.ChangeTracker.Entries<DiscoverItem>().ToList())
            {
                entry.State = EntityState.Detached;
            }

            return added;
        }

        /// <summary>
        /// The row already held for the post an incoming one describes, where the two
        /// differ only in what the source calls it.
        ///
        /// <para>
        /// A source that renames what it holds marks the new names apart - the new
        /// forum's are "new:" and a number, the old forum's the number alone - and it
        /// is only across that line that two rows can be one post. Within one naming,
        /// the same subject twice is the book posted twice, and each keeps its row.
        /// </para>
        ///
        /// <para>
        /// Both must carry the source's own line, and the lines must be the same. The
        /// times cannot be asked to agree: the old forum's listing gave a topic's last
        /// reply and the new one gives when it was started, months apart for anything
        /// that was answered. What they can rule out is a post put up again after the
        /// move, which is newer than anything held for it - so the incoming post may
        /// not be more than a day newer than the row, the day covering the old forum
        /// printing times on the reader's clock. A source that sends no such line - a
        /// chart - never matches, and its rows are told apart by their ids alone.
        /// </para>
        /// </summary>
        internal static DiscoverItem? SamePostUnderAnotherName(
            IReadOnlyList<DiscoverItem> existing, DiscoverItem incoming)
        {
            if (string.IsNullOrWhiteSpace(incoming.SourceNote) || incoming.PostedAt is not { } posted)
            {
                return null;
            }

            var naming = NamingOf(incoming.ExternalId);
            var subject = incoming.SourceNote.Trim();

            return existing
                .Where(row => row.PostedAt is { } held
                    && posted <= held + TimeSpan.FromDays(1)
                    && !string.Equals(NamingOf(row.ExternalId), naming, StringComparison.Ordinal)
                    && string.Equals(row.SourceNote?.Trim(), subject, StringComparison.OrdinalIgnoreCase))
                .OrderBy(row => (row.PostedAt!.Value - posted).Duration())
                .FirstOrDefault();
        }

        /// <summary>What marks a name as one of a kind: whatever stands before its colon, or nothing.</summary>
        private static string NamingOf(string externalId) =>
            externalId.IndexOf(':') is var colon and > 0 ? externalId[..colon] : string.Empty;

        public async Task<int> TrimSectionAsync(
            string source,
            string sectionId,
            int keepNewest,
            CancellationToken cancellationToken = default)
        {
            if (keepNewest <= 0)
            {
                return 0;
            }

            var rows = await db.DiscoverItems
                .Where(item => item.Source == source && item.SectionId == sectionId)
                .ToListAsync(cancellationToken);
            if (rows.Count <= keepNewest)
            {
                return 0;
            }

            var surplus = rows
                .OrderByDescending(item => item.PostedAt ?? item.FirstSeenAt)
                .ThenByDescending(item => item.Id)
                .Skip(keepNewest)
                .ToList();

            db.DiscoverItems.RemoveRange(surplus);
            await db.SaveChangesAsync(cancellationToken);
            return surplus.Count;
        }

        public async Task<IReadOnlyList<DiscoverItem>> GetUnresolvedAsync(
            string source,
            int limit,
            CancellationToken cancellationToken = default) =>
            await db.DiscoverItems
                .AsNoTracking()
                .Where(item => item.Source == source && !item.Enriched)
                // Newest first: a book posted an hour ago is the one somebody is looking
                // at, and the backlog behind it can wait.
                .OrderByDescending(item => item.PostedAt ?? item.FirstSeenAt)
                .ThenByDescending(item => item.Id)
                .Take(Math.Max(1, limit))
                .ToListAsync(cancellationToken);

        public async Task<bool> ResolveItemAsync(
            int id,
            DiscoverBook book,
            DateTime resolvedAt,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(book);

            var item = await db.DiscoverItems.FirstOrDefaultAsync(row => row.Id == id, cancellationToken);
            if (item is null)
            {
                return false;
            }

            item.Book = book;
            item.Enriched = true;
            item.UpdatedAt = resolvedAt;

            await db.SaveChangesAsync(cancellationToken);
            db.Entry(item).State = EntityState.Detached;
            return true;
        }

        public async Task<int> PruneSectionsAsync(
            string source,
            IReadOnlyCollection<string> keepSectionIds,
            CancellationToken cancellationToken = default)
        {
            var keep = keepSectionIds.ToList();

            // Load-then-remove rather than ExecuteDelete so the in-memory provider the
            // tests run on behaves the same as SQLite.
            var items = await db.DiscoverItems
                .Where(item => item.Source == source && !keep.Contains(item.SectionId))
                .ToListAsync(cancellationToken);
            var sections = await db.DiscoverSections
                .Where(section => section.Source == source && !keep.Contains(section.SectionId))
                .ToListAsync(cancellationToken);

            if (items.Count == 0 && sections.Count == 0)
            {
                return 0;
            }

            db.DiscoverItems.RemoveRange(items);
            db.DiscoverSections.RemoveRange(sections);
            await db.SaveChangesAsync(cancellationToken);
            return items.Count + sections.Count;
        }

        public async Task<IReadOnlySet<string>> GetExternalIdsAsync(
            string source,
            CancellationToken cancellationToken = default) =>
            (await db.DiscoverItems
                .AsNoTracking()
                .Where(item => item.Source == source)
                .Select(item => item.ExternalId)
                .ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.Ordinal);

        public async Task<IReadOnlyList<DiscoverItem>> GetSourceItemsAsync(
            string source,
            CancellationToken cancellationToken = default) =>
            await db.DiscoverItems
                .AsNoTracking()
                .Where(item => item.Source == source)
                .ToListAsync(cancellationToken);

        public async Task<IReadOnlyDictionary<string, int>> CountBySectionAsync(
            string source,
            CancellationToken cancellationToken = default) =>
            (await db.DiscoverItems
                .AsNoTracking()
                .Where(item => item.Source == source)
                .GroupBy(item => item.SectionId)
                .Select(group => new { SectionId = group.Key, Count = group.Count() })
                .ToListAsync(cancellationToken))
            .ToDictionary(row => row.SectionId, row => row.Count, StringComparer.Ordinal);

        public async Task<int> ShelveAsync(
            string source,
            Func<DiscoverItem, string?> shelf,
            int? onlyItemId,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(shelf);

            var rows = await db.DiscoverItems
                .Where(item => item.Source == source && (onlyItemId == null || item.Id == onlyItemId))
                .ToListAsync(cancellationToken);
            var moved = 0;
            foreach (var row in rows)
            {
                var section = shelf(row);
                if (string.IsNullOrEmpty(section))
                {
                    db.DiscoverItems.Remove(row);
                    moved++;
                }
                else if (!string.Equals(section, row.SectionId, StringComparison.Ordinal))
                {
                    row.SectionId = section;
                    moved++;
                }
            }

            if (moved > 0)
            {
                await db.SaveChangesAsync(cancellationToken);
            }

            foreach (var entry in db.ChangeTracker.Entries<DiscoverItem>().ToList())
            {
                entry.State = EntityState.Detached;
            }

            return moved;
        }
    }
}
