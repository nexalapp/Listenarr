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
    /// How fast books are actually leaving the grab queue.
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
    /// Only successful adds count. A candidate deferred for want of a thank has not
    /// moved and must not read as throughput.
    /// </para>
    /// </summary>
    public interface IAutoGrabRate
    {
        /// <summary>One book has left the queue, now.</summary>
        void Added();

        /// <summary>
        /// How many left it in the last hour, or null when nothing has yet been seen to
        /// leave - which is not the same as a rate of zero and must not be projected from.
        /// </summary>
        int? PerHour { get; }
    }

    /// <inheritdoc />
    public sealed class AutoGrabRate(TimeProvider timeProvider) : IAutoGrabRate
    {
        private static readonly TimeSpan Window = TimeSpan.FromHours(1);

        /// <summary>
        /// A ceiling on what is remembered, so this cannot grow without bound if a run
        /// ever does go fast. Far above any rate measured here, and the oldest entries
        /// are the ones dropped, so the figure stays right for the recent past.
        /// </summary>
        private const int MostRemembered = 4096;

        private readonly Queue<DateTime> _added = new();
        private readonly Lock _gate = new();

        public void Added()
        {
            var now = timeProvider.GetUtcNow().UtcDateTime;
            lock (_gate)
            {
                _added.Enqueue(now);
                Prune(now);
                while (_added.Count > MostRemembered)
                {
                    _added.Dequeue();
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
                    return _added.Count == 0 ? null : _added.Count;
                }
            }
        }

        private void Prune(DateTime now)
        {
            while (_added.Count > 0 && now - _added.Peek() > Window)
            {
                _added.Dequeue();
            }
        }
    }
}
