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
    /// A position says what order books are sent in; it does not say when. Two thousand
    /// books numbered 1 to 2000 look the same whether the queue drains tonight or over a
    /// fortnight, so the number has to come from somewhere real.
    /// </para>
    ///
    /// <para>
    /// Three things set it, and nothing else. The run, because the queue only moves while
    /// one is going; the pace, measured from books that have actually left the queue; and
    /// the thank allowance, which no abook.link book can outrun however fast the rest go.
    /// Each book's ETA is the later of what the pace allows and what the allowance allows.
    /// </para>
    ///
    /// <para>
    /// The pace is the correction to a first version of this that assumed it. A run has
    /// no per-book cap, so that version projected every free release into the coming run
    /// and told two thousand books they would be fetched within the hour. What a run
    /// really does is add one book at a time, each waiting on its own search behind the
    /// same indexer lanes everything else uses: measured here, two books in the first
    /// twenty-seven minutes of a run. The queue page was out by two orders of magnitude.
    /// </para>
    /// </summary>
    public static class AutoGrabEta
    {
        /// <summary>
        /// The pace assumed before an hour of real adds has been seen - deliberately slow,
        /// a touch under the four an hour measured on this library while a run was walking
        /// its list. An ETA that proves pessimistic is a better failure than one promising
        /// a book this afternoon and delivering it next week.
        /// </summary>
        public const int FallbackGrabsPerHour = 3;

        /// <summary>
        /// One expected send time per candidate, in the plan's own order.
        ///
        /// <para>
        /// Null throughout when nothing is going to run — auto-grab switched off, or the
        /// background loops not running at all — because a time would be a promise nothing
        /// is keeping. Null for a book needing a thank when the allowance is zero, for the
        /// same reason: that queue is not moving, and "in 4h" would say it was.
        /// </para>
        /// </summary>
        /// <param name="candidates">The plan's candidates, in the order a run takes them.</param>
        /// <param name="runningSince">When the run now in progress began, or null when none is.</param>
        /// <param name="nextRunAt">When the next run starts, or null when none will.</param>
        /// <param name="now">The clock, for a run already under way.</param>
        /// <param name="grabsPerHour">Books seen to leave the queue in the last hour; null when none have.</param>
        /// <param name="thanksLeftThisHour">How much of the thank allowance is unspent right now.</param>
        /// <param name="thanksPerHour">The whole allowance, which is what each later hour brings.</param>
        public static IReadOnlyList<DateTime?> Project(
            IReadOnlyList<AutoGrabCandidate> candidates,
            DateTime? runningSince,
            DateTime? nextRunAt,
            DateTime now,
            int? grabsPerHour,
            int thanksLeftThisHour,
            int thanksPerHour)
        {
            var etas = new DateTime?[candidates.Count];

            // A run already walking the list is the one that will reach these books, so
            // the clock starts now. Only when none is going does the next run set it.
            var start = runningSince is not null ? now : nextRunAt;
            if (start is not { } from)
            {
                return etas;
            }

            var pace = TimeSpan.FromHours(1) / Math.Max(1, grabsPerHour ?? FallbackGrabsPerHour);
            var free = Math.Max(0, thanksLeftThisHour);
            var perHour = Math.Max(0, thanksPerHour);
            var thanked = 0;

            for (var index = 0; index < candidates.Count; index++)
            {
                // Everything ahead of it has to be sent first, at the pace the queue is
                // really going.
                var byPace = from + (pace * index);

                if (!candidates[index].NeedsThank)
                {
                    etas[index] = byPace;
                    continue;
                }

                if (thanked < free)
                {
                    etas[index] = byPace;
                }
                else if (perHour > 0)
                {
                    // Every further hour brings a whole allowance, and this book is in
                    // the (hour + 1)th of them - unless the pace is slower still, in
                    // which case the pace is what it waits on.
                    var byAllowance = from.AddHours(1 + ((thanked - free) / perHour));
                    etas[index] = byPace > byAllowance ? byPace : byAllowance;
                }

                thanked++;
            }

            return etas;
        }
    }
}
