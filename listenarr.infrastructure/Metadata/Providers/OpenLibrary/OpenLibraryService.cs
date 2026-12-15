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
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.Metadata.Providers.OpenLibrary
{
    public class OpenLibraryService : IOpenLibraryService
    {
        private readonly HttpClient _httpClient;
        private readonly ILogger<OpenLibraryService> _logger;
        private const string BaseUrl = "https://openlibrary.org";

        public OpenLibraryService(HttpClient httpClient, ILogger<OpenLibraryService> logger)
        {
            _httpClient = httpClient;
            _logger = logger;
            // Open Library asks API users to say who they are.
            if (!_httpClient.DefaultRequestHeaders.UserAgent.Any())
            {
                _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("Listenarr/1.0 (+https://github.com/Listenarrs/Listenarr)");
            }
        }

        public async Task<List<string>> GetIsbnsForTitleAsync(string title, string? author = null)
        {
            try
            {
                var searchResponse = await SearchBooksAsync(title, author, 20); // Get more results for better ISBN coverage
                var isbns = new List<string>();

                foreach (var book in searchResponse.Docs.Where(book => book.Isbn != null))
                {
                    foreach (var cleanIsbn in book.Isbn!.Select(isbn => isbn.Replace("-", "").Replace(" ", "")).Where(i => !string.IsNullOrEmpty(i) && (i.Length == 10 || i.Length == 13)))
                    {
                        isbns.Add(cleanIsbn);
                    }
                }

                return isbns.Distinct().ToList();
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ex is not OutOfMemoryException && ex is not StackOverflowException)
            {
                _logger.LogError(ex, "Error getting ISBNs for title: {Title}", title);
                return new List<string>();
            }
        }

        public async Task<OpenLibrarySearchResponse> SearchBooksAsync(string title, string? author = null, int limit = 10)
        {
            try
            {
                // Build a normalized 'q' query for OpenLibrary to improve matching.
                // Normalize title and author into tokens (preserve alphanumerics and hyphens like 'sg-1').
                var qParts = new List<string>();
                if (!string.IsNullOrWhiteSpace(title))
                {
                    var nt = NormalizeForOpenLibrary(title);
                    if (!string.IsNullOrEmpty(nt)) qParts.Add(nt);
                }
                if (!string.IsNullOrWhiteSpace(author))
                {
                    var na = NormalizeForOpenLibrary(author);
                    if (!string.IsNullOrEmpty(na)) qParts.Add(na);
                }

                var searchParams = new List<string>();
                // Join with a space, not "+". Uri.EscapeDataString encodes "+" as %2B, so a
                // plus-joined query reaches OpenLibrary as literal plus characters and matches
                // nothing ("radicalized%2Bcory%2Bdoctorow" -> 0 results, "radicalized cory
                // doctorow" -> 6). NormalizeForOpenLibrary also joins its tokens with "+", so
                // undo that here as well.
                var q = qParts.Any()
                    ? string.Join(" ", qParts).Replace("+", " ")
                    : string.Empty;
                if (!string.IsNullOrEmpty(q))
                {
                    searchParams.Add($"q={Uri.EscapeDataString(q)}");
                }
                else
                {
                    // Fallback to title param if normalization yields nothing
                    if (!string.IsNullOrEmpty(title))
                        searchParams.Add($"title={Uri.EscapeDataString(title)}");
                    if (!string.IsNullOrEmpty(author))
                        searchParams.Add($"author={Uri.EscapeDataString(author)}");
                }

                searchParams.Add($"limit={limit}");

                // Request specific fields to optimize response
                var fields = new[]
                {
                    "key", "title", "author_name", "author_key", "first_publish_year",
                    "isbn", "publisher", "cover_i", "edition_count", "language", "subject"
                };
                searchParams.Add($"fields={string.Join(",", fields)}");

                var queryString = string.Join("&", searchParams);
                var url = $"{BaseUrl}/search.json?{queryString}";

                _logger.LogInformation("Searching OpenLibrary: {Url}", LogRedaction.SanitizeUrl(url));

                var response = await _httpClient.GetAsync(url);
                response.EnsureSuccessStatusCode();

                var jsonContent = await response.Content.ReadAsStringAsync();
                var searchResponse = JsonSerializer.Deserialize<OpenLibrarySearchResponse>(jsonContent);

                return searchResponse ?? new OpenLibrarySearchResponse();
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ex is not OutOfMemoryException && ex is not StackOverflowException)
            {
                _logger.LogError(ex, "Error searching OpenLibrary for title: {Title}, author: {Author}", LogRedaction.SanitizeText(title), LogRedaction.SanitizeText(author));
                return new OpenLibrarySearchResponse();
            }
        }

        /// <summary>
        /// The narrated editions of a book. One search for the work and one read of its
        /// editions, a second apart at least across every caller, because Open Library is a
        /// volunteer service that asks API users to keep to about one request a second.
        /// </summary>
        public async Task<IReadOnlyList<OpenLibraryAudioEdition>> GetAudioEditionsAsync(string title, string author, CancellationToken cancellationToken = default)
        {
            try
            {
                await PaceAsync(cancellationToken);
                var search = await SearchBooksAsync(title, author, 1);
                var work = search.Docs.FirstOrDefault()?.Key;
                if (string.IsNullOrWhiteSpace(work) || !work.StartsWith("/works/", StringComparison.Ordinal))
                {
                    return [];
                }

                await PaceAsync(cancellationToken);
                using var response = await _httpClient.GetAsync($"{BaseUrl}{work}/editions.json?limit=100", cancellationToken);
                response.EnsureSuccessStatusCode();
                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
                if (!document.RootElement.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
                {
                    return [];
                }

                return [.. entries.EnumerateArray().Select(ReadAudioEdition).Where(edition => edition != null).Select(edition => edition!)];
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ex is not OutOfMemoryException && ex is not StackOverflowException)
            {
                _logger.LogWarning(ex, "Could not read Open Library's editions of {Title}", LogRedaction.SanitizeText(title));
                return [];
            }
        }

        private static readonly SemaphoreSlim Pace = new(1, 1);
        private static DateTime _lastRequest = DateTime.MinValue;

        private static async Task PaceAsync(CancellationToken cancellationToken)
        {
            await Pace.WaitAsync(cancellationToken);
            try
            {
                var wait = _lastRequest.AddSeconds(1) - DateTime.UtcNow;
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, cancellationToken);
                }

                _lastRequest = DateTime.UtcNow;
            }
            finally
            {
                Pace.Release();
            }
        }

        /// <summary>An edition that is a recording - read by someone, or on an audio format - or null.</summary>
        internal static OpenLibraryAudioEdition? ReadAudioEdition(JsonElement entry)
        {
            string? Text(string name) => entry.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            List<string> Texts(string name) => entry.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
                ? [.. value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!)]
                : [];

            var narrators = Texts("contributions")
                .Select(c => Regex.Match(c, @"^\s*(?<name>.+?)\s*\((?:narrator|reader|read by)\)\s*$", RegexOptions.IgnoreCase))
                .Where(m => m.Success)
                .Select(m => m.Groups["name"].Value.Trim())
                .ToList();
            var format = Text("physical_format");
            var audio = narrators.Count > 0
                || (format != null && Regex.IsMatch(format, @"audio|cassette|\bcd\b|mp3", RegexOptions.IgnoreCase));
            if (!audio || Text("key") is not { } key)
            {
                return null;
            }

            var described = string.Join(" ", new[] { Text("edition_name"), Text("title"), Text("subtitle") }.Where(t => t != null));
            bool? unabridged = Regex.IsMatch(described, @"\bunabridged\b", RegexOptions.IgnoreCase) ? true
                : Regex.IsMatch(described, @"\babridged\b", RegexOptions.IgnoreCase) ? false
                : null;
            return new OpenLibraryAudioEdition(
                key,
                Text("title"),
                narrators,
                Texts("publishers").FirstOrDefault(),
                Text("publish_date"),
                Texts("isbn_13").FirstOrDefault() ?? Texts("isbn_10").FirstOrDefault(),
                format,
                unabridged);
        }

        // Normalize a title/author for OpenLibrary 'q' parameter by extracting tokens that
        // are alphanumeric or contain hyphens (e.g. 'sg-1'), then join with '+'
        private static string NormalizeForOpenLibrary(string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return string.Empty;
            var lower = input.ToLowerInvariant();
            // Extract tokens: letters, digits, and hyphens
            var matches = Regex.Matches(lower, @"[a-z0-9\-]+");
            var tokens = new List<string>();
            foreach (var v in matches.Select(m => m.Value.Trim('-')).Where(v => !string.IsNullOrEmpty(v)))
            {
                tokens.Add(v);
            }
            return string.Join("+", tokens);
        }
    }
}
