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
using System.Security.Cryptography;
using System.Text;
using Listenarr.Application.Search.Usenet;
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.Search.Providers.UsenetIndex
{
    /// <summary>
    /// Searches the own index by title, as any other indexer is searched.
    ///
    /// <para>
    /// What it can find is what a subject line says. A post whose subjects name the
    /// book is found by the title's words; a post under an obscured name - which is
    /// most of what the forum's members post - is not, and is reached the other way,
    /// through the forum post that gives its search string. Nothing here guesses at
    /// those.
    /// </para>
    ///
    /// <para>
    /// Only whole releases are offered. One the read has half reached would send a
    /// download that cannot finish, and the rest of it arrives as the read goes on.
    /// </para>
    /// </summary>
    public sealed class UsenetIndexSearchProvider(
        UsenetIndexSearch search,
        IUsenetIndexStore store,
        ILogger<UsenetIndexSearchProvider> logger) : IIndexerSearchProvider
    {
        private static readonly string[] AudioKinds = ["m4b", "mp3", "m4a", "flac", "opus"];

        public string IndexerType => UsenetIndexRow.Implementation;

        public async Task<List<IndexerSearchResult>> SearchAsync(
            Indexer indexer,
            string query,
            string? category = null,
            SearchRequest? request = null)
        {
            ArgumentNullException.ThrowIfNull(indexer);

            var cursor = await store.GetCursorAsync();
            var words = UsenetTitleQuery.Words(query, request?.Title, request?.Author);
            if (cursor is null || words.Count == 0)
            {
                return [];
            }

            var results = (await search.FindByWordsAsync(words))
                .Where(release => release.Complete)
                .Select(release => Result(indexer, cursor.Group, words, release))
                .ToList();
            logger.LogInformation(
                "The own index holds {Count} whole releases whose subjects carry the {Words} words asked for",
                results.Count, words.Count);
            return results;
        }

        private static IndexerSearchResult Result(
            Indexer indexer, string group, IReadOnlyList<string> words, IndexedRelease release)
        {
            var name = UsenetReleaseName.Of([.. release.Files.Select(file => file.Subject)]);
            var locator = new UsenetIndexLocator(group, string.Join(' ', words), release.Poster, release.Files[0].FirstArticle).ToUrl();

            // "Author - Title" is how most posters write it, and how the other usenet
            // indexers' titles are read; one that is not written so is all title.
            var parts = name.Split(" - ", 2, StringSplitOptions.TrimEntries);
            var kind = AudioKinds.FirstOrDefault(extension => release.Files.Any(
                file => file.Subject.Contains("." + extension, StringComparison.OrdinalIgnoreCase)));

            return new IndexerSearchResult
            {
                Id = "usenet-index:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(locator)))[..16],
                Title = name,
                Artist = parts.Length == 2 ? parts[0] : "Unknown Author",
                Album = parts.Length == 2 ? parts[1] : name,
                Category = "Audiobook",
                Size = release.Bytes,
                Files = release.Files.Count,
                Seeders = 0,
                Leechers = 0,
                NzbUrl = locator,
                DownloadType = "Usenet",
                Format = kind?.ToUpperInvariant() ?? string.Empty,
                Quality = kind?.ToUpperInvariant(),
                PublishedDate = release.PostedUtc.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
                Source = indexer.Name,
                IndexerId = indexer.Id,
                IndexerImplementation = indexer.Implementation,
            };
        }
    }
}
