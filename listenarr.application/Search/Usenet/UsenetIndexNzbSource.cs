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

namespace Listenarr.Application.Search.Usenet
{
    /// <summary>
    /// Writes the NZB for a release the index answered with, at the moment it is sent.
    /// </summary>
    public sealed class UsenetIndexNzbSource(
        INewsServer server,
        INewsServerSettingsStore settingsStore,
        UsenetIndexSearch search)
    {
        public async Task<byte[]> WriteAsync(UsenetIndexLocator locator, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(locator);

            var release = (await search.FindAsync(locator.SearchString, ct))
                .FirstOrDefault(found => string.Equals(found.Poster, locator.Poster, StringComparison.Ordinal))
                ?? throw new NewsServerException("The index no longer holds this release.");

            var settings = await settingsStore.ReadAsync(ct);
            if (!settings.HasServer)
            {
                throw new NewsServerException(
                    "This release is in the index, and no news server is entered to read its articles from.");
            }

            await using var session = await server.OpenAsync(settings, ct);
            return await UsenetIndexSearch.WriteNzbAsync(session, locator.Group, release, ct);
        }
    }
}
