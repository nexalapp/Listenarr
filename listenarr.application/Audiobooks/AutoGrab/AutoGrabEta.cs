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
    /// When each book in the grab queue is expected to be sent.
    ///
    /// <para>
    /// A position alone says what order things happen in, not when: two thousand books
    /// numbered 1 to 2000 look the same whether the queue drains tonight or over a
    /// fortnight. The projection is built from the two things that actually pace a run,
    /// and from nothing else.
    /// </para>
    ///
    /// <para>
    /// The first is the run itself: auto-grab works the list on an interval, so nothing
    /// moves before the next run whatever its position. The second is the thank
    /// allowance. A Newznab release is free, and a run sends every free release it has —
    /// so they all share one ETA, which is the honest answer rather than a staircase
    /// invented to look busy. An abook.link post spends one of a rationed allowance per
    /// hour, and when the allowance is gone the run defers the rest and carries on down
    /// the list, so the books behind it wait for the hours it takes the allowance to
    /// come back round.
    /// </para>
    /// </summary>
    public static class AutoGrabEta
    {
        /// <summary>
        /// One expected send time per candidate, in the plan's own order.
        ///
        /// <para>
        /// Null throughout when nothing is going to run — auto-grab switched off, or the
        /// background loops not running at all — because a time would be a promise
        /// nothing is keeping. Null for a book needing a thank when the allowance is
        /// zero, for the same reason: that queue is not moving, and "in 4h" would say
        /// it was.
        /// </para>
        /// </summary>
        /// <param name="candidates">The plan's candidates, in the order a run takes them.</param>
        /// <param name="nextRunAt">When the next run starts, or null when none will.</param>
        /// <param name="thanksLeftThisHour">How much of the allowance is unspent right now.</param>
        /// <param name="thanksPerHour">The whole allowance, which is what each later hour brings.</param>
        public static IReadOnlyList<DateTime?> Project(
            IReadOnlyList<AutoGrabCandidate> candidates,
            DateTime? nextRunAt,
            int thanksLeftThisHour,
            int thanksPerHour)
        {
            var etas = new DateTime?[candidates.Count];
            if (nextRunAt is not { } start)
            {
                return etas;
            }

            var free = Math.Max(0, thanksLeftThisHour);
            var perHour = Math.Max(0, thanksPerHour);
            var thanked = 0;

            for (var index = 0; index < candidates.Count; index++)
            {
                if (!candidates[index].NeedsThank)
                {
                    etas[index] = start;
                    continue;
                }

                if (thanked < free)
                {
                    // Inside what is already allowed: the next run sends it.
                    etas[index] = start;
                }
                else if (perHour > 0)
                {
                    // Every further hour brings a whole allowance, and this book is in
                    // the (hour + 1)th of them.
                    etas[index] = start.AddHours(1 + ((thanked - free) / perHour));
                }

                thanked++;
            }

            return etas;
        }
    }
}
