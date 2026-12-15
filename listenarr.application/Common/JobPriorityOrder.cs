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
using System.Text.Json;

namespace Listenarr.Application.Common
{
    /// <summary>
    /// The background jobs in the order a contended place is offered to them.
    ///
    /// <para>
    /// A rank, not two buckets. It began as two - finish a book before going looking for
    /// new ones - and that is still the shipped default, but the order is a setting now
    /// and a setting that only has two positions is not an order.
    /// </para>
    /// <para>
    /// A rank is global and contention is not: two jobs race only where they want the
    /// same thing, so ordering the cover-cache tidy against auto-grab changes nothing,
    /// they share no lane. The page shows each job's lanes beside its position so that
    /// is visible rather than implied.
    /// </para>
    /// <para>
    /// Unknown names are ignored and missing ones keep their shipped place, so a stored
    /// order survives a job being renamed, added or removed - it is advice about the
    /// jobs it names, not a complete list that has to be migrated.
    /// </para>
    /// </summary>
    public static class JobPriorityOrder
    {
        /// <summary>
        /// Where a job nobody has placed goes: after everything explicitly ordered, and
        /// among the unplaced in the order the build ships.
        /// </summary>
        private const int Unplaced = 1_000;

        /// <summary>
        /// The order the build ships: everything that finishes a book, then everything
        /// that goes looking for new ones. Within each, the order they were argued for -
        /// a book already downloading before one being searched for, and the sweep that
        /// has thousands of candidates last.
        /// </summary>
        internal static readonly string[] Default =
        [
            // Finishing: work that completes something already started.
            "DownloadMonitorService",
            "DirectDownloadService",
            "move.scan.handoff.recovery",
            "WantedBookBackfillBackgroundService",
            "AutoGrabBackgroundService",
            "AutomaticSearchService",
            "conversion",
            "tagging",
            "repair",
            "repair-2",
            "FoundBookScanBackgroundService",
            "found-listen",
            "found-editions",
            "MetadataRescanService",
            "quality-sweep",

            // Exploring: work that looks for books nobody has asked for yet.
            "ReleasePreparationBackgroundService",
            "AuthorMonitoringBackgroundService",
            "SeriesMonitoringBackgroundService",
            "SuggestionCatalogBackgroundService",
            "DiscoverBackgroundService",
            "SuggestionReleaseCheckBackgroundService"
        ];

        /// <summary>Reads a stored order; anything unreadable is no order at all.</summary>
        public static IReadOnlyList<string> Read(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return [];
            }

            try
            {
                return JsonSerializer.Deserialize<string[]>(json) is { } names
                    ? [.. names.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim())]
                    : [];
            }
            catch (JsonException)
            {
                return [];
            }
        }

        public static string Write(IEnumerable<string> order) =>
            JsonSerializer.Serialize(
                order?.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim()).ToArray()
                ?? []);

        /// <summary>
        /// The jobs in effect, most important first: what was stored, then everything it
        /// did not name in its shipped place.
        /// </summary>
        public static IReadOnlyList<string> Resolve(string? storedJson)
        {
            var stored = Read(storedJson);
            var placed = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var name in stored)
            {
                if (seen.Add(name))
                {
                    placed.Add(name);
                }
            }

            foreach (var name in Default)
            {
                if (seen.Add(name))
                {
                    placed.Add(name);
                }
            }

            return placed;
        }

        /// <summary>
        /// This job's place, lower first. A job nobody has heard of sorts after the ones
        /// that are known rather than ahead of them, so adding a worker never silently
        /// gives it the run of the machine.
        /// </summary>
        public static int RankOf(string? workerName, string? storedJson)
        {
            if (string.IsNullOrWhiteSpace(workerName))
            {
                return Unplaced;
            }

            var order = Resolve(storedJson);
            for (var index = 0; index < order.Count; index++)
            {
                if (string.Equals(order[index], workerName, StringComparison.OrdinalIgnoreCase))
                {
                    return index;
                }
            }

            return Unplaced;
        }
    }
}
