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

namespace Listenarr.Application.Search.Usenet
{
    /// <summary>
    /// One file as the index holds it: not its articles, only where they are.
    ///
    /// <para>
    /// A file is some seventy articles (measured: 37.8 a file across 7.4 million), and
    /// keeping each one's address would make the index dozens of times the size for
    /// something needed only when a release is actually fetched. Articles in a group
    /// are numbered in the order they arrived, so a file's parts sit in one short run
    /// of numbers - and that run is all that is kept. The addresses are read again from
    /// the provider, for that run alone, when an NZB is written.
    /// </para>
    /// </summary>
    /// <remarks><c>Subject</c>: The subject with its part counter at one: the file's name here.</remarks>
    /// <remarks><c>PartsSeen</c>: How many of its articles have been read. More than the total where a file was posted twice.</remarks>
    public sealed record IndexedFile(
        string Subject,
        string Poster,
        DateTime PostedUtc,
        long FirstArticle,
        long LastArticle,
        int PartsTotal,
        int PartsSeen,
        long Bytes)
    {
        public bool Complete => PartsSeen >= PartsTotal;
    }

    /// <summary>
    /// How far the group has been read: every article numbered from <see cref="Low"/>
    /// to <see cref="High"/> is accounted for.
    /// </summary>
    /// <remarks>
    /// <c>ReadToTheStart</c>: whether the walk back has reached the oldest article the provider
    /// lists. Kept with the cursor, not worked out afresh, because it is what lets the index
    /// say "not there" rather than "not yet" - and that has to stay true with the reading
    /// switched off and across a restart, when there is no server to ask where the start is.
    /// </remarks>
    public sealed record UsenetIndexCursor(
        string Group,
        long Low,
        long High,
        long ArticlesRead,
        long BytesRead,
        DateTime? OldestPostedUtc,
        bool ReadToTheStart,
        DateTime UpdatedUtc);

    public sealed record UsenetIndexSize(long Files, long StoreBytes);

    /// <summary>The index's own file. One group at a time.</summary>
    public interface IUsenetIndexStore
    {
        Task<UsenetIndexCursor?> GetCursorAsync(CancellationToken ct = default);

        /// <summary>
        /// Adds what one read found and moves the cursor past it, together or not at
        /// all: a read counted twice would call half a file whole.
        /// </summary>
        Task AddAsync(IReadOnlyCollection<IndexedFile> sightings, UsenetIndexCursor cursor, CancellationToken ct = default);

        /// <summary>Files whose subject contains every one of the words, whatever their case.</summary>
        Task<IReadOnlyList<IndexedFile>> FindAsync(IReadOnlyList<string> words, int limit, CancellationToken ct = default);

        /// <summary>
        /// Files in the order they were posted, newest first: <paramref name="skip"/>
        /// passed over, then up to <paramref name="take"/>. For listing what the index
        /// holds, where there is nothing to search for.
        /// </summary>
        Task<IReadOnlyList<IndexedFile>> ListNewestAsync(int skip, int take, CancellationToken ct = default);

        Task<UsenetIndexSize> MeasureAsync(CancellationToken ct = default);

        /// <summary>Empties the index, for reading another group or starting again.</summary>
        Task ClearAsync(CancellationToken ct = default);
    }

    /// <remarks><c>Direction</c>: "first", "newer", "older", or "none" when the group has been read end to end.</remarks>
    public sealed record UsenetIndexStep(string Direction, long First, long Last, int Articles, long Bytes, int Files)
    {
        public bool NothingToRead => Direction == "none";
    }

    /// <summary>
    /// Reads the group's listing a stretch at a time, newest first.
    ///
    /// <para>
    /// Newest first because a release is usable as soon as its stretch is read, and
    /// what is asked for most is recent; the years behind it fill in as the read walks
    /// back. Anything posted since the last read is picked up before the walk back
    /// continues, so the index never falls behind while it is catching up.
    /// </para>
    /// </summary>
    public sealed class UsenetIndexReader(IUsenetIndexStore store, TimeProvider time)
    {
        /// <summary>
        /// Article numbers asked for at once. Long enough that the asking is not what
        /// takes the time, short enough that a stretch lost to a dropped connection is
        /// seconds of work and that stopping is prompt.
        /// </summary>
        public const int Stretch = 50_000;

