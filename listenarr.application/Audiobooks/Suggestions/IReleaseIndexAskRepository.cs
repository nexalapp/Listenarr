/*
 * Listenarr - Audiobook Management System
 * Copyright (C) 2024-2025 Robbie Davis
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

namespace Listenarr.Application.Audiobooks.Suggestions
{
    /// <summary>How many releases one index has given one answer about.</summary>
    public sealed record ReleaseIndexAnswerCount(string Kind, string IndexName, string Answer, int Releases, DateTime Latest);

    /// <summary>What each index has been asked about each release, and what it said.</summary>
    public interface IReleaseIndexAskRepository
    {
        /// <summary>
        /// Writes these over whatever is held for the same release, question and index,
        /// by <see cref="ReleaseIndexLedger.Merge"/>: something learned replaces what
        /// was there, and a record that nothing was learned does not erase an answer.
        /// </summary>
        Task RecordAsync(IReadOnlyCollection<ReleaseIndexAsk> asks, CancellationToken cancellationToken = default);

        /// <summary>Everything recorded for one release.</summary>
        Task<IReadOnlyList<ReleaseIndexAsk>> GetForReleaseAsync(string releaseKey, CancellationToken cancellationToken = default);

        /// <summary>Every row for one index and question, keyed by release.</summary>
        Task<IReadOnlyDictionary<string, ReleaseIndexAsk>> GetForIndexAsync(
            string kind, string indexName, CancellationToken cancellationToken = default);

        /// <summary>The count behind every figure on the coverage page.</summary>
        Task<IReadOnlyList<ReleaseIndexAnswerCount>> CountAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// For each release, how many of these indexes have any row at all for this
        /// question. A release short of the full count has an index that has never
        /// been asked about it.
        /// </summary>
        Task<IReadOnlyDictionary<string, int>> CountRecordedAsync(
            string kind, IReadOnlyCollection<string> indexNames, CancellationToken cancellationToken = default);
    }
}
