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
using Listenarr.Application.FoundBooks.Contracts;
using Listenarr.Application.FoundBooks.Services;
using Listenarr.Domain.FoundBooks;
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Application.FoundBooks
{
    /// <summary>
    /// A regional catalogue lists the editions sold there and no others. The cases are
    /// the library's own: "Second Son" read by Kerry Shale is ASIN B005GWCXFM in the UK
    /// catalogue, and the US one answers nothing for that ASIN and offers the Dick Hill
    /// collection instead.
    /// </summary>
    [Trait("Name", "FoundBookRegionTests")]
    [Trait("Category", "FoundBooks")]
    public sealed class FoundBookRegionTests : BaseTests
    {
        private readonly Mock<IFoundBookCatalogueMatcher> _matcher = new();
        private readonly Mock<IFoundBookMatchService> _matches = new();
        private IFoundBookRepository _repository = null!;

        public override async Task InitializeAsync()
        {
            await base.InitializeAsync();
            _repository = _provider.GetRequiredService<IFoundBookRepository>();
            _matches
                .Setup(m => m.SetMatchAsync(It.IsAny<int>(), It.IsAny<FoundBookMatchChoice?>(), It.IsAny<CancellationToken>()))
                .Returns<int, FoundBookMatchChoice?, CancellationToken>(async (id, choice, ct) =>
                {
                    await _repository.UpdateAsync(id, r =>
                    {
                        r.MatchAsin = choice?.Asin;
                        r.MatchConfidence = choice?.Confidence;
                        r.MatchRegion = choice?.Region;
                    }, ct);
                    return await _repository.GetAsync(id, ct);
                });
        }

        [Theory]
        [InlineData("us", "us,uk")]
        [InlineData("uk", "uk,us")]
        [InlineData("DE", "de,us,uk")]
        [InlineData(null, "us,uk")]
        public void TheConfiguredCatalogueIsAskedFirst_ThenTheOthers(string? configured, string asked) =>
            Assert.Equal(asked, string.Join(',', FoundBookCatalogueMatcher.Regions(configured)));

        [Theory]
        [InlineData("Kerry Shale", "Kerry Shale", true)]
        [InlineData("Kerry Shale", "Dick Hill;Lee Child", false)]
        // Written down by ear, and one of two readers named.
        [InlineData("Michael Kremer", "Michael Kramer", true)]
        [InlineData("David Suchet and Hugh Fraser", "Hugh Fraser", true)]
        public void AnEditionIsReadByTheNarratorHeard_OrItIsNot(string heard, string narrators, bool expected) =>
            Assert.Equal(expected, FoundBookCatalogueMatcher.ReadByTheNarratorHeard(narrators.Split(';'), heard));

        [Theory]
        // How the catalogue dresses the titles of files this library holds.
        [InlineData("Second Son: (Jack Reacher Short Story)", "Second Son", true)]
        [InlineData("Deep Down (A Jack Reacher short story)", "Deep Down", true)]
        [InlineData("VanOps: The Lost Power", "The Lost Power", true)]
        [InlineData("Agatha Christie: The Lost Plays", "The Lost Plays", true)]
        [InlineData("Hell's Faire", "Hells Faire", true)]
        // A collection that contains the piece is not the piece, and nor is a longer title.
        [InlineData("Three Jack Reacher Novellas (with Bonus Jack Reacher's Rules)", "Second Son", false)]
        [InlineData("Five Little Indians", "Ten Little Indians", false)]
        [InlineData("Fire Season", "Fire", false)]
        public void ACatalogueTitleWithItsOwnSubtitle_IsStillThatTitle(string catalogued, string asked, bool expected) =>
            Assert.Equal(expected, FoundBookCatalogueMatcher.IsTitled(catalogued, FoundBookLibraryMatcher.TitleKey(asked)));

        private static FoundBookCatalogueMatch Answer(string asin, bool sure, params string[] narrators) =>
            new(new AudibleBookMetadata { Asin = asin, Title = "Second Son", Authors = ["Lee Child"], Narrators = [.. narrators] }, sure, sure ? "exact" : "nearest", "Audible", "uk");

        private static FoundBook Matched(double? confidence, bool readBySomeoneElse) => new()
        {
            MatchAsin = "B00JOPT6BG",
            MatchConfidence = confidence,
            HeardNarrator = "Kerry Shale",
            IdentityChecksJson = FoundBookIdentityService.Serialize(
                [new FoundBookCheck(FoundBookCheckKeys.Narrator, readBySomeoneElse ? FoundBookCheckOutcome.Disagrees : FoundBookCheckOutcome.Agrees, "narrator")])
        };

        [Theory]
        // A match the page or a person made (0.85): only a sure answer read by the narrator heard.
        [InlineData(0.85, true, true, "Kerry Shale", true)]
        [InlineData(0.85, true, false, "Kerry Shale", false)]
        [InlineData(0.85, true, true, "Jeff Harding", false)]
        // A sure match: the same.
        [InlineData(1.0, true, true, "Kerry Shale", true)]
        [InlineData(1.0, true, true, "Dick Hill", false)]
        // This matcher's own guess: any sure answer, or a guess the narrator heard reads.
        [InlineData(0.5, true, true, "Dick Hill", true)]
        [InlineData(0.5, true, false, "Kerry Shale", true)]
        [InlineData(0.5, true, false, "Dick Hill", false)]
        [InlineData(0.5, false, false, "Kerry Shale", false)]
        public void WhatMayTakeThePlaceOfAMatch(double confidence, bool readBySomeoneElse, bool sure, string narrator, bool expected) =>
            Assert.Equal(expected, FoundBookAutoMatchService.MayReplace(Matched(confidence, readBySomeoneElse), Answer("B005GWCXFM", sure, narrator)));

        [Fact]
        public void ARowWithNoMatch_TakesAnyAnswer_AndTheSameEditionAgainChangesNothingButAGuess()
        {
            Assert.True(FoundBookAutoMatchService.MayReplace(new FoundBook(), Answer("B005GWCXFM", false, "Dick Hill")));
            Assert.False(FoundBookAutoMatchService.MayReplace(Matched(1.0, true), Answer("B00JOPT6BG", true, "Kerry Shale")));
            // A guess confirmed as sure is worth writing down.
            Assert.True(FoundBookAutoMatchService.MayReplace(Matched(0.5, false), Answer("B00JOPT6BG", true, "Dick Hill")));
        }

        [Fact]
        public void WithNobodyHeardOrNobodyListed_ThereIsNothingToSay()
        {
            Assert.Null(FoundBookCatalogueMatcher.ReadByTheNarratorHeard(["Dick Hill"], null));
            Assert.Null(FoundBookCatalogueMatcher.ReadByTheNarratorHeard([], "Kerry Shale"));
        }

        private async Task<FoundBook> GivenASureMatchReadBySomeoneElse() =>
            await _repository.AddAsync(new FoundBook
            {
                ClusterKey = Guid.NewGuid().ToString("N"),
                Signature = "sig",
                WatchFolder = "/downloads",
                BookFolder = "/downloads/reacher",
                DetectedTitle = "Second Son",
                DetectedAuthor = "Lee Child",
                HeardNarrator = "Kerry Shale",
                Completeness = FoundBookCompleteness.Complete,
                LibraryStatus = FoundBookLibraryStatus.New,
                State = FoundBookState.Pending,
                MatchAsin = "B00JOPT6BG",
                MatchConfidence = FoundBookAutoMatchService.SureConfidence,
                IdentityChecksJson = FoundBookIdentityService.Serialize(
                    [new FoundBookCheck(FoundBookCheckKeys.Narrator, FoundBookCheckOutcome.Disagrees, "Read by Kerry Shale; the edition is read by Dick Hill and Lee Child.")])
            });

        private FoundBookAutoMatchService Service() =>
            new(_repository, _matcher.Object, _matches.Object, NullLogger<FoundBookAutoMatchService>.Instance);

        [Fact]
        public async Task ASureMatchReadBySomeoneElse_IsAskedAboutAgain_AndReplacedByTheEditionTheNarratorReads()
        {
            var row = await GivenASureMatchReadBySomeoneElse();
            _matcher
                .Setup(m => m.MatchAsync(It.IsAny<FoundBook>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new FoundBookCatalogueMatch(
                    new AudibleBookMetadata { Asin = "B005GWCXFM", Title = "Second Son", Authors = ["Lee Child"], Narrators = ["Kerry Shale"], Runtime = 74 },
                    true, "Title and author agree with B005GWCXFM.", "Audible", "uk"));

            await Service().RunAsync();

            var after = (await _repository.GetAsync(row.Id))!;
            Assert.Equal("B005GWCXFM", after.MatchAsin);
            Assert.Equal("uk", after.MatchRegion);
        }

        [Fact]
        public async Task ASureMatchIsNotSwappedForAnotherThatIsNoBetter()
        {
            var row = await GivenASureMatchReadBySomeoneElse();
            _matcher
                .Setup(m => m.MatchAsync(It.IsAny<FoundBook>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new FoundBookCatalogueMatch(
                    new AudibleBookMetadata { Asin = "B00ANOTHER1", Title = "Second Son", Authors = ["Lee Child"], Narrators = ["Jeff Harding"] },
                    true, "Title and author agree with B00ANOTHER1.", "Audible", "uk"));

            await Service().RunAsync();

            Assert.Equal("B00JOPT6BG", (await _repository.GetAsync(row.Id))!.MatchAsin);
        }
    }
}