        public async Task<UsenetIndexStep> ReadNextAsync(
            INewsSession session, string group, NewsGroupStatus status, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(session);
            ArgumentNullException.ThrowIfNull(status);

            var cursor = await store.GetCursorAsync(ct);
            if (cursor is not null && !string.Equals(cursor.Group, group, StringComparison.OrdinalIgnoreCase))
            {
                throw new NewsServerException(
                    $"The index holds {cursor.Group}, not {group}. Clear it before reading another group.");
            }

            if (status.High < status.Low || status.High <= 0)
            {
                return new UsenetIndexStep("none", 0, 0, 0, 0, 0);
            }

            string direction;
            long first, last;
            if (cursor is null)
            {
                (direction, first, last) = ("first", Math.Max(status.Low, status.High - Stretch + 1), status.High);
            }
            else if (cursor.High < status.High)
            {
                (direction, first, last) = ("newer", cursor.High + 1, Math.Min(status.High, cursor.High + Stretch));
            }
            else if (cursor.Low > status.Low)
            {
                (direction, first, last) = ("older", Math.Max(status.Low, cursor.Low - Stretch), cursor.Low - 1);
            }
            else
            {
                if (!cursor.ReadToTheStart)
                {
                    await store.AddAsync([], cursor with { ReadToTheStart = true, UpdatedUtc = time.GetUtcNow().UtcDateTime }, ct);
                }

                return new UsenetIndexStep("none", cursor.Low, cursor.High, 0, 0, 0);
            }

            var files = new Dictionary<(string Subject, string Poster), Sighting>();
            var articles = 0;
            DateTime? oldest = cursor?.OldestPostedUtc;
            var bytes = await session.ReadOverviewAsync(
                first,
                last,
                line =>
                {
                    articles++;
                    var subject = UsenetSubject.Parse(line.Subject);
                    var key = (subject.FileSubject, line.Poster);
                    if (!files.TryGetValue(key, out var seen))
                    {
                        files[key] = seen = new Sighting(line.Number);
                    }

                    seen.Add(line, subject.Parts);
                    if (line.PostedUtc is { } posted && (oldest is null || posted < oldest))
                    {
                        oldest = posted;
                    }
                },
                ct);

            var now = time.GetUtcNow().UtcDateTime;
            var low = cursor is null ? first : Math.Min(cursor.Low, first);
            await store.AddAsync(
                [.. files.Select(pair => pair.Value.ToFile(pair.Key.Subject, pair.Key.Poster, now))],
                new UsenetIndexCursor(
                    group,
                    low,
                    cursor is null ? last : Math.Max(cursor.High, last),
                    (cursor?.ArticlesRead ?? 0) + articles,
                    (cursor?.BytesRead ?? 0) + bytes,
                    oldest,
                    (cursor?.ReadToTheStart ?? false) || low <= status.Low,
                    now),
                ct);

            return new UsenetIndexStep(direction, first, last, articles, bytes, files.Count);
        }

        private sealed class Sighting(long number)
        {
            private long _first = number;
            private long _last = number;
            private int _parts;
            private int _total = 1;
            private long _bytes;
            private DateTime? _posted;

            public void Add(OverviewLine line, int total)
            {
                _first = Math.Min(_first, line.Number);
                _last = Math.Max(_last, line.Number);
                _parts++;
                _total = Math.Max(_total, total);
                _bytes += Math.Max(0, line.Bytes);
                if (line.PostedUtc is { } posted && (_posted is null || posted < _posted))
                {
                    _posted = posted;
                }
            }

            public IndexedFile ToFile(string subject, string poster, DateTime fallback) =>
                new(subject, poster, _posted ?? fallback, _first, _last, _total, _parts, _bytes);
        }
    }
}
