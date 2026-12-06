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

using Listenarr.Application.Audiobooks.Suggestions;
using Microsoft.AspNetCore.Mvc;

namespace Listenarr.Api.Features.Library
{
    /// <summary>
    /// Which index has been asked about which book, and what it said.
    ///
    /// <para>
    /// The question this answers is the one an added index raises: which of the books
    /// already looked for has it never been asked about. A release's own row cannot
    /// say - it keeps how the last attempt ended, in a sentence - so the answer used to
    /// be "ask about all of them again".
    /// </para>
    /// </summary>
    [ApiController]
    [Route("api/v{version:apiVersion}/autograb/indexes")]
    [Tags("AutoGrab")]
    public sealed class ReleaseIndexCoverageController(
        IReleaseIndexCoverageService coverage,
        IReleaseIndexAskRepository asks) : ControllerBase
    {
        /// <summary>Every index, and how many releases it has given each answer about.</summary>
        [HttpGet]
        public async Task<ActionResult<IReadOnlyList<ReleaseIndexCoverage>>> Get(CancellationToken cancellationToken) =>
            Ok(await coverage.SummariseAsync(cancellationToken));

        /// <summary>
        /// The releases behind one figure. <paramref name="answer"/> is one of the stored
        /// answers, or <c>NeverAsked</c> for the releases the index has no record for.
        /// </summary>
        [HttpGet("releases")]
        public async Task<ActionResult<IReadOnlyList<ReleaseIndexCoverageRow>>> Releases(
            [FromQuery] string index,
            [FromQuery] string kind = ReleaseIndexAskKinds.Resolve,
            [FromQuery] string answer = ReleaseIndexCoverageService.NeverAsked,
            [FromQuery] int limit = 200,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(index))
            {
                return BadRequest(new { message = "Name the index." });
            }

            return Ok(await coverage.ListAsync(kind, index.Trim(), answer, limit, cancellationToken));
        }

        /// <summary>Everything recorded for one release, by its key.</summary>
        [HttpGet("release/{key}")]
        public async Task<ActionResult<IReadOnlyList<ReleaseIndexAsk>>> ForRelease(
            string key, CancellationToken cancellationToken) =>
            Ok(await asks.GetForReleaseAsync(key.Trim(), cancellationToken));
    }
}
