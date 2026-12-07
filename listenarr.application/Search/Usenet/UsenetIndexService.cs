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

using System.Text.RegularExpressions;

namespace Listenarr.Application.Search.Usenet
{
    /// <summary>The server as a page may see it: everything but the password.</summary>
    public sealed record NewsServerView(
        string Host, int Port, bool UseTls, string Username, bool HasPassword, string Group, bool Indexing);

    /// <remarks><c>Password</c>: A new password, or null or empty to keep the one already held.</remarks>
    public sealed record NewsServerUpdate(
        string? Host, int? Port, bool? UseTls, string? Username, string? Password, string? Group);

    public sealed record UsenetIndexStatus(
        string State,
        string? Problem,
        string? Group,
        long? Low,
        long? High,
        long? GroupLow,
        long? GroupHigh,
        double? Fraction,
        long ArticlesRead,
        long BytesRead,
        long Files,
        long StoreBytes,
        DateTime? ReadBackTo,
        bool ReadToTheStart,
        double? ArticlesPerSecond,
        DateTime? UpdatedUtc);

    public sealed record UsenetIndexView(NewsServerView Server, UsenetIndexStatus Status);

    /// <summary>What copying the download client's server came to: what was copied, or why nothing was.</summary>
    public sealed record NewsServerCopy(string? Problem, string? Note);

    /// <summary>
    /// What the settings page does with the index: enter the server, measure the group,
    /// switch the reading on and off.
    /// </summary>
    public sealed partial class UsenetIndexService(
        INewsServerSettingsStore settingsStore,
        ISecretProtector secrets,
        IUsenetIndexStore store,
        UsenetIndexProbe probe,
        UsenetIndexActivity activity,
        IDownloadClientNewsServerSource downloadClients)
    {
        [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.-]{0,252}$")]
        private static partial Regex HostName();

        [GeneratedRegex(@"^[a-z0-9][a-z0-9.+_-]{1,127}$")]
        private static partial Regex GroupName();

        public async Task<UsenetIndexView> GetAsync(CancellationToken ct = default)
        {
            var settings = await settingsStore.ReadAsync(ct);
            var cursor = await store.GetCursorAsync(ct);
            var size = await store.MeasureAsync(ct);
            var now = activity.Snapshot;

            double? fraction = cursor is not null && now.GroupLow is { } low && now.GroupHigh is { } high && high >= low
                ? Math.Clamp((double)(cursor.High - cursor.Low + 1) / (high - low + 1), 0, 1)
                : null;

            return new UsenetIndexView(
                View(settings),
                new UsenetIndexStatus(
                    settings.Indexing ? now.State : "off",
                    now.Problem,
                    cursor?.Group,
                    cursor?.Low,
                    cursor?.High,
                    now.GroupLow,
                    now.GroupHigh,
                    fraction,
                    cursor?.ArticlesRead ?? 0,
                    cursor?.BytesRead ?? 0,
                    size.Files,
                    size.StoreBytes,
                    cursor?.OldestPostedUtc,
                    cursor?.ReadToTheStart ?? false,
                    settings.Indexing ? now.ArticlesPerSecond : null,
                    cursor?.UpdatedUtc));
        }

        /// <summary>Saves the server. Returns why not, or null when it was saved.</summary>
        public async Task<string?> SaveServerAsync(NewsServerUpdate update, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(update);
            var current = await settingsStore.ReadAsync(ct);

            var host = (update.Host ?? current.Host).Trim();
            if (host.Length > 0 && !HostName().IsMatch(host))
            {
                return "That is not a server name: give the host alone, without a scheme or a port.";
            }

            var port = update.Port ?? current.Port;
            if (port is < 1 or > 65535)
            {
                return "The port must be between 1 and 65535.";
            }

            var group = (update.Group ?? current.Group).Trim().ToLowerInvariant();
            if (!GroupName().IsMatch(group))
            {
                return "That is not a newsgroup name.";
            }

            await settingsStore.SaveAsync(
                current with
                {
                    Host = host,
                    Port = port,
                    UseTls = update.UseTls ?? current.UseTls,
                    Username = (update.Username ?? current.Username).Trim(),
                    ProtectedPassword = string.IsNullOrEmpty(update.Password)
                        ? current.ProtectedPassword
                        : secrets.Protect(update.Password),
                    Group = group,
                    // A server taken away takes the reading with it.
                    Indexing = current.Indexing && host.Length > 0,
                },
                ct);
            return null;
        }

        /// <summary>
        /// Saves the server the download client already uses, in place of typing it in again.
        /// Done when the operator asks and at no other time.
        /// </summary>
        public async Task<NewsServerCopy> CopyFromDownloadClientAsync(CancellationToken ct = default)
        {
            var answer = await downloadClients.ReadAsync(ct);
            if (answer.Server is not { } server)
            {
                return new NewsServerCopy(answer.Problem ?? "The download client named no news server.", null);
            }

            var problem = await SaveServerAsync(
                new NewsServerUpdate(server.Host, server.Port, server.UseTls, server.Username, server.Password, null), ct);
            if (problem is not null)
            {
                return new NewsServerCopy($"{server.ClientName}'s server could not be used. {problem}", null);
            }

            var which = server.Of > 1 ? $"server {server.Number}, the first of the {server.Of} it uses" : "its news server";
            var spare = server.Connections > 0
                ? $" {server.ClientName} is set to hold {server.Connections} connections to it, and the index needs one more."
                : string.Empty;
            return new NewsServerCopy(null, $"Copied from {server.ClientName}: {which}.{spare}");
        }

        /// <summary>Switches the reading on or off. Returns why not, or null when it was done.</summary>
        public async Task<string?> SetIndexingAsync(bool indexing, CancellationToken ct = default)
        {
            var current = await settingsStore.ReadAsync(ct);
            if (indexing && !current.HasServer)
            {
                return "Enter the news server first.";
            }

            await settingsStore.SaveAsync(current with { Indexing = indexing }, ct);
            return null;
        }

        public async Task<UsenetIndexProbeResult> ProbeAsync(CancellationToken ct = default) =>
            await probe.RunAsync(await settingsStore.ReadAsync(ct), ct);

        /// <summary>Empties the index. Refused while it is being read, which would refill it at once.</summary>
        public async Task<string?> ClearAsync(CancellationToken ct = default)
        {
            if ((await settingsStore.ReadAsync(ct)).Indexing)
            {
                return "Switch the reading off before clearing the index.";
            }

            await store.ClearAsync(ct);
            activity.Cleared();
            return null;
        }

        private static NewsServerView View(NewsServerSettings settings) =>
            new(settings.Host, settings.Port, settings.UseTls, settings.Username, settings.HasPassword, settings.Group, settings.Indexing);
    }
}
