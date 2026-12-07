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
    /// <summary>What the index is doing, for the page and for the resolver. One per process.</summary>
    /// <remarks><c>State</c>: "off", "reading", "caught-up" or "failing".</remarks>
    /// <remarks><c>ReadToTheStart</c>: Whether the walk back has reached the oldest article the provider lists.</remarks>
    public sealed record UsenetIndexActivitySnapshot(
        string State,
        string? Problem,
        bool HasFiles,
        bool ReadToTheStart,
        DateTime? ReadBackTo,
        long? GroupLow,
        long? GroupHigh,
        double? ArticlesPerSecond,
        DateTime? LastReadUtc)
    {
        /// <summary>
        /// Whether there is a server to fetch a release from: an indexer row, switched
        /// on. Without one a release in the index can be found and cannot be sent, so
        /// the index is not offered as somewhere to look.
        /// </summary>
        public bool HasServer { get; init; }
    }

    /// <summary>
    /// The index's state as the worker last left it.
    ///
    /// <para>
    /// The resolver is asked whether it is in service on every resolution, and the
    /// answer must not cost a read of the settings file and the index each time; the
    /// worker already knows, so it says so here.
    /// </para>
    /// </summary>
    public sealed class UsenetIndexActivity
    {
        private readonly Lock _gate = new();
        private UsenetIndexActivitySnapshot _snapshot = new("off", null, false, false, null, null, null, null, null);

        public UsenetIndexActivitySnapshot Snapshot
        {
            get
            {
                lock (_gate)
                {
                    return _snapshot;
                }
            }
        }

        public void Off(UsenetIndexCursor? cursor, bool hasServer) =>
            Set(current => current with
            {
                State = "off",
                Problem = null,
                HasFiles = cursor is not null,
                HasServer = hasServer,
                ReadToTheStart = cursor?.ReadToTheStart ?? false,
                ReadBackTo = cursor?.OldestPostedUtc,
                ArticlesPerSecond = null,
            });

        public void Failing(string problem) =>
            Set(current => current with { State = "failing", Problem = problem, ArticlesPerSecond = null });

        public void Read(UsenetIndexStep step, UsenetIndexCursor? cursor, NewsGroupStatus status, double seconds, DateTime now) =>
            Set(current => current with
            {
                State = step.NothingToRead ? "caught-up" : "reading",
                Problem = null,
                HasFiles = cursor is not null,
                HasServer = true,
                ReadToTheStart = cursor?.ReadToTheStart ?? false,
                ReadBackTo = cursor?.OldestPostedUtc,
                GroupLow = status.Low,
                GroupHigh = status.High,
                ArticlesPerSecond = step.NothingToRead || seconds <= 0
                    ? current.ArticlesPerSecond
                    : Smoothed(current.ArticlesPerSecond, step.Articles / seconds),
                LastReadUtc = step.NothingToRead ? current.LastReadUtc : now,
            });

        public void Cleared() =>
            Set(current => current with { HasFiles = false, ReadToTheStart = false, ReadBackTo = null });

        private static double Smoothed(double? before, double latest) =>
            before is { } known ? (known * 0.8) + (latest * 0.2) : latest;

        private void Set(Func<UsenetIndexActivitySnapshot, UsenetIndexActivitySnapshot> change)
        {
            lock (_gate)
            {
                _snapshot = change(_snapshot);
            }
        }
    }
}
