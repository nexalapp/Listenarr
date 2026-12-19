using System.Net.Http.Headers;
using System.Text.Json;

namespace Listenarr.Infrastructure.Notifications.MediaServers
{
    /// <summary>A Plex library that holds music-shaped items: artists, albums, tracks.</summary>
    public sealed record PlexSection(string Key, string Title, IReadOnlyList<string> Locations);

    /// <summary>One track as Plex holds it: the file it reads and the album it belongs to.</summary>
    public sealed record PlexTrack(string File, string AlbumRatingKey);

    /// <summary>
    /// The four calls the refresh needs, against Plex's own HTTP API.
    ///
    /// <para>
    /// Plex's <c>file=</c> filter on a section's tracks matches any part of the path, so a
    /// book is found by the tail it shares with Listenarr's path (<c>Author/Book</c>)
    /// whatever either side mounts the library at. That is what lets the setting be an
    /// address and a token, with no path mapping to get wrong.
    /// </para>
    /// </summary>
    public sealed class PlexClient(HttpClient httpClient)
    {
        public async Task<IReadOnlyList<PlexSection>> GetMusicSectionsAsync(
            string serverUrl,
            string token,
            CancellationToken cancellationToken)
        {
            using var document = await GetJsonAsync(serverUrl, token, "/library/sections", cancellationToken);
            var sections = new List<PlexSection>();
            if (!TryGetArray(document.RootElement, "Directory", out var directories))
            {
                return sections;
            }

            foreach (var directory in directories.EnumerateArray())
            {
                // Audiobook libraries are music libraries in Plex: type "artist".
                if (!string.Equals(GetString(directory, "type"), "artist", StringComparison.Ordinal))
                {
                    continue;
                }

                var locations = new List<string>();
                if (directory.TryGetProperty("Location", out var locationArray)
                    && locationArray.ValueKind == JsonValueKind.Array)
                {
                    foreach (var location in locationArray.EnumerateArray())
                    {
                        var path = GetString(location, "path");
                        if (!string.IsNullOrWhiteSpace(path))
                        {
                            locations.Add(path);
                        }
                    }
                }

                var key = GetString(directory, "key");
                if (!string.IsNullOrWhiteSpace(key))
                {
                    sections.Add(new PlexSection(key, GetString(directory, "title") ?? key, locations));
                }
            }

            return sections;
        }

        public async Task<IReadOnlyList<PlexTrack>> FindTracksAsync(
            string serverUrl,
            string token,
            string sectionKey,
            string pathFragment,
            CancellationToken cancellationToken)
        {
            var path = $"/library/sections/{Uri.EscapeDataString(sectionKey)}/all?type=10&file={Uri.EscapeDataString(pathFragment)}";
            using var document = await GetJsonAsync(serverUrl, token, path, cancellationToken);
            var tracks = new List<PlexTrack>();
            if (!TryGetArray(document.RootElement, "Metadata", out var items))
            {
                return tracks;
            }

            foreach (var item in items.EnumerateArray())
            {
                var album = GetString(item, "parentRatingKey");
                if (string.IsNullOrWhiteSpace(album)
                    || !item.TryGetProperty("Media", out var media)
                    || media.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var medium in media.EnumerateArray())
                {
                    if (!medium.TryGetProperty("Part", out var parts) || parts.ValueKind != JsonValueKind.Array)
                    {
                        continue;
                    }

                    foreach (var part in parts.EnumerateArray())
                    {
                        var file = GetString(part, "file");
                        if (!string.IsNullOrWhiteSpace(file))
                        {
                            tracks.Add(new PlexTrack(file, album));
                        }
                    }
                }
            }

            return tracks;
        }

        /// <summary>Scan one folder of a section, so new, moved and removed files are seen.</summary>
        public async Task ScanPathAsync(
            string serverUrl,
            string token,
            string sectionKey,
            string serverPath,
            CancellationToken cancellationToken)
        {
            var path = $"/library/sections/{Uri.EscapeDataString(sectionKey)}/refresh?path={Uri.EscapeDataString(serverPath)}";
            await SendAsync(HttpMethod.Get, serverUrl, token, path, cancellationToken);
        }

        /// <summary>Scan a whole section: the fallback when a folder's server path is unknown.</summary>
        public async Task ScanSectionAsync(
            string serverUrl,
            string token,
            string sectionKey,
            CancellationToken cancellationToken)
        {
            var path = $"/library/sections/{Uri.EscapeDataString(sectionKey)}/refresh";
            await SendAsync(HttpMethod.Get, serverUrl, token, path, cancellationToken);
        }

        /// <summary>
        /// Re-read one album's metadata. A scan reconciles paths but keeps an existing
        /// album's title; this is the call that makes Plex read the new tags.
        /// </summary>
        public async Task RefreshItemAsync(
            string serverUrl,
            string token,
            string ratingKey,
            CancellationToken cancellationToken)
        {
            var path = $"/library/metadata/{Uri.EscapeDataString(ratingKey)}/refresh";
            await SendAsync(HttpMethod.Put, serverUrl, token, path, cancellationToken);
        }

        private async Task<JsonDocument> GetJsonAsync(
            string serverUrl,
            string token,
            string path,
            CancellationToken cancellationToken)
        {
            using var request = CreateRequest(HttpMethod.Get, serverUrl, token, path);
            using var response = await httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

            // Plex wraps every answer in a MediaContainer. Return a document rooted at it.
            return document.RootElement.TryGetProperty("MediaContainer", out var container)
                ? JsonDocument.Parse(container.GetRawText())
                : JsonDocument.Parse("{}");
        }

        private async Task SendAsync(
            HttpMethod method,
            string serverUrl,
            string token,
            string path,
            CancellationToken cancellationToken)
        {
            using var request = CreateRequest(method, serverUrl, token, path);
            using var response = await httpClient.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
        }

        private static HttpRequestMessage CreateRequest(HttpMethod method, string serverUrl, string token, string path)
        {
            var request = new HttpRequestMessage(method, serverUrl.TrimEnd('/') + path);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Add("X-Plex-Token", token);
            request.Headers.Add("X-Plex-Client-Identifier", "listenarr");
            request.Headers.Add("X-Plex-Product", "Listenarr");
            return request;
        }

        private static bool TryGetArray(JsonElement element, string name, out JsonElement array)
        {
            if (element.ValueKind == JsonValueKind.Object
                && element.TryGetProperty(name, out array)
                && array.ValueKind == JsonValueKind.Array)
            {
                return true;
            }

            array = default;
            return false;
        }

        private static string? GetString(JsonElement element, string name)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
            {
                return null;
            }

            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                _ => null
            };
        }
    }
}
