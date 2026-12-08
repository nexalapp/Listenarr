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
using Listenarr.Application.Search.AbookLink;
using Microsoft.Extensions.Logging;

namespace Listenarr.Application.Audiobooks.Suggestions
{
    /// <summary>
    /// The release of a book that was listed from a forum post: the post.
    ///
    /// <para>
    /// A book on the Newly posted tab is there because somebody posted it, and the tab
    /// knows which post. The check did not: it searched the forum for the book's title
    /// and author and looked for a hit it could be confident of - a search that returns
    /// fifty topics at most, for a title the catalogue lookup may have rewritten since
    /// the post was read. Measured 2026-12-08 on the 1,001 books the tab held: 586 were
    /// written down as "No confident match from Abook.link", each of them a book whose
    /// only reason for being on the page was a post at abook.link. Of the books the
    /// catalogue did not know, which keep the poster's own wording as their title, 379
    /// went unmatched and 44 matched.
    /// </para>
    ///
    /// <para>
    /// So the post is read by its number. That is one request where the search made up
    /// to four, and it cannot miss. Three things still send the check on to the ordinary
    /// search: a post this book has already failed on, one whose size could not be the
    /// recording, and one that names a different book.
    /// </para>
    ///
    /// <para>
    /// The last is narrower than the search's rule, on purpose. A book the catalogue did
    /// not know is the post - its title is the poster's own subject line - and there is
    /// nothing for the post to contradict. A book the catalogue did know was matched to
    /// it from that subject line alone, and that match can be wrong; the post's own
    /// title and author are the only second opinion there is, and a grab does not check
    /// identity afterwards. The ASIN a post declares is not held against the book here:
    /// the catalogue's is one store's number for one edition, a poster's is another, and
    /// holding a derived key to it is what turned 379 books away.
    /// </para>
    /// </summary>
    public sealed partial class SuggestionReleaseService
    {
        internal const string ListedPostDetail = "The post this book was listed from.";

        /// <summary>
        /// Written on a verdict of "nothing found" when the book's own post was looked
        /// at first. It is how the queue tells such a verdict from one given before the
        /// post was ever consulted - those are asked again, once, and without this they
        /// would be asked again for ever.
        /// </summary>
        public const string ListedPostTried = " The post it was listed from was read first and could not be used.";

        private async Task<SuggestionRelease?> FromThePostItWasListedAtAsync(
            string key,
            string title,
            IReadOnlyList<string> authors,
            string? seriesNumber,
            string? listedAt,
            IReadOnlyList<Indexer> enabled,
            ReleaseBlocklist blocked,
            int? runtimeMinutes,
            CancellationToken cancellationToken)
        {
            if (AbookTopicRef.FromUrl(listedAt) is not { } reference
                || enabled.FirstOrDefault(IsAbookLink) is not { } indexer
                || (reference.Site == AbookSite.Old ? abook : forums?.For(reference.Site)) is not { } forum)
            {
                return null;
            }

            progress?.Step(key, CheckSteps.Matching, indexer.Name);
            AbookBrowseResult topic;
            try
            {
                topic = await forum.GetTopicAsync(reference.Id, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ex is not OutOfMemoryException && ex is not StackOverflowException)
            {
                logger.LogWarning(ex, "Suggestion release check: could not read the post {Reference} a book was listed from", reference.Reference);
                return null;
            }

            if (!topic.Succeeded
                || topic.Candidates.Count == 0
                || AbookSearchResults.From(indexer, reference.Site, topic.Candidates[0], mustNameItsBook: false) is not { } result
                || blocked.IsBlocked(result.Title, result.Id, result.Size)
                || !SuggestionReleaseMatch.CouldBeTheRecording(result.Size, runtimeMinutes)
                || NamesAnotherBook(topic.Candidates[0].Post, key, title, authors, seriesNumber))
            {
                return null;
            }

            return new SuggestionRelease
            {
                Asin = key,
                Status = SuggestionReleaseStatus.Found,
                IndexerName = indexer.Name,
                ReleaseTitle = result.Title,
                SizeBytes = result.Size > 0 ? result.Size : null,
                ProtectedResult = secrets.Protect(JsonSerializer.Serialize(result)),
                Detail = ListedPostDetail,
                CheckedAt = DateTime.UtcNow
            };
        }

        /// <summary>
        /// Whether a post, by what it says of itself, is some other book than the one
        /// the catalogue matched its subject line to. A post that says nothing of itself
        /// contradicts nothing.
        /// </summary>
        internal static bool NamesAnotherBook(
            AbookPost post,
            string key,
            string title,
            IReadOnlyList<string> authors,
            string? seriesNumber) =>
            !SuggestionKey.IsDerived(key)
            && !SuggestionReleaseMatch.AsinMatches(post.Asin, key)
            && post.HasIdentity
            && !SuggestionReleaseMatch.AbookPostMatchesAllowingBranding(
                null, post.Title, post.Author, post.SeriesName, post.SeriesPosition, key, title, authors, seriesNumber);
    }
}
