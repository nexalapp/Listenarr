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
using Listenarr.Application.FoundBooks.Services;
using Listenarr.Domain.FoundBooks;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Application.FoundBooks
{
    /// <summary>
    /// Files that are a recording of the matched book and not the recording the
    /// catalogue lists. The figures are row 5219's: "Reaper Man", 502 minutes, heard
    /// "read by Nigel Planer", and the only unabridged edition either region sells.
    /// </summary>
    [Trait("Name", "FoundBookEditionTests")]
    [Trait("Category", "FoundBooks")]
    public sealed class FoundBookEditionTests : BaseTests
    {
        private static AudibleBookMetadata TheEditionOnSale() => new()
        {
            Asin = "B09LZ43N8W",
            Title = "Reaper Man",
            Authors = ["Terry Pratchett"],
            Narrators = ["Sian Clifford", "Peter Serafinowicz", "Bill Nighy"],
            Runtime = 534
        };

        [Fact]
        public void AnotherReadersRecording_IsFiledUnderWhoReadsIt_AndHowLongItRuns()
        {
            var metadata = TheEditionOnSale();

            var another = FoundBookEdition.DescribeTheFiles(
                new FoundBook { HeardNarrator = "Nigel Planer", TotalDurationSeconds = 502 * 60 + 11 }, metadata);

            Assert.True(another);
            Assert.Equal(["Nigel Planer"], metadata.Narrators);
            Assert.Equal(502, metadata.Runtime);
            // What belongs to the book is the catalogue's still.
            Assert.Equal("B09LZ43N8W", metadata.Asin);
            Assert.Equal("Reaper Man", metadata.Title);
        }

        [Theory]
        // The same reader, heard as written or written down by ear.
        [InlineData("Bill Nighy")]
        [InlineData("Peter Serafinowitz")]
        // Nobody credited aloud.
        [InlineData(null)]
        public void TheEditionsOwnReader_OrNobodyHeard_LeavesTheRecordAsTheCatalogueHasIt(string? heard)
        {
            var metadata = TheEditionOnSale();

            // A different length under the same reader is as likely parts missing, and the
            // record's runtime is what would say so.
            var another = FoundBookEdition.DescribeTheFiles(new FoundBook { HeardNarrator = heard, TotalDurationSeconds = 300 * 60 }, metadata);

            Assert.False(another);
            Assert.Equal(["Sian Clifford", "Peter Serafinowicz", "Bill Nighy"], metadata.Narrators);
            Assert.Equal(534, metadata.Runtime);
        }

        [Fact]
        public void AnEditionThatNamesNoReader_IsGivenTheOneHeard_AndIsNotAnotherEdition()
        {
            var metadata = TheEditionOnSale();
            metadata.Narrators = [];

            var another = FoundBookEdition.DescribeTheFiles(new FoundBook { HeardNarrator = "David Suchet and Hugh Fraser", TotalDurationSeconds = 502 * 60 }, metadata);

            Assert.False(another);
            Assert.Equal(["David Suchet", "Hugh Fraser"], metadata.Narrators);
            Assert.Equal(534, metadata.Runtime);
        }
    }
}
