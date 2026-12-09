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
    /// <summary>What a row's match is taken to claim, and how the verdict on it is kept.</summary>
    [Trait("Name", "FoundBookIdentityServiceTests")]
    [Trait("Category", "FoundBooks")]
    public sealed class FoundBookIdentityServiceTests : BaseTests
    {
        private static Audiobook Record(string asin = "B002V0POTO") => new()
        {
            Id = 14678,
            Asin = asin,
            Title = "Marker",
            Authors = ["Robin Cook"],
            Narrators = ["George Guidall"],
            Runtime = 968
        };

        [Fact]
        public void ARowWithNoMatchAndNoRecord_ClaimsNothing_AndIsNotJudged()
        {
            var row = new FoundBook { DetectedTitle = "Marker", TotalDurationSeconds = 58080 };

            Assert.Null(FoundBookIdentityService.ClaimFor(row, null));
            Assert.Null(FoundBookIdentityService.Judge(row, null));
        }

        [Fact]
        public void TheLibraryRecordTheScanPairedTheFilesWith_SpeaksWhenNoEditionWasChosen()
        {
            var row = new FoundBook { DetectedTitle = "Marker", DetectedAuthor = "Robin Cook", TotalDurationSeconds = 57720 };

            var claim = FoundBookIdentityService.ClaimFor(row, Record())!;
            var verdict = FoundBookIdentityService.Judge(row, Record())!;

            Assert.Equal("Marker", claim.Title);
            Assert.Equal(968 * 60, claim.RuntimeSeconds);
            Assert.Equal(["George Guidall"], claim.Narrators);
            Assert.Equal(FoundBookStanding.Likely, verdict.Standing);
        }

        [Fact]
        public void TheChosenEditionSpeaksFirst_AndTheSameEditionInTheLibraryFillsItsGaps()
        {
            var row = new FoundBook
            {
                DetectedTitle = "Marker",
                TotalDurationSeconds = 57720,
                MatchAsin = "B002V0POTO",
                MatchTitle = "Marker",
                MatchAuthor = "Robin Cook",
                // Asked, and the catalogue gave no length.
                MatchRuntimeSeconds = 0
            };

            var filled = FoundBookIdentityService.ClaimFor(row, Record())!;
            var alone = FoundBookIdentityService.ClaimFor(row, Record("B00ANOTHER1"))!;

            Assert.Equal(968 * 60, filled.RuntimeSeconds);
            Assert.Equal(["George Guidall"], filled.Narrators);
            // Another edition's length says nothing about this one.
            Assert.Null(alone.RuntimeSeconds);
            Assert.Empty(alone.Narrators);
        }

        [Fact]
        public void ChecksSurviveTheRow_AndAColumnThatIsNotWhatWasWrittenReadsAsNone()
        {
            var verdict = FoundBookIdentityService.Judge(
                new FoundBook { DetectedTitle = "Marker", DetectedAuthor = "Robin Cook", TotalDurationSeconds = 57720 }, Record())!;

            var stored = FoundBookIdentityService.Checks(FoundBookIdentityService.Serialize(verdict.Checks));

            Assert.Equal(["names", "length", "heard", "narrator"], stored.Select(check => check.Key));
            Assert.Equal(["agrees", "agrees", "unknown", "unknown"], stored.Select(check => check.Outcome));
            Assert.Empty(FoundBookIdentityService.Checks("{not json"));
            Assert.Empty(FoundBookIdentityService.Checks(null));
        }

        [Fact]
        public void NamesAreKeptWholeThroughTheRow()
        {
            var stored = FoundBookIdentityService.JoinNames(["Ray Porter", " Jr., Scott Brick ", ""]);

            Assert.Equal(["Ray Porter", "Jr., Scott Brick"], FoundBookIdentityService.SplitNames(stored));
            Assert.Null(FoundBookIdentityService.JoinNames([]));
        }
    }
}
