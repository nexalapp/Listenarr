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
    /// Keeps the news server settings in a file of their own beside the database.
    ///
    /// <para>
    /// Not a column of the application settings, on purpose: that row is handed to the
    /// browser whole and written back whole by the settings page, and a login has no
    /// business making that round trip - nor being overwritten by a page that loaded
    /// before it was entered. The password in the file is the protected form; the file
    /// is still made readable by its owner alone.
    /// </para>
    /// </summary>
    public sealed class FileNewsServerSettingsStore(IApplicationPathService paths) : INewsServerSettingsStore
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly string _path = paths.ResolveFromConfig("news-server.json");
        private NewsServerSettings? _known;

        public async Task<NewsServerSettings> ReadAsync(CancellationToken ct = default)
        {
            if (_known is { } known)
            {
                return known;
            }

            await _gate.WaitAsync(ct);
            try
            {
                return _known ??= await LoadAsync(ct);
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task SaveAsync(NewsServerSettings settings, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(settings);
            await _gate.WaitAsync(ct);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);

                // Written beside itself and moved into place, so a crash leaves the old
                // settings or the new ones and never half of either.
                var writing = _path + ".writing";
                await File.WriteAllTextAsync(writing, JsonSerializer.Serialize(Stored.From(settings), Json), ct);
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(writing, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }

                File.Move(writing, _path, overwrite: true);
                _known = settings;
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task<NewsServerSettings> LoadAsync(CancellationToken ct)
        {
            if (!File.Exists(_path))
            {
                return NewsServerSettings.Empty;
            }

            try
            {
                var stored = JsonSerializer.Deserialize<Stored>(await File.ReadAllTextAsync(_path, ct), Json);
                return stored?.ToSettings() ?? NewsServerSettings.Empty;
            }
            catch (JsonException)
            {
                // A file that cannot be read is no settings, which is also what switches
                // the reading off: nothing is contacted on the strength of a damaged file.
                return NewsServerSettings.Empty;
            }
        }

        private sealed record Stored(
            string? Host, int? Port, bool? UseTls, string? Username, string? ProtectedPassword, string? Group, bool? Indexing)
        {
            public static Stored From(NewsServerSettings settings) =>
                new(settings.Host, settings.Port, settings.UseTls, settings.Username, settings.ProtectedPassword, settings.Group, settings.Indexing);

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
