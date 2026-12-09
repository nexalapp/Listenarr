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
using Listenarr.Domain.FoundBooks;

namespace Listenarr.Application.FoundBooks.Services
{
    /// <summary>
    /// Which found rows the catalogue has already been asked about, and by what.
    ///
    /// <para>
    /// The automatic match runs after every scan. A row the catalogue could not place
    /// was asked about again each hour, in the same words, for the same answer: on
    /// 2026-12-09 that was 122 rows and twenty-four minutes a scan, for nothing. A row
    /// is remembered by what it was asked by - its title, its author, what was heard -
    /// so it is asked again exactly when one of those changes, and the listener hearing
    /// it is the usual reason.
    /// </para>
    /// <para>
    /// Kept for the life of the process and no longer. A restart asks once more, which
    /// is how a matcher that has learned something gets to every row without anything
    /// having to remember to clear this.
    /// </para>
    /// </summary>
    public sealed class FoundBookMatchMemory
    {
        private readonly ConcurrentDictionary<int, string> _asked = new();

        public bool AlreadyAsked(FoundBook row) =>
            _asked.TryGetValue(row.Id, out var by) && string.Equals(by, AskedBy(row), StringComparison.Ordinal);

        public void Remember(FoundBook row) => _asked[row.Id] = AskedBy(row);

        private static string AskedBy(FoundBook row) =>
            string.Join('\u001f', row.DetectedAsin, row.DetectedTitle, row.DetectedAuthor, row.HeardTitle, row.HeardAuthor, row.HeardNarrator);
    }
}
