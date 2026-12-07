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

using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Listenarr.Domain.Audiobooks.Discover;

namespace Listenarr.Application.Audiobooks.Discover
{
    /// <summary>
    /// Sections for a source that has none of its own: the genres the catalogue gives
    /// each book once it has been looked up.
    ///
    /// <para>
    /// A chart has categories and a forum has boards, and both say which one a book is
    /// in as they list it. A newsgroup says a subject, a poster, a date and a size.
    /// What a post is about is only known after the catalogue has been asked, so these
    /// sections are not places things are read from - everything is read into one
    /// stream - but shelves a book is put on afterwards.
    /// </para>
    ///
    /// <para>
    /// A book carries several genres and goes on one shelf: the first of the followed
    /// ones it belongs to, in the order they are followed. Listing it under each would
    /// count it twice on the tab and offer it twice to a run.
    /// </para>
    /// </summary>
    public static class GenreSections
    {
        /// <summary>
        /// What the catalogue did not know. Its own shelf, because "nobody sells this"
        /// is a fact about a post worth being able to look at - and to leave unfollowed.
        /// </summary>
        public static readonly DiscoverSelectedSection Uncatalogued = new("0", "Not in the catalogue");

        /// <summary>
        /// Offered before anything has been read, so there is something to follow: the
        /// catalogue's own names, taken from what it has returned for this library.
        /// </summary>
        public static readonly IReadOnlyList<string> Starters =
        [
            "Science Fiction", "Fantasy", "Horror", "Mystery", "Thriller & Suspense", "Action & Adventure",
            "Post-Apocalyptic", "Space Opera", "Dystopian", "Military", "Historical Fiction", "Literary Fiction",
            "Classics", "Romance", "Comedy & Humor", "Teen & Young Adult", "Children's Audiobooks",
            "Biographies & Memoirs", "History", "Science & Engineering", "Computers & Technology",
            "Business & Careers", "Health & Wellness", "Politics & Social Sciences",
        ];

        private const int MostOffered = 120;

        /// <summary>
        /// A genre's id. A number because a followed section's id is one, and made from
        /// the name because the catalogue gives a name and nothing else - the same name
        /// is the same shelf whenever it is seen.
        /// </summary>
        public static string IdOf(string genre)
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes((genre ?? string.Empty).Trim().ToLowerInvariant()));
            var number = BinaryPrimitives.ReadUInt64BigEndian(hash) % 1_000_000_000_000_000UL;
            return Math.Max(1UL, number).ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// The followed section a book is shown under, or null for none: one not yet
        /// looked up has no genre to go by, and one in no followed genre is not wanted.
        /// </summary>
        public static string? Shelve(DiscoverBook book, bool lookedUp, IReadOnlyList<DiscoverSelectedSection> followed)
        {
            ArgumentNullException.ThrowIfNull(book);
            ArgumentNullException.ThrowIfNull(followed);
            if (!lookedUp)
            {
                return null;
            }

            var genres = (book.Genres ?? []).Where(genre => !string.IsNullOrWhiteSpace(genre)).Select(IdOf).ToHashSet(StringComparer.Ordinal);
            return genres.Count == 0
                ? followed.FirstOrDefault(section => section.Id == Uncatalogued.Id)?.Id
                : followed.FirstOrDefault(section => genres.Contains(section.Id))?.Id;
        }

        /// <summary>What can be followed: every genre seen so far with how many books carry it, then the starters.</summary>
        public static IReadOnlyList<DiscoverSectionOption> Options(IEnumerable<DiscoverItem> items)
        {
            ArgumentNullException.ThrowIfNull(items);

            var lookedUp = items.Where(item => item.Enriched).ToList();
            var seen = lookedUp
                .SelectMany(item => (item.Book.Genres ?? []).Where(genre => !string.IsNullOrWhiteSpace(genre)).Select(genre => genre.Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
                .GroupBy(genre => genre, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(group => group.Count())
                .ThenBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
                .Take(MostOffered)
                .Select(group => new DiscoverSectionOption(IdOf(group.Key), group.Key, null, null, group.Count()))
                .ToList();

            var known = seen.Select(option => option.Id).ToHashSet(StringComparer.Ordinal);
            var uncatalogued = lookedUp.Count(item => (item.Book.Genres ?? []).All(string.IsNullOrWhiteSpace));
            return
            [
                .. seen,
                .. Starters.Where(genre => known.Add(IdOf(genre))).Select(genre => new DiscoverSectionOption(IdOf(genre), genre)),
                new DiscoverSectionOption(Uncatalogued.Id, Uncatalogued.Name, null, null, uncatalogued > 0 ? uncatalogued : null),
            ];
        }
    }
}
