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

using Listenarr.Application.Search.Usenet;
using Microsoft.AspNetCore.Mvc;

namespace Listenarr.Api.Features.UsenetIndex
{
    /// <summary>
    /// The index read from the operator's own news server: where the server is entered,
    /// the group measured, and the reading switched on and off.
    ///
    /// <para>
    /// The password goes in and never comes back out: what is returned says only
    /// whether one is held.
    /// </para>
    /// </summary>
    [ApiController]
    [Route("api/v{version:apiVersion}/usenet-index")]
    [Tags("Search")]
    public sealed class UsenetIndexController(UsenetIndexService index) : ControllerBase
    {
        [HttpGet]
        public async Task<ActionResult<UsenetIndexView>> Get(CancellationToken cancellationToken = default) =>
            Ok(await index.GetAsync(cancellationToken));

        [HttpPut("server")]
        public async Task<ActionResult<UsenetIndexView>> SaveServer(
            [FromBody] NewsServerUpdate request, CancellationToken cancellationToken = default)
        {
            if (request is null)
            {
                return BadRequest(new { message = "Say which news server." });
            }

            return await index.SaveServerAsync(request, cancellationToken) is { } problem
                ? BadRequest(new { message = problem })
                : Ok(await index.GetAsync(cancellationToken));
        }

        /// <summary>
        /// Takes the server and login from the NZBGet the app already sends downloads to,
        /// so they need not be typed. Asked for by a person; nothing does it unasked.
        /// </summary>
        [HttpPost("server/from-download-client")]
        public async Task<ActionResult<CopiedNewsServerResponse>> CopyServer(CancellationToken cancellationToken = default)
        {
            var copy = await index.CopyFromDownloadClientAsync(cancellationToken);
            return copy.Problem is { } problem
                ? Conflict(new { message = problem })
                : Ok(new CopiedNewsServerResponse(await index.GetAsync(cancellationToken), copy.Note ?? string.Empty));
        }

        /// <summary>
        /// Signs in, asks how big the group is and reads a small stretch of it, so the
        /// cost of reading all of it is known before it is asked for.
        /// </summary>
        [HttpPost("probe")]
        public async Task<ActionResult<UsenetIndexProbeResult>> Probe(CancellationToken cancellationToken = default) =>
            Ok(await index.ProbeAsync(cancellationToken));

        /// <summary>Starts or stops reading the group. Stopping keeps what has been read.</summary>
        [HttpPut("indexing")]
        public async Task<ActionResult<UsenetIndexView>> SetIndexing(
            [FromBody] IndexingSwitchRequest request, CancellationToken cancellationToken = default)
        {
            if (request is null)
            {
                return BadRequest(new { message = "Say whether the group is to be read." });
            }

            return await index.SetIndexingAsync(request.Enabled, cancellationToken) is { } problem
                ? BadRequest(new { message = problem })
                : Ok(await index.GetAsync(cancellationToken));
        }

        /// <summary>Empties the index. Refused while the reading is on.</summary>
        [HttpDelete]
        public async Task<ActionResult<UsenetIndexView>> Clear(CancellationToken cancellationToken = default) =>
            await index.ClearAsync(cancellationToken) is { } problem
                ? Conflict(new { message = problem })
                : Ok(await index.GetAsync(cancellationToken));

        /// <summary>The index as it now stands, and one line on what was copied from where.</summary>
        public sealed record CopiedNewsServerResponse(UsenetIndexView View, string Note);

        /// <param name="Enabled">True to read the group into the index.</param>
        public sealed record IndexingSwitchRequest(bool Enabled);
    }
}
