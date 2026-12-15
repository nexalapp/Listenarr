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
using Listenarr.Infrastructure.FoundBooks.Workers;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Application.FoundBooks
{
    /// <summary>Which edition of a book the files are, and which rows are looked at for it.</summary>
    [Trait("Name", "FoundBookEditionFinderTests")]
    [Trait("Category", "FoundBooks")]
    public sealed class FoundBookEditionFinderTests : BaseTests
    {
        [Fact]
        public void WithTheNarratorHeard_TheNearestEditionWins_IfNearerThanTheOneMatched()
        {
            var editions = new[] { ("B00UKSHALE", 0.004), ("B00OTHER01", 0.05) };

            Assert.Equal("B00UKSHALE", FoundBookEditionFinder.Choose(editions, narratorHeard: true, currentGap: 0.40));
            Assert.Null(FoundBookEditionFinder.Choose(editions, narratorHeard: true, currentGap: 0.001));
            Assert.Null(FoundBookEditionFinder.Choose([("B00FAR0001", 0.30)], narratorHeard: true, currentGap: 0.40));
        }

        [Fact]
        public void WithNoNarratorHeard_OnlyALoneEditionWithinTwoPercentWins()
        {
            Assert.Equal("B00ONLY001", FoundBookEditionFinder.Choose([("B00ONLY001", 0.01), ("B00OTHER01", 0.06)], narratorHeard: false, currentGap: 0.2));
            Assert.Null(FoundBookEditionFinder.Choose([("B00ONE0001", 0.01), ("B00TWO0001", 0.015)], narratorHeard: false, currentGap: 0.2));
            Assert.Null(FoundBookEditionFinder.Choose([("B00ONLY001", 0.01)], narratorHeard: false, currentGap: 0.01));
        }

        [Theory]
        [InlineData("Blood Money: Jane Whitefield, Book 5", "Blood Money")]
        [InlineData("Deep Down (A Jack Reacher short story)", "Deep Down")]
        [InlineData("Reaper Man", "Reaper Man")]
        public void TheTitleIsLookedForUnderTheNameItGoesBy(string catalogued, string name) =>
            Assert.Equal(name, FoundBookEditionFinder.MainName(catalogued));

        private static FoundBook Row(string narrator = "disagrees", string length = "agrees", string heard = "agrees", string standing = "confirmed", FoundBookLibraryStatus library = FoundBookLibraryStatus.New) => new()
        {
            State = FoundBookState.Pending,
            LibraryStatus = library,
            MatchAsin = "B09LZ43N8W",
            IdentityStanding = standing,
            IdentityChecksJson = FoundBookIdentityService.Serialize(
            [
                new FoundBookCheck(FoundBookCheckKeys.Names, FoundBookCheckOutcome.Agrees, ""),
                new FoundBookCheck(FoundBookCheckKeys.Length, Outcome(length), ""),
                new FoundBookCheck(FoundBookCheckKeys.Heard, Outcome(heard), ""),
                new FoundBookCheck(FoundBookCheckKeys.Narrator, Outcome(narrator), "")
            ])
        };

        private static FoundBookCheckOutcome Outcome(string name) => name switch
        {
            "agrees" => FoundBookCheckOutcome.Agrees,
            "disagrees" => FoundBookCheckOutcome.Disagrees,
            "partly" => FoundBookCheckOutcome.Partly,
            _ => FoundBookCheckOutcome.Unknown
        };

        [Fact]
        public void TheRightBookReadBySomebodyElseOrRunningOff_IsLookedAt()
        {
            Assert.True(FoundBookEditionBackgroundService.WrongRecording(Row()));
            Assert.True(FoundBookEditionBackgroundService.WrongRecording(Row(narrator: "unknown", length: "disagrees")));
            Assert.True(FoundBookEditionBackgroundService.WrongRecording(Row(narrator: "unknown", length: "partly")));
        }

        [Fact]
        public void TheWrongBook_ABookTheLibraryWaitsFor_AndTheRightRecording_AreNot()
        {
            Assert.False(FoundBookEditionBackgroundService.WrongRecording(Row(standing: "different-book")));
            Assert.False(FoundBookEditionBackgroundService.WrongRecording(Row(library: FoundBookLibraryStatus.Wanted)));
            Assert.False(FoundBookEditionBackgroundService.WrongRecording(Row(narrator: "agrees", length: "agrees")));
        }
    }
}
