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

using Listenarr.Application.Audiobooks.Suggestions;
using Listenarr.Application.Search.AbookLink;
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Application.Audiobooks.Suggestions
{
    /// <summary>
    /// A suggestion only stays on the page when an indexer holds a release that is that
    /// book, and adding it grabs that release. These pin what counts as that book.
    /// </summary>
    [Trait("Name", "SuggestionReleaseServiceTests")]
    [Trait("Category", "Application")]
    public sealed class SuggestionReleaseServiceTests : BaseTests
    {
        private static readonly Indexer Abook = new() { Id = 1, Name = "Abook.link", Implementation = "AbookLink" };
        private static readonly Indexer Geek = new() { Id = 2, Name = "NZBgeek", Implementation = "Newznab" };

        private readonly Mock<ISearchService> _search = new();
        private readonly Mock<IIndexerRepository> _indexers = new();
        private readonly Mock<IQualityProfileService> _profiles = new();
        private readonly Mock<IDownloadService> _downloads = new();
        private readonly Mock<IAbookLinkBrowser> _abook = new();
        private readonly Dictionary<string, SuggestionRelease> _stored = new(StringComparer.OrdinalIgnoreCase);

        private sealed class MarkingProtector : ISecretProtector
        {
            public string Protect(string plaintext) => "protected:" + plaintext;
            public string Unprotect(string protectedValue) => protectedValue["protected:".Length..];
        }

        private readonly List<BlockedRelease> _blocked = [];

        private SuggestionReleaseService Build(params Indexer[] enabled)
        {
            _indexers.Setup(r => r.GetEnabledAsync(false, It.IsAny<CancellationToken>())).ReturnsAsync(enabled.ToList());
            _profiles.Setup(p => p.GetDefaultAsync()).ReturnsAsync((QualityProfile?)null);
            var store = new Mock<ISuggestionReleaseRepository>();
            store.Setup(s => s.SaveAsync(It.IsAny<SuggestionRelease>(), It.IsAny<CancellationToken>()))
                .Callback<SuggestionRelease, CancellationToken>((release, _) => _stored[release.Asin] = release)
                .Returns(Task.CompletedTask);
            store.Setup(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string asin, CancellationToken _) => _stored.GetValueOrDefault(asin));
            _abook.Setup(a => a.GetTopicAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AbookBrowseResult(false, 0, [], new AbookParseReport(), "not stubbed"));
            var blocklist = new Mock<IReleaseBlocklistRepository>();
            blocklist.Setup(r => r.GetForAudiobookAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(_blocked);
            return new SuggestionReleaseService(
                _search.Object, _indexers.Object, _profiles.Object, new MarkingProtector(),
                store.Object, _downloads.Object, _abook.Object,
                NullLogger<SuggestionReleaseService>.Instance,
                blocklist.Object);
        }

        private void Returns(Indexer indexer, params IndexerSearchResult[] results) =>
            _search.Setup(s => s.SearchIndexerResultsAsync(
                    indexer.Id.ToString(), It.IsAny<string>(), null, It.IsAny<SearchRequest?>()))
                .ReturnsAsync(results.ToList());

        /// <summary>The post abook.link gives up when the topic behind a hit is opened.</summary>
        private void Topic(int topicId, AbookPost post) =>
            _abook.Setup(a => a.GetTopicAsync(topicId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AbookBrowseResult(
                    true, 1, [new AbookCandidate(topicId, post.Title ?? string.Empty, post)],
                    new AbookParseReport(), null));

        private static SuggestedBook Book(string asin, string title, string author) => new(
            asin, title, null, [author], [], null, null, "english", null, [], null, null, null, null, null, null,
            null, null, null, null);

        [Fact]
        public async Task AnAbookLinkPostIsFoundOnlyByTheBooksAsin()
        {
            Returns(Abook,
                new IndexerSearchResult { Id = "abook:1", Title = "Stanislaw Lem - Solaris (1970)", Asin = "B000OTHER0" },
                new IndexerSearchResult { Id = "abook:71604", Title = "Stanislaw Lem - Solaris: The Definitive Edition (2011)", Asin = "B0053ZT602" });
            var service = Build(Abook);

            var release = await service.CheckAsync(Book("B0053ZT602", "Solaris", "Stanislaw Lem"));

            Assert.Equal(SuggestionReleaseStatus.Found, release.Status);
            Assert.Equal("Abook.link", release.IndexerName);
            Assert.Contains("abook:71604", release.ProtectedResult);
            Assert.StartsWith("protected:", release.ProtectedResult);
        }

        [Fact]
        public async Task AnAbookLinkPostWithTheRightTitleButAnotherAsinIsNotThisBook()
        {
            Returns(Abook, new IndexerSearchResult { Id = "abook:1", Title = "Stanislaw Lem - Solaris (1970)", Asin = "B000OTHER0" });
            Returns(Geek);
            var service = Build(Abook, Geek);

            var release = await service.CheckAsync(Book("B0053ZT602", "Solaris", "Stanislaw Lem"));

            Assert.Equal(SuggestionReleaseStatus.NotFound, release.Status);
            Assert.Null(release.ProtectedResult);
        }

        [Fact]
        public async Task AnAbookLinkPostWithNoAsinIsMatchedByItsParsedTitleAndAuthor()
        {
            // Most posts, older ones especially, declare no ASIN.
            Returns(Abook,
                new IndexerSearchResult { Id = "abook:1", Album = "Breakaway Point", Artist = "Craig Alanson" },
                new IndexerSearchResult { Id = "abook:2", Album = "Breakaway", Artist = "Someone Else" },
                new IndexerSearchResult { Id = "abook:74590", Album = "Breakaway", Artist = "Craig Alanson", Title = "Craig Alanson - Expeditionary Force 12 - Breakaway (2021) [M4B]" });
            var service = Build(Abook);

            var release = await service.CheckAsync(Book("B08XYZ1234", "Breakaway", "Craig Alanson"));

            Assert.Equal(SuggestionReleaseStatus.Found, release.Status);
            Assert.Contains("abook:74590", release.ProtectedResult);
            Assert.Equal("The post's title and author match.", release.Detail);
        }

        [Fact]
        public async Task ANewznabReleaseMustCarryTheTitleAndTheAuthorsSurname()
        {
            Returns(Abook);
            Returns(Geek,
                new IndexerSearchResult { Id = "a", Title = "Solaris Rising 3 - Ian Whates", Size = 900 },
                new IndexerSearchResult { Id = "b", Title = "Stanislaw.Lem.Solaris.Definitive.Edition.MP3", Size = 200, NzbUrl = "https://geek/b?apikey=x" });
            var service = Build(Abook, Geek);

            var release = await service.CheckAsync(Book("B0053ZT602", "Solaris: The Definitive Edition", "Stanislaw Lem"));

            Assert.Equal(SuggestionReleaseStatus.Found, release.Status);
            Assert.Equal("NZBgeek", release.IndexerName);
            Assert.Equal("Stanislaw.Lem.Solaris.Definitive.Edition.MP3", release.ReleaseTitle);
        }

        [Fact]
        public async Task AbookLinkIsAskedFirstAndAnAnswerThereSparesTheNewznabIndexers()
        {
            Returns(Abook, new IndexerSearchResult { Id = "abook:71604", Title = "Solaris", Asin = "B0053ZT602" });
            var service = Build(Geek, Abook);

            await service.CheckAsync(Book("B0053ZT602", "Solaris", "Stanislaw Lem"));

            _search.Verify(s => s.SearchIndexerResultsAsync(
                "2", It.IsAny<string>(), null, It.IsAny<SearchRequest?>()), Times.Never);
        }

        [Fact]
        public async Task TheOwnIndexIsAskedBeforeAnybody_AndAnAnswerThereAsksNeitherTheForumNorAnIndexer()
        {
            var own = new Indexer { Id = 4, Name = "Own index", Implementation = "UsenetIndex", Priority = 99 };
            Returns(own, new IndexerSearchResult { Id = "usenet-index:1", Title = "Stanislaw Lem - Solaris (2011)", Size = 300, NzbUrl = "usenet-index:release?g=x&q=solaris&p=p" });
            Returns(Abook, new IndexerSearchResult { Id = "abook:71604", Title = "Solaris", Asin = "B0053ZT602" });
            var service = Build(Geek, Abook, own);

            var release = await service.CheckAsync(Book("B0053ZT602", "Solaris", "Stanislaw Lem"));

            Assert.Equal((SuggestionReleaseStatus.Found, "Own index"), (release.Status, release.IndexerName));
            _search.Verify(s => s.SearchIndexerResultsAsync(
                It.IsIn("1", "2"), It.IsAny<string>(), null, It.IsAny<SearchRequest?>()), Times.Never);
        }

        [Fact]
        public async Task WhatTheOwnIndexDoesNotHoldIsStillLookedForWhereItWasBefore()
        {
            var own = new Indexer { Id = 4, Name = "Own index", Implementation = "UsenetIndex" };
            Returns(own);
            Returns(Abook, new IndexerSearchResult { Id = "abook:71604", Title = "Solaris", Asin = "B0053ZT602" });
            var service = Build(own, Geek, Abook);

            var release = await service.CheckAsync(Book("B0053ZT602", "Solaris", "Stanislaw Lem"));

            Assert.Equal("Abook.link", release.IndexerName);
        }

        [Fact]
        public async Task AddingAFoundBookSendsTheStoredReleaseWithoutSearching()
        {
            Returns(Abook, new IndexerSearchResult
            {
                Id = "abook:71604",
                Title = "Solaris",
                Asin = "B0053ZT602",
                DownloadType = "Usenet",
                IndexerId = 1,
                IndexerImplementation = "AbookLink"
            });
            var service = Build(Abook);
            await service.CheckAsync(Book("B0053ZT602", "Solaris", "Stanislaw Lem"));
            _search.Invocations.Clear();
            _downloads.Setup(d => d.SendToDownloadClientAsync(
                    It.IsAny<TrustedDownloadCandidate>(), null, 1273, false, It.IsAny<bool>()))
                .ReturnsAsync("download-1");

            var grabbed = await service.GrabStoredAsync(new Audiobook { Id = 1273, Asin = "B0053ZT602", Title = "Solaris" });

            Assert.True(grabbed);
            // The flags are spelled out rather than left to the compiler to default. An
            // optional parameter added to this method is source-compatible but
            // setup-incompatible: a three-argument expression tree silently becomes
            // "and both flags are false", so a mock stops matching without anything
            // failing to build. Adding a book by hand really is allowBlockedRelease:false
            // and automatic:false, and saying so makes that a claim rather than an accident.
            _downloads.Verify(d => d.SendToDownloadClientAsync(
                It.Is<TrustedDownloadCandidate>(c => c.Id == "abook:71604"),
                null,
                1273,
                false,
                false), Times.Once);
            _search.VerifyNoOtherCalls();
        }

        /// <summary>
        /// "Nobody has it" is a claim about the indexers' catalogs, and only an indexer
        /// that answered can make it. When they all fail the honest answer is that nothing
        /// was learned - otherwise a bad night at the indexer reads as a missing book.
        /// </summary>
        [Fact]
        public async Task EveryIndexerFailingIsNotTheSameAsNobodyHavingTheBook()
        {
            _search.Setup(s => s.SearchIndexerResultsAsync(
                    It.IsAny<string>(), It.IsAny<string>(), null, It.IsAny<SearchRequest?>()))
                .ThrowsAsync(new HttpRequestException("indexer is down"));
            var service = Build(Abook, Geek);

            var release = await service.CheckAsync(Book("B0053ZT602", "Solaris", "Stanislaw Lem"));

            Assert.Equal(SuggestionReleaseStatus.Unknown, release.Status);
            Assert.Contains("could be reached", release.Detail);
        }

        [Fact]
        public async Task AnIndexerThatAnsweredCanStillReportNobodyHasIt()
        {
            Returns(Abook);
            _search.Setup(s => s.SearchIndexerResultsAsync(
                    Geek.Id.ToString(), It.IsAny<string>(), null, It.IsAny<SearchRequest?>()))
                .ThrowsAsync(new HttpRequestException("indexer is down"));
            var service = Build(Abook, Geek);

            var release = await service.CheckAsync(Book("B0053ZT602", "Solaris", "Stanislaw Lem"));

            Assert.Equal(SuggestionReleaseStatus.NotFound, release.Status);
            // Only the indexer that actually answered may be named as having looked.
            Assert.Contains("Abook.link", release.Detail);
            Assert.DoesNotContain("NZBgeek", release.Detail);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task TheGrabCarriesWhetherATimerOrAPersonAskedForIt(bool automatic)
        {
            // The backfill runs on a timer and passes true; adding a book by hand leaves
            // the default. Only that flag decides whether a failure clears itself out of
            // the queue, and stamping SearchAndDownloadAsync alone was not enough: by the
            // time the backfill shipped it was sending most of the grabs, and eleven
            // failed rows on live 1.43.98 were all flag=false and all from it.
            Returns(Abook, new IndexerSearchResult
            {
                Id = "abook:71604",
                Title = "Solaris",
                Asin = "B0053ZT602",
                DownloadType = "Usenet",
                IndexerId = 1,
                IndexerImplementation = "AbookLink"
            });
            var service = Build(Abook);
            await service.CheckAsync(Book("B0053ZT602", "Solaris", "Stanislaw Lem"));
            bool? sentWith = null;
            _downloads.Setup(d => d.SendToDownloadClientAsync(
                    It.IsAny<TrustedDownloadCandidate>(), null, 1273, false, It.IsAny<bool>()))
                .Callback((TrustedDownloadCandidate _, string? _, int? _, bool _, bool flag) => sentWith = flag)
                .ReturnsAsync("download-1");

            await service.GrabStoredAsync(
                new Audiobook { Id = 1273, Asin = "B0053ZT602", Title = "Solaris" },
                CancellationToken.None,
                automatic);

            Assert.Equal(automatic, sentWith);
        }

        [Fact]
        public async Task AddingABookNothingHeldSendsNothing()
        {
            Returns(Abook);
            var service = Build(Abook);
            await service.CheckAsync(Book("B0053ZT602", "Solaris", "Stanislaw Lem"));

            Assert.False(await service.GrabStoredAsync(new Audiobook { Id = 1273, Asin = "B0053ZT602" }));
            _downloads.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task TheCheckDoesNotPayToOpenEveryHitAbookLinkAnswersWith()
        {
            SearchRequest? asked = null;
            _search.Setup(s => s.SearchIndexerResultsAsync(
                    Abook.Id.ToString(), It.IsAny<string>(), null, It.IsAny<SearchRequest?>()))
                .Callback<string, string, string?, SearchRequest?>((_, _, _, request) => asked = request)
                .ReturnsAsync([]);
            var service = Build(Abook);

            await service.CheckAsync(Book("B0053ZT602", "Solaris", "Stanislaw Lem"));

            // The hits' titles say which posts could be the book. Reading fifteen of them
            // to find that out is fifteen requests to the forum for every book checked.
            Assert.NotNull(asked);
            Assert.False(asked!.IncludeEnrichment);
        }

        [Fact]
        public async Task NoHitWorthReadingMeansNoTopicIsOpened()
        {
            Returns(Abook, new IndexerSearchResult
            {
                Id = "abook:1",
                Title = "Iain M. Banks - Culture 01 - Consider Phlebas (1987)",
                Album = "Consider Phlebas",
                Artist = "Iain M. Banks",
                DownloadReference = "1"
            });
            var service = Build(Abook);

            var release = await service.CheckAsync(Book("B0053ZT602", "Solaris", "Stanislaw Lem"));

            Assert.Equal(SuggestionReleaseStatus.NotFound, release.Status);
            _abook.Verify(a => a.GetTopicAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task APostThatNamesAnotherAsinIsRejectedOnceItsOwnPostIsRead()
        {
            // The title alone cannot tell these apart - the ASIN is only in the post, and a
            // post that declares one is held to it. Shortlisting by title and confirming by
            // post keeps that rule without opening every hit.
            Returns(Abook, new IndexerSearchResult
            {
                Id = "abook:71604",
                Title = "Stanislaw Lem - Solaris (2011)",
                Album = "Solaris",
                Artist = "Stanislaw Lem",
                DownloadReference = "71604"
            });
            var service = Build(Abook);
            Topic(71604, new AbookPost
            {
                Title = "Solaris",
                Author = "Stanislaw Lem",
                Asin = "B000OTHER0",
                Format = "M4B",
                SizeBytes = 300_000_000
            });

            var release = await service.CheckAsync(Book("B0053ZT602", "Solaris", "Stanislaw Lem"));

            Assert.Equal(SuggestionReleaseStatus.NotFound, release.Status);
            _abook.Verify(a => a.GetTopicAsync(71604, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task ReadingTheShortlistedPostGivesTheReleaseItsSizeAndFormat()
        {
            Returns(Abook, new IndexerSearchResult
            {
                Id = "abook:71604",
                Title = "Stanislaw Lem - Solaris (2011)",
                Album = "Solaris",
                Artist = "Stanislaw Lem",
                DownloadReference = "71604"
            });
            var service = Build(Abook);
            Topic(71604, new AbookPost
            {
                Title = "Solaris",
                Author = "Stanislaw Lem",
                Asin = "B0053ZT602",
                Format = "M4B",
                SizeBytes = 300_000_000
            });

            var release = await service.CheckAsync(Book("B0053ZT602", "Solaris", "Stanislaw Lem"));

            Assert.Equal(SuggestionReleaseStatus.Found, release.Status);
            Assert.Equal(300_000_000, release.SizeBytes);
        }

        [Fact]
        public async Task ATitleLineTheParserMissplitsIsStillWorthReading()
        {
            // "SERRAted Edge 10 - Breaking Silence by Mercedes Lackey, Cody Martin" gives
            // the parser an author of "SERRAted Edge 10", so no parsed field says which
            // book it is - but the line does, and the post behind it settles the matter.
            Returns(Abook, new IndexerSearchResult
            {
                Id = "abook:4210",
                Title = "SERRAted Edge 10 - Breaking Silence by Mercedes Lackey, Cody Martin",
                Album = "Breaking Silence by Mercedes Lackey, Cody Martin",
                Artist = "SERRAted Edge 10",
                DownloadReference = "4210"
            });
            var service = Build(Abook);
            Topic(4210, new AbookPost
            {
                Title = "Breaking Silence",
                Author = "Mercedes Lackey, Cody Martin",
                Asin = "B07MFJLBQR",
                Format = "M4B",
                SizeBytes = 250_000_000
            });

            var release = await service.CheckAsync(
                Book("B07MFJLBQR", "Breaking Silence", "Mercedes Lackey"));

            Assert.Equal(SuggestionReleaseStatus.Found, release.Status);
            _abook.Verify(a => a.GetTopicAsync(4210, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task AOneWordTitleDoesNotMatchEveryBookInItsOwnSeries()
        {
            // Measured on the live library: both Sten book 1 and Sten book 3 - whose
            // distinctive title is also "Sten" - queued "Sten 08 - Empires End".
            Returns(Geek, new IndexerSearchResult
            {
                Id = "geek:1",
                Title = "Allan Cole and Chris Bunch - Sten 08 - Empires End (Unabr) - 574.11 MB",
                Size = 624_052_000
            });
            var service = Build(Geek);

            var release = await service.CheckAsync(
                "B003BF67TE", "Sten", ["Chris Bunch", "Allan Cole"],
                CancellationToken.None, "1", 488);

            Assert.Equal(SuggestionReleaseStatus.NotFound, release.Status);
        }

        [Fact]
        public async Task TheRightBookInTheSeriesStillMatches()
        {
            Returns(Geek, new IndexerSearchResult
            {
                Id = "geek:1",
                Title = "Allan Cole and Chris Bunch - Sten 08 - Empires End (Unabr) - 574.11 MB",
                Size = 624_052_000
            });
            var service = Build(Geek);

            var release = await service.CheckAsync(
                "B003XYZ", "Sten", ["Chris Bunch"], CancellationToken.None, "8", 500);

            Assert.Equal(SuggestionReleaseStatus.Found, release.Status);
        }

        [Fact]
        public async Task ABookWithNoPlaceInASeriesIsNeverTurnedAwayForOne()
        {
            Returns(Geek, new IndexerSearchResult
            {
                Id = "geek:1",
                Title = "Allan Cole and Chris Bunch - Sten 08 - Empires End (Unabr)",
                Size = 624_052_000
            });
            var service = Build(Geek);

            var release = await service.CheckAsync(
                "B003XYZ", "Sten", ["Chris Bunch"], CancellationToken.None, null, 500);

            Assert.Equal(SuggestionReleaseStatus.Found, release.Status);
        }

        [Fact]
        public async Task AReleaseTooSmallToBeTheRecordingIsNotIt()
        {
            // 34.8 MB against ten and a half hours is under 1 kbps: an ebook posted under
            // the book's name. Measured on the live library.
            Returns(Geek, new IndexerSearchResult
            {
                Id = "geek:1",
                Title = "JA Jance - Second Watch",
                Size = 34_830_000
            });
            var service = Build(Geek);

            var release = await service.CheckAsync(
                "B00ENJ2B5Q", "Second Watch", ["J. A. Jance"],
                CancellationToken.None, null, 644);

            Assert.Equal(SuggestionReleaseStatus.NotFound, release.Status);
        }

        [Fact]
        public async Task ARealRecordingOfTheSameLengthIsKept()
        {
            Returns(Geek, new IndexerSearchResult
            {
                Id = "geek:1",
                Title = "J.A.Jance-Joanna.Brady.18-Field.of.Bones.Unabr-64k.[2018]",
                Size = 352_082_000
            });
            var service = Build(Geek);

            var release = await service.CheckAsync(
                "B07DVNMYFC", "Field of Bones", ["J. A. Jance"],
                CancellationToken.None, null, 648);

            Assert.Equal(SuggestionReleaseStatus.Found, release.Status);
        }

        [Fact]
        public async Task ABookWithNoRuntimeOnRecordIsNotJudgedOnSize()
        {
            Returns(Geek, new IndexerSearchResult
            {
                Id = "geek:1",
                Title = "JA Jance - Second Watch",
                Size = 34_830_000
            });
            var service = Build(Geek);

            var release = await service.CheckAsync(
                "B00ENJ2B5Q", "Second Watch", ["J. A. Jance"], CancellationToken.None);

            Assert.Equal(SuggestionReleaseStatus.Found, release.Status);
        }

        [Theory]
        [InlineData("Allan Cole and Chris Bunch - Sten 08 - Empires End (Unabr) - 574.11 MB")]
        [InlineData("Allan.Cole.&.Chris.Bunch-Sten.Bk.8-Empires.End-AudioBook")]
        [InlineData("Allan Cole & Chris Bunch - Sten, Book 8 - Empires End")]
        public async Task HoweverThePosterWroteItBookEightIsNotBookOne(string releaseTitle)
        {
            // The first spelling was caught; the second got through and was grabbed, which
            // is how the connector words came to be in the rule at all.
            Returns(Geek, new IndexerSearchResult
            {
                Id = "geek:1",
                Title = releaseTitle,
                Size = 604_117_000
            });
            var service = Build(Geek);

            var release = await service.CheckAsync(
                "B003BF67TE", "Sten", ["Chris Bunch", "Allan Cole"],
                CancellationToken.None, "1", 488);

            Assert.Equal(SuggestionReleaseStatus.NotFound, release.Status);
        }

        [Theory]
        [InlineData("The Wolf Worlds", "2", "Allan Cole & Chris Bunch - Sten, Bk 2 - The Wolf Worlds")]
        [InlineData("Vortex", "7", "Allan.Cole.&.Chris.Bunch-Sten.Bk.7-Vortex-AudioBook")]
        [InlineData("Fleet of the Damned", "4", "Allan.Cole.&.Chris.Bunch-Sten.Bk.4-The.Fleet.of.the.Damned")]
        public async Task TheOtherBooksOfThatSeriesAreStillTheirOwnReleases(
            string title, string seriesNumber, string releaseTitle)
        {
            // All three were grabbed correctly in the same run. The series number in these
            // titles belongs to the series, not to the book's own title, so the rule must
            // not see it.
            Returns(Geek, new IndexerSearchResult
            {
                Id = "geek:1",
                Title = releaseTitle,
                Size = 300_000_000
            });
            var service = Build(Geek);

            var release = await service.CheckAsync(
                "B00TEST", title, ["Chris Bunch", "Allan Cole"],
                CancellationToken.None, seriesNumber, 500);

            Assert.Equal(SuggestionReleaseStatus.Found, release.Status);
        }

        [Theory]
        [InlineData("Arthur C. Clarke - Islands in the Sky (1952) [mp3]", "Islands in the Sky", "1", "Arthur C. Clarke")]
        [InlineData("Mark Tufo - After the Pulse 1 - Reset (2025) [M4B]", "Reset", "1", "Mark Tufo")]
        [InlineData("Craig Alanson - Convergence 4 - Recon (2024) [M4B]", "Recon", "4", "Craig Alanson")]
        public async Task TheYearAfterATitleIsNotAPlaceInTheSeries(
            string releaseTitle, string title, string seriesNumber, string author)
        {
            // Normalising takes the brackets off, so "Reset (2025)" reads as "reset 2025"
            // and the series rule read the year as book two thousand and twenty-five.
            // Screening the library's stored matches turned up 490 of these.
            Returns(Geek, new IndexerSearchResult
            {
                Id = "geek:1",
                Title = releaseTitle,
                Size = 300_000_000
            });
            var service = Build(Geek);

            var release = await service.CheckAsync(
                "B00TEST", title, [author], CancellationToken.None, seriesNumber, 500);

            Assert.Equal(SuggestionReleaseStatus.Found, release.Status);
        }
        /// <summary>
        /// The check stores one release per book, so when that release turns out to be
        /// broken the check has to offer a different one. Without this it re-found the
        /// same release and stored it again - which is how one unrepairable release was
        /// grabbed nine times in two days.
        /// </summary>
        [Fact]
        public async Task AReleaseThisBookAlreadyLostIsNotStoredAgain()
        {
            const string broken = "Terry Pratchett - The Last Continent (NMR 64 kbps)";
            const string other = "Terry Pratchett - The Last Continent (2005) [M4B 128k]";
            Returns(Geek,
                new IndexerSearchResult { Id = "geek-1", Title = broken, Size = 387_973_120 },
                new IndexerSearchResult { Id = "geek-2", Title = other, Size = 390_000_000 });
            _blocked.Add(new BlockedRelease
            {
                AudiobookId = 2752,
                ReleaseTitle = broken,
                Fingerprint = BlockedReleaseMatch.Fingerprint(broken),
                SizeBytes = 387_973_120,
                Reason = DownloadFailureReason.Damaged
            });
            var service = Build(Geek);

            var release = await service.CheckAsync(
                "B000FBJDJ2", "The Last Continent", ["Terry Pratchett"],
                CancellationToken.None, null, null, 2752);

            Assert.Equal(SuggestionReleaseStatus.Found, release.Status);
            Assert.Equal(other, release.ReleaseTitle);
        }

        /// <summary>
        /// A book whose every candidate it has already lost holds nothing, rather than
        /// holding the broken one.
        /// </summary>
        [Fact]
        public async Task ABookWithOnlyBlockedCandidatesStoresNoRelease()
        {
            const string broken = "Terry Pratchett - The Last Continent (NMR 64 kbps)";
            Returns(Geek, new IndexerSearchResult { Id = "geek-1", Title = broken, Size = 387_973_120 });
            _blocked.Add(new BlockedRelease
            {
                AudiobookId = 2752,
                ReleaseTitle = broken,
                Fingerprint = BlockedReleaseMatch.Fingerprint(broken),
                SizeBytes = 387_973_120,
                Reason = DownloadFailureReason.Damaged
            });
            var service = Build(Geek);

            var release = await service.CheckAsync(
                "B000FBJDJ2", "The Last Continent", ["Terry Pratchett"],
                CancellationToken.None, null, null, 2752);

            Assert.NotEqual(SuggestionReleaseStatus.Found, release.Status);
            Assert.Null(release.ReleaseTitle);
        }

        /// <summary>
        /// With no quality profile the pick used to be the largest file, which selects for
        /// padding and for par2-heavy sets. The size a runtime implies is the better guess:
        /// at 64 kbps a 600-minute book is about 288 MB, so the 2 GB copy is not it.
        /// </summary>
        [Fact]
        public async Task WithoutAProfileTheReleaseNearestTheExpectedSizeWins()
        {
            Returns(Geek,
                new IndexerSearchResult { Id = "geek-big", Title = "Craig Alanson - Breakaway (2016)", Size = 2_000_000_000 },
                new IndexerSearchResult { Id = "geek-right", Title = "Craig Alanson - Breakaway (2016) [M4B]", Size = 288_000_000 });
            var service = Build(Geek);

            var release = await service.CheckAsync(
                "B08XYZ1234", "Breakaway", ["Craig Alanson"],
                CancellationToken.None, null, 600, 4242);

            Assert.Equal(SuggestionReleaseStatus.Found, release.Status);
            Assert.Equal(288_000_000, release.SizeBytes);
        }

        /// <summary>
        /// With no runtime to go on there is nothing better than the largest, which is what
        /// it did before.
        /// </summary>
        [Fact]
        public async Task WithNoRuntimeTheLargestIsStillTaken()
        {
            Returns(Geek,
                new IndexerSearchResult { Id = "geek-big", Title = "Craig Alanson - Breakaway (2016)", Size = 2_000_000_000 },
                new IndexerSearchResult { Id = "geek-small", Title = "Craig Alanson - Breakaway (2016) [M4B]", Size = 288_000_000 });
            var service = Build(Geek);

            var release = await service.CheckAsync(
                "B08XYZ1234", "Breakaway", ["Craig Alanson"],
                CancellationToken.None, null, null, 4242);

            Assert.Equal(2_000_000_000, release.SizeBytes);
        }


        [Fact]
        public async Task ABookWithNoAsinFindsItsReleaseByTheKeyItWasStoredUnder()
        {
            // abook.link carries books Audible has no entry for. The check files its answer
            // under a derived key; without handing that back, the add succeeded, the book
            // sat monitored and the release found for it was never sent - which is what the
            // live instance did: "Added ... (ASIN: null) ... (sent: False)".
            //
            // The contrast is the whole test. Given the key, the lookup hits and the send
            // is attempted - it gets as far as rejecting this stub's payload, which is
            // further than a book with no ASIN could ever reach before. Given no key, it
            // returns at the first line without looking at anything.
            _stored["link:abc123def4567890"] = new SuggestionRelease
            {
                Asin = "link:abc123def4567890",
                Status = SuggestionReleaseStatus.Found,
                ReleaseTitle = "Stephen King - Thinner [M4B]",
                ProtectedResult = "protected:{}",
                IndexerName = "Abook.link"
            };
            var service = Build();
            var book = new Audiobook { Id = 4242, Asin = null, Title = "Thinner" };

            await Assert.ThrowsAsync<DownloadClientSubmissionException>(() =>
                service.GrabStoredAsync(
                    book, CancellationToken.None, automatic: true, releaseKey: "link:abc123def4567890"));

            Assert.False(await service.GrabStoredAsync(book, CancellationToken.None, automatic: true));
        }

        [Fact]
        public async Task ABookListedFromAForumPostHasThatPostForItsRelease_AndNothingIsSearchedFor()
        {
            // The catalogue has since renamed the book, so a search for its title and
            // author would not turn its own post up - which is what was happening to
            // 586 of the 1,001 books on the Newly posted tab.
            var service = Build(Abook, Geek);
            Topic(107230, new AbookPost { Format = "M4B", SizeBytes = 300_000_000 });

            var release = await service.CheckAsync(
                "B0053ZT602", "Solaris: The Definitive Edition", ["Stanislaw Lem"],
                listedAt: "https://old.abook.link/book/index.php?topic=107230.0");

            Assert.Equal(SuggestionReleaseStatus.Found, release.Status);
            Assert.Equal("Abook.link", release.IndexerName);
            Assert.Equal(SuggestionReleaseService.ListedPostDetail, release.Detail);
            Assert.Contains("abook:107230", release.ProtectedResult);
            Assert.Contains("\"DownloadReference\":\"107230\"", release.ProtectedResult);
            _search.Verify(
                s => s.SearchIndexerResultsAsync(It.IsAny<string>(), It.IsAny<string>(), null, It.IsAny<SearchRequest?>()),
                Times.Never);
        }

        [Fact]
        public async Task APostTheBookAlreadyFailedOn_OrTooSmallToBeIt_SendsTheCheckOnToTheSearch()
        {
            Returns(Abook);
            Returns(Geek, new IndexerSearchResult { Id = "geek:1", Title = "Stanislaw Lem - Solaris", Size = 300_000_000 });
            var service = Build(Abook, Geek);
            // Twenty megabytes against a nine-hour runtime: not this recording.
            Topic(107230, new AbookPost { Format = "MP3", SizeBytes = 20_000_000 });

            var release = await service.CheckAsync(
                "B0053ZT602", "Solaris", ["Stanislaw Lem"], runtimeMinutes: 540,
                listedAt: "https://old.abook.link/book/index.php?topic=107230");

            Assert.Equal(SuggestionReleaseStatus.Found, release.Status);
            Assert.Equal("NZBgeek", release.IndexerName);
        }

        [Fact]
        public async Task APostThatNamesAnotherBookThanTheCatalogueMatchedItTo_IsNotTakenForIt()
        {
            // The catalogue was asked about the subject line and answered with a
            // look-alike. The post's own fields are the only second opinion.
            Returns(Abook);
            var service = Build(Abook);
            Topic(107230, new AbookPost
            {
                Title = "The Invincible",
                Author = "Stanislaw Lem",
                Format = "M4B",
                SizeBytes = 300_000_000
            });

            var release = await service.CheckAsync(
                "B0053ZT602", "Solaris", ["Stanislaw Lem"],
                listedAt: "https://old.abook.link/book/index.php?topic=107230");

            Assert.Equal(SuggestionReleaseStatus.NotFound, release.Status);
            Assert.EndsWith(SuggestionReleaseService.ListedPostTried + "it names another book.", release.Detail);
        }

        [Theory]
        // Each of these was turned away on the first day, and each was the right book.
        [InlineData("Buff of Madness (Warp World Book 1)", "Ross Buzzell", "01", "Buff of Madness", "Ross Buzzell, Jonathan Yanez", "Warp World", "01")]
        [InlineData("Unlikely Animals", "Annie Hartnett", null, "Unlikely Animals", "Annie Harnett", null, null)]
        [InlineData("Empaths and Operators: A Cyberpunk Adventure", "MC Gallup|Plum Parrot", "02", "Empaths and Operators", "Plum Parrot", "Neon Dust", "02")]
        [InlineData("Neon Nights: The Complete Series", "Anna Mocikat", "1-3", "Neon Nights", "Anna Mocikat", "Neon Nights", "3")]
        [InlineData("The Voidborne", "Håkon Wessex", "01", "The Voidborne", "Håkon Harðradr", "The War For The Adamite Throne: The Third Age", "01")]
        [InlineData("Veho: A Backstory", "Shamon Harper", "0.5", "Veho", "Shamon Harper", "Humanity Shattered", "0.5")]
        [InlineData("The Alorian Wars: Volume 1: Books 1-3", "Drew Avera", "1-3", "The Alorian Wars", "Drew Avera", "The Alorian Wars", "3")]
        [InlineData("Tom Clancy Red Winter", "Marc Cameron", null, "Red Winter [with Marc Cameron]", "Tom Clancy", "Jack Ryan", "22")]
        public void APostThatSaysTheSameBookInOtherWordsDoesNotNameAnother(
            string bookTitle, string bookAuthors, string? bookNumber,
            string postTitle, string postAuthor, string? postSeries, string? postPosition) =>
            Assert.False(SuggestionReleaseMatch.PostNamesAnotherBook(
                postTitle, postAuthor, postSeries, postPosition, bookTitle, bookAuthors.Split('|'), bookNumber));

        [Theory]
        // Another title by the same author.
        [InlineData("Solaris", "Stanislaw Lem", null, "The Invincible", "Stanislaw Lem", null, null)]
        // A longer title that only starts the same way.
        [InlineData("Dune Messiah", "Frank Herbert", "2", "Dune", "Frank Herbert", null, null)]
        // Two books of one franchise, alike up to the colon.
        [InlineData("Star Wars: Thrawn", "Timothy Zahn", null, "Star Wars: Kenobi", "John Jackson Miller", null, null)]
        // The same title by somebody else.
        [InlineData("The Stand", "Stephen King", null, "The Stand", "Jane Somebody", null, null)]
        // A series-named post that is another volume of it.
        [InlineData("Gauntlet Wars", "Aer-ki Jyr", "1", "Gauntlet Wars", "Aer-ki Jyr", "Gauntlet Wars", "04")]
        public void APostThatIsADifferentTitleAuthorOrVolumeNamesAnotherBook(
            string bookTitle, string bookAuthors, string? bookNumber,
            string postTitle, string postAuthor, string? postSeries, string? postPosition) =>
            Assert.True(SuggestionReleaseMatch.PostNamesAnotherBook(
                postTitle, postAuthor, postSeries, postPosition, bookTitle, bookAuthors.Split('|'), bookNumber));

        [Fact]
        public async Task ABookTheCatalogueDidNotKnowIsItsPost_WhateverAsinThePostDeclares()
        {
            // Its key is derived from the post's address, so no ASIN a post declares can
            // equal it - the rule that turned 379 of these away.
            var service = Build(Abook);
            Topic(107230, new AbookPost
            {
                Title = "Boston Jackie",
                Author = "Someone Else Entirely",
                Asin = "B000POSTER",
                Format = "MP3",
                SizeBytes = 300_000_000
            });

            var release = await service.CheckAsync(
                "link:abc123def4567890", "Boston Jackie [MP3]", [],
                listedAt: "https://old.abook.link/book/index.php?topic=107230");

            Assert.Equal(SuggestionReleaseStatus.Found, release.Status);
            Assert.Equal(SuggestionReleaseService.ListedPostDetail, release.Detail);
        }

        [Fact]
        public async Task AnotherEditionsAsinOnThePostIsNotHeldAgainstTheBook_WhenTheTitleAndAuthorAgree()
        {
            var service = Build(Abook);
            Topic(107230, new AbookPost
            {
                Title = "Solaris",
                Author = "Stanislaw Lem",
                Asin = "B000OTHER0",
                Format = "M4B",
                SizeBytes = 300_000_000
            });

            var release = await service.CheckAsync(
                "B0053ZT602", "Solaris", ["Stanislaw Lem"],
                listedAt: "https://old.abook.link/book/index.php?topic=107230");

            Assert.Equal(SuggestionReleaseStatus.Found, release.Status);
        }

        [Fact]
        public async Task ABooksOwnPostIsStillHeldToTheQualityProfile()
        {
            // "Ursula K. Le Guin Audio Book Collection [mp3]": 28 GB, 1,675 files, listed
            // on the page as a book and sent as one. A size ceiling on the profile is how
            // an operator says no to that, and it has to be asked here too.
            Returns(Abook);
            var service = Build(Abook);
            var profile = new QualityProfile { Name = "Standard", MaximumSize = 3000 };
            _profiles.Setup(p => p.GetDefaultAsync()).ReturnsAsync(profile);
            _profiles.Setup(p => p.ScoreSearchResult(It.IsAny<SearchResult>(), profile))
                .ReturnsAsync((SearchResult result, QualityProfile _) => new QualityScore
                {
                    SearchResult = result,
                    TotalScore = 100,
                    RejectionReasons = result.Size > 3000L * 1024 * 1024 ? ["File too large (> 3000 MB)"] : []
                });
            Topic(107230, new AbookPost { Format = "MP3", SizeBytes = 28_478_000_000 });
            Topic(107231, new AbookPost { Format = "M4B", SizeBytes = 300_000_000 });

            var collection = await service.CheckAsync(
                "link:abc123def4567890", "An Audio Book Collection [mp3]", [],
                listedAt: "https://old.abook.link/book/index.php?topic=107230");
            var book = await service.CheckAsync(
                "link:0000000000000001", "One Book [m4b]", [],
                listedAt: "https://old.abook.link/book/index.php?topic=107231");

            Assert.Equal(SuggestionReleaseStatus.NotFound, collection.Status);
            Assert.EndsWith(
                SuggestionReleaseService.ListedPostTried + "the quality profile turns it away (File too large (> 3000 MB)).",
                collection.Detail);
            Assert.Equal(SuggestionReleaseStatus.Found, book.Status);
        }

        [Fact]
        public async Task AVerdictOfNothingFoundSaysWhenTheBooksOwnPostWasReadFirst()
        {
            // The mark is what stops the queue asking again for ever: a verdict without
            // it was given before the post was consulted and is asked again once.
            Returns(Abook);
            var service = Build(Abook);
            Topic(107230, new AbookPost { Outcome = AbookParseOutcome.NotARelease });

            var listed = await service.CheckAsync(
                "link:abc123def4567890", "Wanted: anything by Lem", [],
                listedAt: "https://old.abook.link/book/index.php?topic=107230.0");
            var unlisted = await service.CheckAsync("B0053ZT602", "Solaris", ["Stanislaw Lem"]);

            Assert.Equal(SuggestionReleaseStatus.NotFound, listed.Status);
            Assert.EndsWith(SuggestionReleaseService.ListedPostTried + "it is not a release.", listed.Detail);
            Assert.DoesNotContain(SuggestionReleaseService.ListedPostTried, unlisted.Detail);
        }
    }
}
