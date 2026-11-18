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

namespace Listenarr.Application.Audiobooks.Suggestions
{
    /// <summary>
    /// What names a suggested book while it is being checked and grabbed.
    ///
    /// <para>
    /// An ASIN where the book has one, and something else where it does not. Audible is
    /// one catalogue among several: a post on abook.link carries a title, an author and an
    /// NZB, and none of the work of fetching it needs Amazon to have heard of it. The
    /// check itself proves the point - its query is built from the title and authors, and
    /// the ASIN is never sent to an indexer.
    /// </para>
    ///
    /// <para>
    /// Measured on this instance when the rule was "no ASIN, no queue": of 868 books the
    /// Newly posted boards offered, 607 had none and were dropped before anything looked
    /// at them - "The Running Man [M4B]", "Tarzan and the Golden Lion [Read by David
    /// Stifel]", "Cannibal [with Sean Ellis]". Those are ordinary postings whose titles
    /// carry a format or a narrator, not books nobody holds.
    /// </para>
    ///
    /// <para>
    /// A real ASIN is returned unchanged, so every row already stored keeps answering to
    /// the same key. Everything else is prefixed, and a prefix cannot collide with an
    /// ASIN because an ASIN has no colon in it.
    /// </para>
    /// </summary>
    public static class SuggestionKey
    {
        /// <summary>The key for a suggested book.</summary>
        public static string For(SuggestedBook book) =>
            book is null
                ? string.Empty
                : For(book.Asin, book.Isbn, book.Link, book.Title, book.Authors);

        /// <summary>
        /// The key from the parts, strongest identifier first: the ASIN, then the ISBN,
        /// then the post's own address, and failing all of those the title and authors -
        /// which is what the check would search on anyway.
        /// </summary>
        public static string For(
            string? asin,
            string? isbn,
            string? link,
            string? title,
            IReadOnlyList<string>? authors)
        {
            if (asin is { Length: > 0 } && !string.IsNullOrWhiteSpace(asin))
            {
                return asin.Trim();
            }

            if (!string.IsNullOrWhiteSpace(isbn))
            {
                return "isbn:" + new string(isbn.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
            }

            // The post's address. Stable for as long as the post is, which is longer than
            // the book stays in a Newly posted board.
            if (!string.IsNullOrWhiteSpace(link))
            {
                return "link:" + Digest(link.Trim());
            }

            if (string.IsNullOrWhiteSpace(title))
            {
                return string.Empty;
            }

            var who = string.Join(
                ' ',
                (authors ?? [])
                    .Where(author => !string.IsNullOrWhiteSpace(author))
                    .Select(author => author.Trim())
                    .OrderBy(author => author, StringComparer.OrdinalIgnoreCase));

            return "book:" + Digest(title.Trim() + "\u001f" + who);
        }

        /// <summary>True for a key this code derived rather than a catalogue's own id.</summary>
        public static bool IsDerived(string? key) =>
            key is not null && key.Contains(':', StringComparison.Ordinal);

        private static string Digest(string value)
        {
            var hash = SHA1.HashData(Encoding.UTF8.GetBytes(value.ToLowerInvariant()));
            return Convert.ToHexString(hash)[..16].ToLowerInvariant();
        }
    }
}
