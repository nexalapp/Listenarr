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
using Microsoft.Extensions.Caching.Memory;

namespace Listenarr.Application.Metadata.Audible
{
    /// <summary>
    /// Asking Audible which author a name means, and remembering the answer.
    /// </summary>
    public partial class AudibleService
    {
        /// <summary>
        /// How long one author's lookup is reused. An author's ASIN and portrait do not
        /// change in a day, and the same names recur constantly: a library of six
        /// thousand books holds about eighteen hundred authors, so adding books in bulk
        /// asks Audible the same question over and over.
        /// </summary>
        private static readonly TimeSpan AuthorLookupLifetime = TimeSpan.FromHours(12);

        /// <summary>
        /// And how long "no such author" is reused. Shorter, because a name that fails
        /// today may be a catalogue gap rather than a fiction - but long enough that a
        /// bulk add does not pay for the same miss a hundred times.
        /// </summary>
        private static readonly TimeSpan AuthorMissLifetime = TimeSpan.FromHours(1);

        /// <summary>
        /// Lookup a single author by name using the Audible /author endpoint and return basic info (ASIN + image if available).
        /// </summary>
        public virtual async Task<AuthorLookupItem?> LookupAuthorAsync(string author, string region = "us")
        {
            // Cached, because the same names are asked for over and over.
            //
            // One lookup is a paginated Audible search and then a second call for the
            // portrait, queued two at a time behind every other Audible call the process
            // makes and retried whenever one times out. Adding a book used to do this for
            // each of its authors before it could commit: measured on the live instance
            // that was around ten minutes a book, and it held the acquisition queue to
            // eight an hour while the thank allowance it was supposedly pacing against sat
            // untouched at 0 of 120. The add no longer asks at all, but the catalogue
            // refresh and author monitoring still walk the library's authors, and a run of
            // books by one author gives the same answer every time.
            if (_cache == null || string.IsNullOrWhiteSpace(author))
            {
                return await _authorLookupWorkflow.LookupAuthorAsync(author, region);
            }

            var key = $"audible:author:{region}:{author.Trim().ToLowerInvariant()}";
            if (_cache.TryGetValue(key, out AuthorLookupItem? cached))
            {
                return cached;
            }

            var found = await _authorLookupWorkflow.LookupAuthorAsync(author, region);
            _cache.Set(key, found, found == null ? AuthorMissLifetime : AuthorLookupLifetime);
            return found;
        }

        /// <summary>
        /// Lookup a single author by ASIN using the Audible /author/{asin} endpoint.
        /// </summary>
        public virtual async Task<AuthorLookupItem?> GetAuthorByAsinAsync(string authorAsin, string region = "us")
        {
            return await _authorLookupWorkflow.GetAuthorByAsinAsync(authorAsin, region);
        }

        private async Task<List<AuthorLookupItem>> LookupAuthorItemsAsync(string author, string region = "us", string? language = null)
        {
            return await _authorLookupWorkflow.LookupAuthorItemsAsync(author, region, language);
        }
    }
}
