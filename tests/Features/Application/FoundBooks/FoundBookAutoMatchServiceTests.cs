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
using Listenarr.Domain.Audiobooks.Audit;
using Listenarr.Domain.FoundBooks;
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Application.FoundBooks
{
    /// <summary>
    /// The scan's own identification: tags first, then one listen for a row whose tags
    /// led nowhere, and the answer written to the row. Never a second listen, never a
    /// near answer over a match already chosen.
    /// </summary>
    [Trait("Name", "FoundBookAutoMatchServiceTests")]
    [Trait("Category", "FoundBooks")]
    public sealed class FoundBookAutoMatchServiceTests : BaseTests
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
                        r.MatchTitle = choice?.Title;
                        r.MatchConfidence = choice?.Confidence;
                    }, ct);
                    return await _repository.GetAsync(id, ct);
                });
        }

        private async Task<FoundBook> GivenRow(string title = "5da8cead8779ae4719256549", double? matchConfidence = null, string? matchAsin = null) =>
            await _repository.AddAsync(new FoundBook
            {
                ClusterKey = Guid.NewGuid().ToString("N"),
                Signature = "sig",
                WatchFolder = "/downloads",
                BookFolder = "/downloads/pack",
                FilesJson = FoundBookFilesJson.Serialize([new FoundBookFileEntry("/downloads/pack/01.mp3", 1, DateTime.UtcNow, true, null)]),
                AudioFileCount = 1,
                DetectedTitle = title,
                Completeness = FoundBookCompleteness.Complete,
                LibraryStatus = FoundBookLibraryStatus.New,
                State = FoundBookState.Pending,
                MatchAsin = matchAsin,
                MatchConfidence = matchConfidence
            });

        private static FoundBookCatalogueMatch Match(string asin, bool high) =>
            new(new AudibleBookMetadata { Asin = asin, Title = "Fearless", Authors = ["Jack Campbell"] }, high, high ? "exact" : "nearest");

        private void GivenHeard(int id, string? title, string? author) =>
            _matches
                .Setup(m => m.ListenAsync(id, It.IsAny<CancellationToken>()))
                .Returns<int, CancellationToken>(async (rowId, ct) =>
                {
                    await _repository.UpdateAsync(rowId, r =>
                    {
                        r.HeardTitle = title;
                        r.HeardAuthor = author;
                        r.HeardAt = DateTime.UtcNow;
                    }, ct);
                    return new FoundBookListenResult(new AudioCredits(title, author, null), $"{title}, by {author}");
                });

        private FoundBookAutoMatchService BuildService() => new(
            _repository,
            _matcher.Object,
            _matches.Object,
            NullLogger<FoundBookAutoMatchService>.Instance);

        [Fact]
        public async Task SureMatchFromTags_IsWrittenWithoutListening()
        {
            var row = await GivenRow(title: "Fearless");
            _matcher.Setup(m => m.MatchAsync(It.IsAny<FoundBook>(), It.IsAny<CancellationToken>())).ReturnsAsync(Match("B00ABCDEF1", high: true));

            var summary = await BuildService().RunAsync();

            Assert.Equal(1, summary.Matched);
            Assert.Equal(0, summary.Listened);
            var after = (await _repository.GetAsync(row.Id))!;
            Assert.Equal("B00ABCDEF1", after.MatchAsin);
            Assert.Equal(FoundBookAutoMatchService.SureConfidence, after.MatchConfidence);
            _matches.Verify(m => m.ListenAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task NoMatchFromTags_IsLeftForTheListener_AndMatchedFromTheCreditsOnceItHasHeardTheRow()
        {
            var row = await GivenRow();
            _matcher
                .Setup(m => m.MatchAsync(It.Is<FoundBook>(r => r.HeardTitle == null), It.IsAny<CancellationToken>()))
                .ReturnsAsync((FoundBookCatalogueMatch?)null);
            _matcher
                .Setup(m => m.MatchAsync(It.Is<FoundBook>(r => r.HeardTitle == "Fearless"), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Match("B00ABCDEF1", high: true));

            // The scan's pass does not listen: that would hold the scan for as long as it took.
            var summary = await BuildService().RunAsync();

            Assert.Equal(0, summary.Listened);
            Assert.Equal(0, summary.Matched);
            _matches.Verify(m => m.ListenAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);

            // The listener has been, and asks for this row.
            await _repository.UpdateAsync(row.Id, r =>
            {
                r.HeardTitle = "Fearless";
                r.HeardAuthor = "Jack Campbell";
                r.HeardAt = DateTime.UtcNow;
            });

            Assert.True(await BuildService().IdentifyAsync(row.Id));
            Assert.Equal("B00ABCDEF1", (await _repository.GetAsync(row.Id))!.MatchAsin);
        }

        [Fact]
        public async Task NearMatch_DoesNotReplaceAMatchAlreadyOnTheRow()
        {
            var row = await GivenRow(matchAsin: "B00CHOSEN01", matchConfidence: 0.7);
            _matcher.Setup(m => m.MatchAsync(It.IsAny<FoundBook>(), It.IsAny<CancellationToken>())).ReturnsAsync(Match("B00NEAREST1", high: false));
            GivenHeard(row.Id, null, null);

            await BuildService().RunAsync();

            Assert.Equal("B00CHOSEN01", (await _repository.GetAsync(row.Id))!.MatchAsin);
        }

        [Fact]
        public async Task ARowNotYetCalledComplete_IsMatchedAllTheSame()
        {
            // What a book is and whether it is whole are separate questions. Matching only
            // complete rows left every "unverified" one - most of a watch folder - unmatched.
            var row = await GivenRow(title: "Fearless");
            await _repository.UpdateAsync(row.Id, r => r.Completeness = FoundBookCompleteness.Unknown);
            _matcher.Setup(m => m.MatchAsync(It.IsAny<FoundBook>(), It.IsAny<CancellationToken>())).ReturnsAsync(Match("B00ABCDEF1", high: true));

            var summary = await BuildService().RunAsync();

            Assert.Equal(1, summary.Matched);
            Assert.Equal("B00ABCDEF1", (await _repository.GetAsync(row.Id))!.MatchAsin);
        }

        [Fact]
        public async Task ARowTheCatalogueCouldNotPlace_IsNotAskedAboutAgain_UntilThereIsSomethingNewToAskBy()
        {
            var row = await GivenRow();
            _matcher.Setup(m => m.MatchAsync(It.IsAny<FoundBook>(), It.IsAny<CancellationToken>())).ReturnsAsync((FoundBookCatalogueMatch?)null);
            var memory = new FoundBookMatchMemory();
            FoundBookAutoMatchService Service() => new(_repository, _matcher.Object, _matches.Object, NullLogger<FoundBookAutoMatchService>.Instance, memory);

            await Service().RunAsync();
            await Service().RunAsync();
            await Service().RunAsync();

            _matcher.Verify(m => m.MatchAsync(It.IsAny<FoundBook>(), It.IsAny<CancellationToken>()), Times.Once);

            // The listener has been: the next pass has credits to ask by.
            await _repository.UpdateAsync(row.Id, r => r.HeardTitle = "Fearless");
            await Service().RunAsync();

            _matcher.Verify(m => m.MatchAsync(It.IsAny<FoundBook>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        }

        [Fact]
        public async Task AMatchSomebodyChose_IsNotAskedAbout()
        {
            // Neither this matcher's sure answer nor its nearest guess: the page's, or a person's.
            await GivenRow(matchAsin: "B00CHOSEN01", matchConfidence: 0.53);

            var summary = await BuildService().RunAsync();

            Assert.Equal(0, summary.Considered);
            _matcher.Verify(m => m.MatchAsync(It.IsAny<FoundBook>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task SureMatchAlreadyOnTheRow_IsLeftAlone()
        {
            await GivenRow(matchAsin: "B00CHOSEN01", matchConfidence: 1.0);

            var summary = await BuildService().RunAsync();

            Assert.Equal(0, summary.Considered);
            _matcher.Verify(m => m.MatchAsync(It.IsAny<FoundBook>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task AMatchMadeBeforeTheEditionsFactsWereKept_IsAskedAboutOnce()
        {
            var row = await GivenRow(matchAsin: "B00CHOSEN01", matchConfidence: 1.0);
            _matcher.Setup(m => m.FetchAsync("B00CHOSEN01", It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AudibleBookMetadata { Asin = "B00CHOSEN01", Runtime = 590, Narrators = ["Christian Rummel", "Jack Campbell"] });

            await BuildService().RunAsync();
            await BuildService().RunAsync();

            var stored = (await _repository.GetAsync(row.Id))!;
            Assert.Equal(590 * 60, stored.MatchRuntimeSeconds);
            Assert.Equal("Christian Rummel; Jack Campbell", stored.MatchNarrators);
            _matcher.Verify(m => m.FetchAsync("B00CHOSEN01", It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task AnEditionTheCatalogueGivesNoLengthFor_IsNotAskedAboutOnEveryScan()
        {
            var row = await GivenRow(matchAsin: "B00CHOSEN01", matchConfidence: 1.0);
            _matcher.Setup(m => m.FetchAsync("B00CHOSEN01", It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AudibleBookMetadata { Asin = "B00CHOSEN01" });

            await BuildService().RunAsync();
            await BuildService().RunAsync();

            Assert.Equal(0, (await _repository.GetAsync(row.Id))!.MatchRuntimeSeconds);
            _matcher.Verify(m => m.FetchAsync("B00CHOSEN01", It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
        }
    }
}
