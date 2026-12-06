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

using Microsoft.Extensions.Logging;

namespace Listenarr.Application.Audiobooks.Suggestions
{
    public sealed partial class SuggestionReleaseService
    {
        /// <summary>
        /// Saves a check's answer, and beside it what each indexer said.
        ///
        /// <para>
        /// The answer keeps one sentence - "no confident match from A, B" - which names
        /// who answered and loses who failed, and is overwritten by the next check. The
        /// rows are the same facts kept apart: the indexer that had the book, the ones
        /// that answered without it, the ones that did not answer. An indexer the check
        /// never reached, because an earlier one matched, gets none.
        /// </para>
        /// </summary>
        private async Task<SuggestionRelease> SaveCheckedAsync(
            SuggestionRelease release,
            IReadOnlyList<string> asked,
            IReadOnlyList<string> answered,
            string query,
            CancellationToken cancellationToken)
        {
            await store.SaveAsync(release, cancellationToken);
            if (indexAsks is null || asked.Count == 0)
            {
                return release;
            }

            try
            {
                await indexAsks.RecordAsync(
                    ReleaseIndexLedger.FromSearch(
                        release.Asin,
                        asked,
                        answered,
                        release.Status == SuggestionReleaseStatus.Found ? release.IndexerName : null,
                        query,
                        DateTime.UtcNow),
                    cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException and not StackOverflowException)
            {
                // The answer is saved. A missing row costs one more question, not a book.
                logger.LogWarning(ex, "Could not record which indexers were asked about {Asin}", release.Asin);
            }

            return release;
        }
    }
}
