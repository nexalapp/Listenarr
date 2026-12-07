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
using Listenarr.Application.Search.Usenet;

namespace Listenarr.Infrastructure.Search.Usenet
{
    /// <summary>
    /// The file the news server's login was kept in before the own index was a row of
    /// the indexer list: <c>news-server.json</c>, beside the database.
    ///
    /// <para>
    /// Read once, so that a login already entered is carried into the row and is not
    /// asked for again, and then removed: a second copy of a login is one that goes
    /// stale, and one nobody would think to delete.
    /// </para>
    /// </summary>
    public sealed class LegacyNewsServerFile(IApplicationPathService paths)
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
        private readonly string _path = paths.ResolveFromConfig("news-server.json");

        /// <summary>What the file holds, or null when there is no file or nothing in it to carry over.</summary>
        public async Task<NewsServerSettings?> ReadAsync(CancellationToken ct = default)
        {
            if (!File.Exists(_path))
            {
                return null;
            }

            try
            {
                var stored = JsonSerializer.Deserialize<Stored>(await File.ReadAllTextAsync(_path, ct), Json);
                return stored?.ToSettings() is { HasServer: true } settings ? settings : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        public void Remove() => File.Delete(_path);

        private sealed record Stored(
            string? Host, int? Port, bool? UseTls, string? Username, string? ProtectedPassword, string? Group, bool? Indexing)
        {
            public NewsServerSettings ToSettings() =>
                new(
                    Host?.Trim() ?? string.Empty,
                    Port is >= 1 and <= 65535 ? Port.Value : NewsServerSettings.DefaultTlsPort,
                    UseTls ?? true,
                    Username?.Trim() ?? string.Empty,
                    string.IsNullOrEmpty(ProtectedPassword) ? null : ProtectedPassword,
                    string.IsNullOrWhiteSpace(Group) ? NewsServerSettings.DefaultGroup : Group.Trim(),
                    (Indexing ?? false) && !string.IsNullOrWhiteSpace(Host));
        }
    }
}
