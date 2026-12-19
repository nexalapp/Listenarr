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
using Listenarr.Application.Audiobooks.Covers;
using Microsoft.AspNetCore.Mvc;

namespace Listenarr.Api.Features.Library
{
    /// <summary>Which books to look for covers for, and whether to store what is found.</summary>
    /// <param name="AudiobookIds">The books to look for; empty or absent means every book without a cover.</param>
    /// <param name="Apply">False (the default) reports what would be stored and stores nothing.</param>
    /// <param name="Limit">The most books searched for in one call.</param>
    public sealed record AbookCoverRequest(IReadOnlyList<int>? AudiobookIds = null, bool Apply = false, int Limit = 50);

    public sealed partial class TaggingController
    {
        /// <summary>The most books one call may search the forum for.</summary>
        private const int MaxCoverSearches = 500;

        /// <summary>
        /// Look on abook.link for covers of books that have none. A book with a cover is
        /// skipped; with <c>apply</c> the cover found is stored on the record, and only if
        /// the record still has none when it is stored.
        /// </summary>
        /// <response code="200">One result per book looked for.</response>
        [HttpPost("covers/abook")]
        public async Task<IActionResult> FindAbookCovers(
            [FromBody] AbookCoverRequest request,
            [FromServices] IAbookCoverService covers,
            CancellationToken cancellationToken = default)
        {
            var limit = Math.Clamp(request.Limit, 1, MaxCoverSearches);
            var results = await covers.FillAsync(request.AudiobookIds, request.Apply, limit, cancellationToken);
            logger.LogInformation(
                "abook.link cover search over {Count} book(s), apply {Apply}: {Filled} filled, {Found} found",
                results.Count,
                request.Apply,
                results.Count(result => result.Outcome == AbookCoverOutcome.Filled),
                results.Count(result => result.Outcome == AbookCoverOutcome.Found));
            return Ok(results);
        }

        /// <summary>
        /// Queue putting the book's cover into those of its M4B files that carry none.
        /// Nothing else in any file changes, and a file with art keeps it.
        /// </summary>
        /// <response code="202">Queued.</response>
        /// <response code="404">No such audiobook.</response>
        /// <response code="409">Already queued, no cover, or no M4B files.</response>
        [HttpPost("audiobooks/{audiobookId:int}/cover")]
        public async Task<IActionResult> EmbedCover(int audiobookId, CancellationToken cancellationToken = default)
        {
            var result = await tagQueue.EnqueueCoverAsync(audiobookId, TagTrigger.Manual, cancellationToken);
            logger.LogInformation(
                "Cover write request for audiobook {AudiobookId}: {Outcome}",
                audiobookId,
                result.Outcome);
            return ToResponse(result);
        }
    }
}
