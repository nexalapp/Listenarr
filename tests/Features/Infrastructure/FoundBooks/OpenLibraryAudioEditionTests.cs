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
using Listenarr.Application.FoundBooks.Services;
using Listenarr.Domain.FoundBooks;
using Listenarr.Infrastructure.Metadata.Providers.OpenLibrary;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Infrastructure.FoundBooks
{
    /// <summary>
    /// Open Library as the record of a recording no catalogue sells. The listings are the
    /// ones it returned on 2026-12-15 for Reaper Man, trimmed to the fields that are read.
    /// </summary>
    [Trait("Name", "OpenLibraryAudioEditionTests")]
    [Trait("Category", "FoundBooks")]
    public sealed class OpenLibraryAudioEditionTests : BaseTests
    {
        private static OpenLibraryAudioEdition? Read(string json) =>
            OpenLibraryService.ReadAudioEdition(JsonDocument.Parse(json).RootElement);

        [Fact]
        public void AnAudioEdition_IsReadWithItsNarratorPublisherAndWhetherItIsAbridged()
        {
            var edition = Read("""
                {"key": "/books/OL9654329M", "title": "Reaper Man (Discworld Novels)", "physical_format": "Audio cassette",
                 "publishers": ["ISIS Audio Books"], "publish_date": "April 1998", "isbn_13": ["9780753100196"], "isbn_10": ["0753100193"],
                 "contributions": ["Nigel Planer (Narrator)"], "edition_name": "Unabridged edition"}
                """)!;

            Assert.Equal(["Nigel Planer"], edition.Narrators);
            Assert.Equal("ISIS Audio Books", edition.Publisher);
            Assert.Equal("9780753100196", edition.Isbn);
            Assert.True(edition.Unabridged);
        }

        [Theory]
        [InlineData("""{"key": "/books/OL1M", "title": "Comes the Blind Fury", "physical_format": "Audio CD", "contributions": ["Tanya Eby (Narrator)"], "edition_name": "Abridged edition"}""", false)]
        [InlineData("""{"key": "/books/OL2M", "title": "Reaper Man", "physical_format": "Audio CD", "contributions": ["Nigel Planer (Narrator)"]}""", null)]
        public void WhetherItIsAbridged_IsOnlyWhatTheListingSays(string json, bool? unabridged) =>
            Assert.Equal(unabridged, Read(json)!.Unabridged);

        [Fact]
        public void APrintEdition_IsNotARecording() =>
            Assert.Null(Read("""{"key": "/books/OL3M", "title": "Reaper Man", "physical_format": "Paperback", "publishers": ["Corgi"]}"""));

        [Fact]
        public void TheRecordingsPublicationFacts_GoOnTheRecord()
        {
            var metadata = new AudibleBookMetadata { Asin = "B09LZ43N8W", Title = "Reaper Man", Publisher = "Transworld Digital", PublishYear = "2022", PublishedDate = "2022-10-27" };
            var edition = new OpenLibraryAudioEdition("/books/OL9654329M", "Reaper Man", ["Nigel Planer"], "ISIS Audio Books", "April 1998", "9780753100196", "Audio cassette", true);

            FoundBookOpenLibraryEdition.Describe(metadata, FoundBookOpenLibraryEdition.Read(FoundBookOpenLibraryEdition.Serialize(edition))!);

            Assert.Equal("ISIS Audio Books", metadata.Publisher);
            Assert.Equal("1998", metadata.PublishYear);
            Assert.Null(metadata.PublishedDate);
            Assert.Equal(["9780753100196"], metadata.Isbn);
            // The book is still the catalogue's.
            Assert.Equal("B09LZ43N8W", metadata.Asin);
        }

        private static Dictionary<string, string> Outcomes(string names, string heard, string narrator) => new()
        {
            [FoundBookCheckKeys.Names] = names,
            [FoundBookCheckKeys.Length] = "unknown",
            [FoundBookCheckKeys.Heard] = heard,
            [FoundBookCheckKeys.Narrator] = narrator
        };

        private static FoundBook Listed(FoundBookCompleteness completeness = FoundBookCompleteness.Complete) => new()
        {
            State = FoundBookState.Pending,
            LibraryStatus = FoundBookLibraryStatus.New,
            Completeness = completeness,
            IdentityStanding = "confirmed",
            MatchEditionJson = """{"key":"/books/OL9654329M","narrators":["Nigel Planer"]}"""
        };

        [Theory]
        [InlineData("agrees", "agrees", "agrees", true)]
        [InlineData("agrees", "unknown", "agrees", true)]
        [InlineData("disagrees", "agrees", "agrees", true)]
        [InlineData("disagrees", "unknown", "agrees", false)]
        [InlineData("agrees", "agrees", "unknown", false)]
        [InlineData("agrees", "disagrees", "agrees", false)]
        public void AListedRecording_ImportsOnItsNarratorAndItsTitle_WithoutALength(string names, string heard, string narrator, bool imported)
        {
            var required = FoundBookAutoImportGate.Required(null);

            Assert.Equal(imported, FoundBookAutoImportGate.WhyNot(Listed(), Outcomes(names, heard, narrator), required, FoundBookAutoImportGate.LengthPlusTwo) == null);
        }

        [Fact]
        public void AListedRecording_MustBeCompleteByItsOwnNumbering_AndOnlyUnderTheLooserRule()
        {
            var required = FoundBookAutoImportGate.Required(null);
            var outcomes = Outcomes("agrees", "agrees", "agrees");

            Assert.NotNull(FoundBookAutoImportGate.WhyNot(Listed(FoundBookCompleteness.Unknown), outcomes, required, FoundBookAutoImportGate.LengthPlusTwo));
            Assert.NotNull(FoundBookAutoImportGate.WhyNot(Listed(), outcomes, required, FoundBookAutoImportGate.EveryNamedCheck));
        }
    }
}
