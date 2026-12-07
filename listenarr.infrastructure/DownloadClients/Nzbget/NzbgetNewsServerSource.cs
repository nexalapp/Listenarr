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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.DownloadClients.Nzbget
{
    /// <summary>
    /// The news server NZBGet downloads from, asked of NZBGet with the login the app
    /// already sends downloads with.
    ///
    /// <para>
    /// NZBGet is the only client asked: SABnzbd answers the same question with the
    /// password starred out, so with it there is nothing to copy.
    /// </para>
    /// </summary>
    internal sealed class NzbgetNewsServerSource(
        IServiceScopeFactory scopes,
        IHttpClientFactory httpClientFactory,
        ILogger<NzbgetNewsServerSource> logger) : IDownloadClientNewsServerSource
    {
        public async Task<DownloadClientNewsServerAnswer> ReadAsync(CancellationToken ct = default)
        {
            DownloadClientConfiguration? client;
            await using (var scope = scopes.CreateAsyncScope())
            {
                var clients = scope.ServiceProvider.GetRequiredService<IDownloadClientConfigurationRepository>();
                client = (await clients.GetAllAsync(ct)).FirstOrDefault(candidate =>
                    candidate.IsEnabled
                    && string.Equals(candidate.Type, DownloadClientTypes.Nzbget, StringComparison.OrdinalIgnoreCase));
            }

            if (client is null)
            {
                return new DownloadClientNewsServerAnswer(
                    null,
                    "No NZBGet download client is enabled to copy from. SABnzbd does not give out its servers' passwords, so with it the login has to be typed.");
            }

            IReadOnlyList<NzbgetNewsServer> servers;
            try
            {
                var reader = new NzbgetNewsServerReader(new NzbgetXmlRpcClient(httpClientFactory, DownloadClientTypes.Nzbget));
                servers = await reader.ReadAsync(client, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The kind of failure and no more: an answer that did arrive is a configuration,
                // and no part of one belongs in a log.
                logger.LogWarning(
                    "NZBGet client {Client} did not give out its configuration ({Failure})", client.Name, ex.GetType().Name);
                return new DownloadClientNewsServerAnswer(null, $"{client.Name} did not give out its configuration: {Why(ex)}");
            }

            return Choose(client.Name, servers);
        }

        /// <summary>
        /// The server to copy: the lowest level first, because that is the account NZBGet
        /// goes to for everything, and the higher ones are fill accounts it falls back on -
        /// often sold by the gigabyte, which is the wrong one to read a whole group from.
        /// </summary>
        internal static DownloadClientNewsServerAnswer Choose(string clientName, IReadOnlyList<NzbgetNewsServer> servers)
        {
            var inUse = servers
                .Where(server => server.Active && server.Host.Length > 0)
                .OrderBy(server => server.Level)
                .ThenBy(server => server.Number)
                .ToList();
            if (inUse.Count == 0)
            {
                return new DownloadClientNewsServerAnswer(null, $"{clientName} has no news server in use.");
            }

            var server = inUse[0];
            if (Starred(server.Password) || Starred(server.Username) || (server.Username.Length > 0 && server.Password.Length == 0))
            {
                return new DownloadClientNewsServerAnswer(
                    null,
                    $"{clientName} would not give out the server's password: the login this app has for it is a restricted one. Type the login instead.");
            }

            return new DownloadClientNewsServerAnswer(
                new DownloadClientNewsServer(
                    clientName,
                    server.Number,
                    inUse.Count,
                    server.Host,
                    server.Port,
                    server.Encrypted,
                    server.Username,
                    server.Password,
                    server.Connections),
                null);
        }

        private static bool Starred(string value) => value.Length > 0 && value.All(character => character == '*');

        private static string Why(Exception ex) => ex switch
        {
            HttpRequestException { StatusCode: { } status } => $"it answered HTTP {(int)status}.",
            HttpRequestException or TaskCanceledException => "it could not be reached.",
            _ => "its answer could not be read.",
        };
    }
}
