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
using System.Collections.Concurrent;

namespace Listenarr.Infrastructure.Library.Suggestions.Workers
{
    /// <summary>
    /// What every running check is doing, held in memory for the queue page.
    ///
    /// <para>
    /// There is nothing to persist here: a step is only interesting while it is
    /// happening, and a check that was running when the process stopped is not running
    /// now. The dictionary is bounded by how many checks may run at once (the check
    /// concurrency ceiling, at most sixteen), and <see cref="End"/> removes each entry,
    /// so it cannot grow. A stale entry would still be dropped by the sweep below, in
    /// case a check is killed between <see cref="Begin"/> and <see cref="End"/>.
    /// </para>
    /// </summary>
    public sealed class CheckProgress(TimeProvider timeProvider) : ICheckProgress
    {
        /// <summary>
        /// How long an entry survives without moving. Well past the slowest real check -
        /// six indexers, a post read in full and an NZB resolved - so this only ever
        /// catches an entry whose check died without saying so.
        /// </summary>
        private static readonly TimeSpan Stale = TimeSpan.FromMinutes(10);

        private sealed record Entry(
            string Asin,
            string Title,
            string? SourceKey,
            string Step,
            string? Detail,
            DateTime StartedAt,
            DateTime StepAt,
            int IndexersAsked,
            int IndexersTotal);

        private readonly ConcurrentDictionary<string, Entry> _live = new(StringComparer.OrdinalIgnoreCase);

        public void Begin(string asin, string title, string? sourceKey)
        {
            if (string.IsNullOrWhiteSpace(asin))
            {
                return;
            }

            var now = timeProvider.GetUtcNow().UtcDateTime;
            _live[asin] = new Entry(asin, title ?? string.Empty, sourceKey, CheckSteps.Starting, null, now, now, 0, 0);
            Sweep(now);
        }

        public void Step(string asin, string step, string? detail = null)
        {
            if (string.IsNullOrWhiteSpace(asin) || string.IsNullOrWhiteSpace(step))
            {
                return;
            }

            // A step for a book nobody began is dropped rather than invented: the page
            // would otherwise show a row with no start time and no title.
            _live.TryGetValue(asin, out var current);
            if (current is null)
            {
                return;
            }

            _live[asin] = current with
            {
                Step = step,
                Detail = detail,
                StepAt = timeProvider.GetUtcNow().UtcDateTime
            };
        }

        public void Indexers(string asin, int asked, int total)
        {
            if (string.IsNullOrWhiteSpace(asin))
            {
                return;
            }

            _live.TryGetValue(asin, out var current);
            if (current is null)
            {
                return;
            }

            _live[asin] = current with { IndexersAsked = asked, IndexersTotal = total };
        }

        public void End(string asin)
        {
            if (!string.IsNullOrWhiteSpace(asin))
            {
                _live.TryRemove(asin, out _);
            }
        }

        public IReadOnlyList<CheckProgressEntry> Snapshot()
        {
            var now = timeProvider.GetUtcNow().UtcDateTime;
            Sweep(now);
            return
            [
                .. _live.Values
                    .OrderBy(entry => entry.StartedAt)
                    .Select(entry => new CheckProgressEntry(
                        entry.Asin,
                        entry.Title,
                        entry.SourceKey,
                        entry.Step,
                        entry.Detail,
                        entry.StartedAt,
                        entry.StepAt,
                        entry.IndexersAsked,
                        entry.IndexersTotal))
            ];
        }

        private void Sweep(DateTime now)
        {
            foreach (var pair in _live)
            {
                if (now - pair.Value.StepAt > Stale)
                {
                    _live.TryRemove(pair.Key, out _);
                }
            }
        }
    }
}
