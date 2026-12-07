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

using Listenarr.Application.Audiobooks.Discover;
using Listenarr.Domain.Audiobooks.Discover;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Application.Audiobooks.Discover
{
    /// <summary>
    /// Sections for a source that has none: a book is shelved by the genres the
    /// catalogue gave it, once, under the first followed one it carries.
    /// </summary>
    [Trait("Name", "GenreSectionsTests")]
    [Trait("Category", "Application")]
    public sealed class GenreSectionsTests : BaseTests
    {
        private static DiscoverSelectedSection Genre(string name) => new(GenreSections.IdOf(name), name);

        private static DiscoverBook Book(params string[] genres) => new() { Title = "A book", Genres = [.. genres] };

        [Fact]
        public void AGenresIdIsANumberAFollowedSectionMayCarry_AndTheSameForTheSameName()
        {
            var id = GenreSections.IdOf("Science Fiction");

            Assert.Equal(id, GenreSections.IdOf("  science fiction "));
            Assert.NotEqual(id, GenreSections.IdOf("Fantasy"));

            // The settings throw away a section whose id they do not recognise as one.
            var kept = DiscoverSettings.Sanitize(new DiscoverSelection(
                [Genre("Science Fiction"), GenreSections.Uncatalogued], 5));
            Assert.Equal([id, "0"], kept.Sections.Select(section => section.Id));
        }

        [Fact]
        public void ABookGoesOnOneShelf_TheFirstFollowedGenreItCarries()
        {
            var book = Book("Literature & Fiction", "Horror", "Science Fiction");

            Assert.Equal(
                GenreSections.IdOf("Science Fiction"),
                GenreSections.Shelve(book, lookedUp: true, [Genre("Science Fiction"), Genre("Horror")]));
            Assert.Equal(
                GenreSections.IdOf("Horror"),
                GenreSections.Shelve(book, lookedUp: true, [Genre("Horror"), Genre("Science Fiction")]));
        }

        [Fact]
        public void ABookInNoFollowedGenreIsNotShown_NorOneNobodyHasLookedUpYet()
        {
            Assert.Null(GenreSections.Shelve(Book("Romance"), lookedUp: true, [Genre("Horror")]));
            Assert.Null(GenreSections.Shelve(Book("Horror"), lookedUp: false, [Genre("Horror")]));
        }

        [Fact]
        public void WhatTheCatalogueDidNotKnowHasAShelfOfItsOwn_ShownOnlyWhenFollowed()
        {
            Assert.Null(GenreSections.Shelve(Book(), lookedUp: true, [Genre("Horror")]));
            Assert.Equal("0", GenreSections.Shelve(Book(), lookedUp: true, [Genre("Horror"), GenreSections.Uncatalogued]));

            // And a post still waiting on its lookup is not "unknown to the catalogue" yet.
            Assert.Null(GenreSections.Shelve(Book(), lookedUp: false, [GenreSections.Uncatalogued]));
        }

        [Fact]
        public void WhatCanBeFollowedIsWhatHasBeenSeen_WithHowMany_ThenTheStartersThenTheUnknown()
        {
            var options = GenreSections.Options(
            [
                new DiscoverItem { Enriched = true, Book = Book("Horror", "Occult") },
                new DiscoverItem { Enriched = true, Book = Book("Horror") },
                new DiscoverItem { Enriched = true, Book = Book() },
                new DiscoverItem { Enriched = false, Book = Book("Romance") },
            ]);

            Assert.Equal(("Horror", 2), (options[0].Name, options[0].Count));
            Assert.Equal(("Occult", 1), (options[1].Name, options[1].Count));
            Assert.Single(options, option => option.Name == "Horror");
            Assert.Contains(options, option => option.Name == "Science Fiction" && option.Count is null);
            Assert.Equal((GenreSections.Uncatalogued.Id, 1), (options[^1].Id, options[^1].Count));
            Assert.Equal(options.Count, options.Select(option => option.Id).Distinct().Count());
        }
    }
}
