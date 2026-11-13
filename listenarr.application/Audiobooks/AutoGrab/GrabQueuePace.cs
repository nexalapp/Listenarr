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
namespace Listenarr.Application.Audiobooks.AutoGrab
{
    /// <summary>
    /// How fast books are actually leaving the queue.
    ///
    /// <para>
    /// Measured rather than assumed, because assuming it was wrong by two orders of
    /// magnitude: a run has no per-book cap, so the queue page projected that every free
    /// release went in the coming run. Watched against the live instance, a run that had
    /// been going twenty-seven minutes had added two books - each add waits on its own
    /// search, behind the same indexer lanes everything else uses. A queue of 1,943 at
    /// that pace is weeks, not an hour, and the page said "in 48m" to the whole of it.
    /// </para>
    ///
    /// <para>
    /// One record per book served, whatever the answer was: a check that found nothing
    /// occupied a runner for as long as one that did, and the next book waited for it
    /// either way. Counting only the successful grabs would measure the library's luck,
    /// not the queue's pace.
    /// </para>
    /// </summary>
    public interface IGrabQueuePace
    {
        /// <summary>A runner has finished with a book and is free, now.</summary>
        void Served();

        /// <summary>
        /// How many were served in the last hour, or null when nothing has been seen to
        /// finish - which is not the same as a rate of zero and must not be projected from.
        /// </summary>
        int? PerHour { get; }
    }

    /// <inheritdoc />
    public sealed class GrabQueuePace(TimeProvider timeProvider) : IGrabQueuePace
    {
        private static readonly TimeSpan Window = TimeSpan.FromHours(1);

        /// <summary>
        /// A ceiling on what is remembered, so this cannot grow without bound if a run
        /// ever does go fast. Far above any rate measured here, and the oldest entries
        /// are the ones dropped, so the figure stays right for the recent past.
        /// </summary>
        private const int MostRemembered = 4096;

        private readonly Queue<DateTime> _served = new();
        private readonly Lock _gate = new();

        public void Served()
        {
            var now = timeProvider.GetUtcNow().UtcDateTime;
            lock (_gate)
            {
                _served.Enqueue(now);
                Prune(now);
                while (_served.Count > MostRemembered)
                {
                    _served.Dequeue();
                }
            }
        }

        public int? PerHour
        {
            get
            {
                var now = timeProvider.GetUtcNow().UtcDateTime;
                lock (_gate)
                {
                    Prune(now);
                    return _served.Count == 0 ? null : _served.Count;
                }
            }
        }

        private void Prune(DateTime now)
        {
            while (_served.Count > 0 && now - _served.Peek() > Window)
            {
                _served.Dequeue();
            }
        }
    }
}
