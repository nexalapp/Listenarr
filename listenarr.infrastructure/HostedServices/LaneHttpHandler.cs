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
using System.Net;

namespace Listenarr.Infrastructure.HostedServices
{
    /// <summary>
    /// Holds a named HTTP client to a lane's limit.
    ///
    /// <para>
    /// A handler rather than a guard in the service, because the limit belongs to the
    /// host and not to any one caller: every request through the client is covered,
    /// including the ones a redirect or a retry policy makes, and no workflow has to
    /// remember to ask.
    /// </para>
    /// <para>
    /// A refusal is a 429 with no body. Every caller here already reads the status code
    /// and treats a failure as "ask again later", which is exactly what a full lane
    /// means - and an exception would have been read as the host being down.
    /// </para>
    /// </summary>
    public sealed class LaneHttpHandler(ILaneRegistry lanes, string key, TimeSpan wait) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var lane = await lanes.TryAcquireAsync(key, wait, cancellationToken);
            if (lane is null)
            {
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                {
                    RequestMessage = request,
                    ReasonPhrase = $"The {key} lane stayed full for {wait}."
                };
            }

            // The default completion option buffers the body before this returns, so the
            // place is held for the whole request and not merely for its headers.
            return await base.SendAsync(request, cancellationToken);
        }
    }
}
