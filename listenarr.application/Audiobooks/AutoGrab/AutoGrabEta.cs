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
    /// When each book in the queue is expected to be reached.
    ///
    /// <para>
    /// A position says what order books are served in; it does not say when. Two
    /// thousand books numbered 1 to 2000 look the same whether the queue drains tonight
    /// or over a fortnight, so the number has to come from somewhere real.
    /// </para>
    ///
    /// <para>
    /// Two things set it. The pace, counted from books the runners have actually
    /// finished - which already includes however many runners there are, so it is not
    /// divided by them again. And the thank allowance, which no abook.link book can
    /// outrun however fast the rest go, and which comes back one thank at a time rather
    /// than in hourly lumps. Each book's ETA is the later of the two.
    /// </para>
    ///
    /// <para>
    /// The pace is the correction to a first version of this that assumed it. Grabbing
    /// was a timed run with no per-book cap, so that version projected every free
    /// release into the coming run and told two thousand books they would be fetched
    /// within the hour; measured, the queue was managing two books in twenty-seven
    /// minutes. There is no run to point at any more - a runner takes the next book the
    /// moment it is free - so the only question left is how fast they get through them.
    /// </para>
    /// </summary>
    public static class AutoGrabEta
    {
        /// <summary>
        /// The pace assumed before an hour of real work has been seen - deliberately
        /// slow, under anything measured on this library. An ETA that proves pessimistic
        /// is a better failure than one promising a book this afternoon and delivering it
        /// next week.
        /// </summary>
        public const int FallbackServedPerHour = 12;

        /// <summary>
        /// One expected time per candidate, in the order the queue serves them.
        /// </summary>
        /// <param name="needsThank">One flag per book, in the order the queue will take them.</param>
        /// <param name="now">The clock. The queue is always running, so this is the anchor.</param>
        /// <param name="servedPerHour">Books the runners finished in the last hour; null when none have.</param>
        /// <param name="thanksLeftThisHour">How much of the thank allowance is unspent right now.</param>
        /// <param name="thanksPerHour">The whole allowance, which is what each later hour brings.</param>
        public static IReadOnlyList<DateTime?> Project(
            IReadOnlyList<bool> needsThank,
            DateTime now,
            int? servedPerHour,
            int thanksLeftThisHour,
            int thanksPerHour)
        {
            var etas = new DateTime?[needsThank.Count];
            var pace = TimeSpan.FromHours(1) / Math.Max(1, servedPerHour ?? FallbackServedPerHour);
            var free = Math.Max(0, thanksLeftThisHour);
            var perHour = Math.Max(0, thanksPerHour);
            var thanked = 0;

            for (var index = 0; index < needsThank.Count; index++)
            {
                // Everything ahead of it is served first, at the pace the runners are
                // really going. The one at the front waits only for the next runner to
                // come free, which is one book's worth of pace.
                var byPace = now + (pace * (index + 1));

                if (!needsThank[index])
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
                    // The allowance comes back one thank at a time, not a hundred and
                    // twenty at once: the budget counts what was spent in the last sixty
                    // minutes, so a slot frees exactly when each thank turns an hour old.
                    //
                    // Modelling it as whole hourly buckets gave every one of the first
                    // hundred and twenty the same time - a column of "in 59m 59s" that
                    // said no more than "due now" did before it. Once the window is full
                    // the real rate is the allowance spread evenly across the hour.
                    var byAllowance = now + (TimeSpan.FromHours(1) / perHour * (thanked - free + 1));
                    etas[index] = byPace > byAllowance ? byPace : byAllowance;
                }
                else
                {
                    // Nothing is going to send it: an allowance of zero is not a slow
                    // queue, it is a stopped one, and "in 4h" would say otherwise.
                    etas[index] = null;
                }

                thanked++;
            }

            return etas;
        }
    }
}
