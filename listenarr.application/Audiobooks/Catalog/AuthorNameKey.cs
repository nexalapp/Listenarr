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

namespace Listenarr.Application.Audiobooks.Catalog
{
    /// <summary>
    /// One spelling of an author's name, so a book and the catalogue cache can be told
    /// they mean the same person.
    ///
    /// <para>
    /// Punctuation and case carry no meaning in a name typed into a tag or returned by a
    /// search - "Brandon Sanderson", "brandon  sanderson" and "Brandon Sanderson." are one
    /// author, and a lookup that misses because of a full stop costs a remote call. The
    /// repository has matched names this way since author ASINs existed; this is that same
    /// rule, moved somewhere both the store and the reader can reach it.
    /// </para>
    /// </summary>
    public static class AuthorNameKey
    {
        /// <summary>Letters, digits and single spaces, lower case. Empty for no name.</summary>
        public static string Of(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            var cleaned = new string(value
                .Where(character => char.IsLetterOrDigit(character) || char.IsWhiteSpace(character))
                .ToArray());
            var parts = cleaned.Split(
                new[] { ' ', '\t', '\n', '\r' },
                StringSplitOptions.RemoveEmptyEntries);

            return string.Join(' ', parts).ToLowerInvariant();
        }
    }
}
