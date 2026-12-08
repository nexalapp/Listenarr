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

namespace Listenarr.Application.Search.AbookLink
{
    /// <summary>
    /// A forum topic as a search result. One place builds it, because two ask for it:
    /// the search, for each topic a query returned, and a release check that already
    /// knows which topic a book was listed from and has no need to search for it. Two
    /// builders would in time disagree about what a grab is handed.
    /// </summary>
    public static class AbookSearchResults
    {
        /// <summary>
        /// The result for a topic, or null when the topic is not something to grab: a
        /// request, a spot kept for an archive import, or a post that names no book.
        /// Offering one of those wastes a public "thanks" and resolves to nothing.
        ///
        /// <para>
        /// <paramref name="mustNameItsBook"/> is for a search, which has only the post
        /// to say what a hit is. A post already known to be a particular book's - the
        /// one that book was listed from - need not say so again in its body, and many
        /// do not: the subject line named it and the body is free text.
        /// </para>
        /// </summary>
        public static IndexerSearchResult? From(
            Indexer indexer, AbookSite site, AbookCandidate candidate, bool mustNameItsBook = true)
        {
            ArgumentNullException.ThrowIfNull(indexer);
            ArgumentNullException.ThrowIfNull(candidate);

            var post = candidate.Post;
            if (post.Outcome is AbookParseOutcome.NotARelease or AbookParseOutcome.ArchiveSpot
                || (mustNameItsBook && !post.HasIdentity))
            {
                return null;
            }

            return new IndexerSearchResult
            {
                Id = AbookSites.ResultId(site, candidate.TopicId),
                Title = BuildTitle(post, candidate.TopicTitle),
                Artist = post.Author ?? "Unknown",
                Album = post.Title ?? candidate.TopicTitle,
                Category = "Audiobook",
                Size = post.SizeBytes ?? 0,
                Files = post.FileCount ?? 0,
                Seeders = 0,
                Leechers = 0,

                // Deliberately no NZB link. The payload that yields one is behind a
                // public "thanks", so it is fetched when a grab is asked for and not
                // before - the topic reference is what a grab needs.
                NzbUrl = string.Empty,
                DownloadReference = AbookSites.Reference(site, candidate.TopicId),
                ResultUrl = AbookSites.TopicUrl(site, candidate.TopicId),
                SourceLink = AbookSites.TopicUrl(site, candidate.TopicId),

                DownloadType = "Usenet",
                Format = post.Format,
                Quality = post.Format,
                Narrator = post.Narrator,
                Publisher = post.Publisher,
                Asin = post.Asin,
                SeriesName = post.SeriesName,
                SeriesPosition = post.SeriesPosition,
                Description = post.SeriesName is { Length: > 0 }
                    ? $"{post.SeriesName} {post.SeriesPosition}".Trim()
                    : null,
                PublishedDate = post.Year?.ToString() ?? string.Empty,
                Source = indexer.Name,
                IndexerId = indexer.Id,
                IndexerImplementation = indexer.Implementation
            };
        }

        /// <summary>
        /// A title that reads the way the other sources' do, built from the parsed NFO
        /// rather than the obfuscated subject the release actually carries.
        /// </summary>
        private static string BuildTitle(AbookPost post, string fallback)
        {
            var parts = new List<string>();
            if (post.Author is { Length: > 0 }) parts.Add(post.Author);

            if (post.SeriesName is { Length: > 0 })
            {
                parts.Add(post.SeriesPosition is { Length: > 0 }
                    ? $"{post.SeriesName} {post.SeriesPosition}"
                    : post.SeriesName);
            }

            if (post.Title is { Length: > 0 }) parts.Add(post.Title);

            var title = string.Join(" - ", parts);
            if (title.Length == 0)
            {
                return fallback;
            }

            if (post.Year is { } year) title += $" ({year})";
            if (post.Format is { Length: > 0 }) title += $" [{post.Format}]";

            return title;
        }
    }
}
