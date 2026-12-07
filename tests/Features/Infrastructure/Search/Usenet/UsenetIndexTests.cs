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
using System.Xml.Linq;
using Listenarr.Application.Search.Nzb;
using Listenarr.Application.Search.Usenet;
using Listenarr.Infrastructure.Search.Usenet;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Infrastructure.Search.Usenet
{
    /// <summary>
    /// Reading a group into the index and getting a release back out of it, against the
    /// index's real file and a group held in memory.
    /// </summary>
    [Trait("Name", "UsenetIndexTests")]
    [Trait("Category", "UsenetIndex")]
    public sealed class UsenetIndexTests : BaseTests
    {
        private const string Search = "kQzRt7mnBxcv";

        private readonly SqliteUsenetIndexStore _store;
        private readonly UsenetIndexReader _reader;
        private readonly UsenetIndexSearch _search;
        private readonly UsenetIndexActivity _activity = new();

        public UsenetIndexTests()
        {
            var paths = new Mock<IApplicationPathService>();
            var root = FileService.GetTempDirectory("usenet-index");
            paths.Setup(p => p.ResolveFromConfig(It.IsAny<string[]>()))
                .Returns((string[] segments) => Path.Join([root, .. segments]));
            _store = new SqliteUsenetIndexStore(paths.Object);
            _reader = new UsenetIndexReader(_store, TimeProvider.System);
            _search = new UsenetIndexSearch(_store);
        }

        /// <summary>A three-file release of 120 articles ending at 100,000, with another post's file in the middle of it.</summary>
        private static List<OverviewLine> AGroup(IEnumerable<int>? missingFromTheFirst = null) =>
        [
            .. Posts.File(99_881, $"{Search}.part1.rar", 50, place: 1, of: 3, missing: missingFromTheFirst),
            .. Posts.File(99_931, "someone-elses.rar", 10, poster: "other@example.test"),
            .. Posts.File(99_941, $"{Search}.part2.rar", 50, place: 2, of: 3),
            .. Posts.File(99_991, $"{Search}.par2", 10, place: 3, of: 3),
        ];

        private async Task<FakeNewsSession> ReadAllAsync(List<OverviewLine> articles, long? lowestListed = null)
        {
            var session = new FakeNewsSession(Posts.Group, articles) { LowestListed = lowestListed };
            var status = await session.SelectGroupAsync(Posts.Group);
            while (true)
            {
                var step = await _reader.ReadNextAsync(session, Posts.Group, status);
                _activity.Read(step, await _store.GetCursorAsync(), status, 1, DateTime.UtcNow);
                if (step.NothingToRead)
                {
                    return session;
                }
            }
        }

        [Fact]
        public async Task TheGroupIsReadNewestFirst_ThenBackToItsStart_AndEveryArticleOnce()
        {
            // 130 articles spread over 160,000 numbers: most stretches come back empty,
            // which is what a group looks like below a provider's retention.
            List<OverviewLine> articles = [.. Posts.File(1_000, "old.rar", 10), .. AGroup()];

            var session = await ReadAllAsync(articles, lowestListed: 1);

            Assert.Equal((50_001, 100_000), session.Asked[0]);
            Assert.Equal((1, 50_000), session.Asked[1]);
            Assert.Equal(2, session.Asked.Count);

            var cursor = await _store.GetCursorAsync();
            Assert.Equal((1L, 100_000L, 130L), (cursor!.Low, cursor.High, cursor.ArticlesRead));
            Assert.Equal(5, (await _store.MeasureAsync()).Files);
            Assert.True(_activity.Snapshot.ReadToTheStart);
        }

        [Fact]
        public async Task WhatWasPostedSinceIsReadBeforeTheWalkBackGoesOn()
        {
            var articles = AGroup();
            var session = new FakeNewsSession(Posts.Group, articles) { LowestListed = 1 };
            await _reader.ReadNextAsync(session, Posts.Group, await session.SelectGroupAsync(Posts.Group));

            articles.AddRange(Posts.File(100_001, "new.rar", 5));
            var newer = await _reader.ReadNextAsync(session, Posts.Group, await session.SelectGroupAsync(Posts.Group));
            var older = await _reader.ReadNextAsync(session, Posts.Group, await session.SelectGroupAsync(Posts.Group));

            Assert.Equal(("newer", 100_001L, 100_005L, 5), (newer.Direction, newer.First, newer.Last, newer.Articles));
            Assert.Equal(("older", 1L, 50_000L), (older.Direction, older.First, older.Last));
        }

        [Fact]
        public async Task AFileCutByTheEdgeOfAStretchIsOneFileOnceBothHalvesAreRead()
        {
            // 100 parts straddling 50,000/50,001, the seam between the first two stretches.
            List<OverviewLine> articles = [.. Posts.File(49_951, $"{Search}.rar", 100), .. Posts.File(100_000, "newest.rar", 1)];
            var session = new FakeNewsSession(Posts.Group, articles) { LowestListed = 1 };
            var status = await session.SelectGroupAsync(Posts.Group);

            await _reader.ReadNextAsync(session, Posts.Group, status);
            var half = Assert.Single(await _search.FindAsync(Search));
            Assert.False(half.Complete);

            await _reader.ReadNextAsync(session, Posts.Group, status);
            var whole = Assert.Single(Assert.Single(await _search.FindAsync(Search)).Files);
            Assert.Equal((100, 100, 49_951L, 50_050L), (whole.PartsTotal, whole.PartsSeen, whole.FirstArticle, whole.LastArticle));
            Assert.Equal(100 * 740_000L, whole.Bytes);
        }

        [Fact]
        public async Task AReleaseIsItsPostersFilesThatCarryTheSearchString()
        {
            await ReadAllAsync(AGroup());

            var release = Assert.Single(await _search.FindAsync($"abook.link - {Search}"));

            Assert.Equal("poster@example.test", release.Poster);
            Assert.Equal(3, release.Files.Count);
            Assert.True(release.Complete);
            Assert.Equal(110 * 740_000L, release.Bytes);
            Assert.Equal(Posts.Posted, release.PostedUtc);
        }

        [Fact]
        public async Task TwoPostsUnderOneStringAreTwoReleases()
        {
            await ReadAllAsync(
            [
                .. AGroup(),
                .. Posts.File(98_000, $"{Search}.rar", 5, poster: "reposter@example.test"),
            ]);

            Assert.Equal(2, (await _search.FindAsync(Search)).Count);
        }

        [Fact]
        public async Task ShortByAPartInFiftyIsStillWhole_ShortByMoreIsNot()
        {
            await ReadAllAsync(AGroup(missingFromTheFirst: [7, 8]));
            Assert.True(Assert.Single(await _search.FindAsync(Search)).Complete); // 108 of 110

            await _store.ClearAsync();
            await ReadAllAsync(AGroup(missingFromTheFirst: [1, 2, 3, 4, 5, 6]));
            Assert.False(Assert.Single(await _search.FindAsync(Search)).Complete); // 104 of 110
        }

        [Fact]
        public async Task TheNzbIsWrittenFromTheProvidersListing_ForTheReleasesFilesAlone()
        {
            var session = await ReadAllAsync(AGroup());
            session.Asked.Clear();
            var release = Assert.Single(await _search.FindAsync(Search));

            var nzb = XDocument.Load(new MemoryStream(await UsenetIndexSearch.WriteNzbAsync(session, Posts.Group, release)));

            // One request for the whole run: the three files sit side by side.
            Assert.Equal([(99_881L, 100_000L)], session.Asked);

            XNamespace ns = "http://www.newzbin.com/DTD/2003/nzb";
            var files = nzb.Root!.Elements(ns + "file").ToList();
            Assert.Equal(3, files.Count);
            Assert.All(files, file => Assert.Equal("poster@example.test", file.Attribute("poster")!.Value));
            Assert.All(files, file => Assert.Equal(Posts.Group, file.Element(ns + "groups")!.Element(ns + "group")!.Value));
            Assert.Equal([50, 50, 10], files.Select(file => file.Descendants(ns + "segment").Count()));

            var first = files[0].Descendants(ns + "segment").First();
            Assert.Equal($"{Search}.part1.rar.1@example.test", first.Value);
            Assert.Equal(("1", "740000"), (first.Attribute("number")!.Value, first.Attribute("bytes")!.Value));
            Assert.DoesNotContain(nzb.Descendants(ns + "segment"), segment => segment.Value.Contains("someone-elses"));
        }

        [Fact]
        public async Task TheResolverAnswersWithAnAddressTheDownloaderCanWriteAnNzbFrom()
        {
            var session = await ReadAllAsync(AGroup());
            var resolver = new UsenetIndexResolver(_search, _store, _activity);
            Assert.True(resolver.InService);

            var found = await resolver.ResolveAsync(Search);

            Assert.True(found.Succeeded);
            Assert.True(UsenetIndexLocator.TryParse(found.NzbUrl, out var locator));
            Assert.Equal((Posts.Group, Search, "poster@example.test"), (locator!.Group, locator.SearchString, locator.Poster));
            Assert.Equal(110 * 740_000L, found.Chosen!.SizeBytes);

            var source = new UsenetIndexNzbSource(
                new FakeNewsServer(() => session),
                new MemoryNewsServerSettings(NewsServerSettings.Empty with { Host = "news.example.test" }),
                _search);
            Assert.Contains("<segment", System.Text.Encoding.UTF8.GetString(await source.WriteAsync(locator)));
        }

        [Fact]
        public async Task AnEmptyIndexIsNotInService_AndAHalfReadOneDoesNotSayNo()
        {
            var resolver = new UsenetIndexResolver(_search, _store, _activity);
            Assert.False(resolver.InService);

            // One stretch read of a group that goes further back: not finding a release
            // says nothing yet about whether the provider has it.
            var session = new FakeNewsSession(Posts.Group, AGroup()) { LowestListed = 1 };
            var status = await session.SelectGroupAsync(Posts.Group);
            var step = await _reader.ReadNextAsync(session, Posts.Group, status);
            _activity.Read(step, await _store.GetCursorAsync(), status, 1, DateTime.UtcNow);

            var notYet = await resolver.ResolveAsync("zzNotPostedYet");
            Assert.True(resolver.InService);
            Assert.Equal(NzbResolutionFailure.Unavailable, notYet.Failure);
            Assert.Contains("2023-05-01", notYet.Detail);

            // Read to the start, the same question has an answer - and goes on having
            // one with the reading switched off and nothing in memory, as after a restart.
            await ReadAllAsync(AGroup(), lowestListed: 1);
            Assert.Equal(NzbResolutionFailure.NotIndexed, (await resolver.ResolveAsync("zzNotPostedYet")).Failure);

            var restarted = new UsenetIndexActivity();
            restarted.Off(await _store.GetCursorAsync(), hasServer: true);
            Assert.True(restarted.Snapshot.HasFiles);
            Assert.Equal(
                NzbResolutionFailure.NotIndexed,
                (await new UsenetIndexResolver(_search, _store, restarted).ResolveAsync("zzNotPostedYet")).Failure);
        }

        [Fact]
        public async Task WithItsRowSwitchedOffOrDeleted_WhatHasBeenReadIsNotOffered()
        {
            // A release found there could not be fetched: there is no server to ask
            // for its articles. So the chain is not sent to look.
            await ReadAllAsync(AGroup());
            var noServer = new UsenetIndexActivity();
            noServer.Off(await _store.GetCursorAsync(), hasServer: false);

            Assert.True(noServer.Snapshot.HasFiles);
            Assert.False(new UsenetIndexResolver(_search, _store, noServer).InService);
        }

        [Fact]
        public async Task AReleaseTheReadHasOnlyPartlyReachedIsIncomplete_NotAbsent()
        {
            await ReadAllAsync(AGroup(missingFromTheFirst: Enumerable.Range(1, 40)));

            var partial = await new UsenetIndexResolver(_search, _store, _activity).ResolveAsync(Search);

            Assert.Equal(NzbResolutionFailure.OnlyIncomplete, partial.Failure);
        }

        [Fact]
        public async Task AnIndexOfOneGroupWillNotBeReadIntoFromAnother()
        {
            await ReadAllAsync(AGroup());
            var other = new FakeNewsSession("alt.binaries.other", [.. Posts.File(1, "x.rar", 1)]);

            var refused = await Assert.ThrowsAsync<NewsServerException>(
                () => _reader.ReadNextAsync(other, "alt.binaries.other", new NewsGroupStatus(1, 1, 1)));

            Assert.Contains(Posts.Group, refused.Message);
        }

        [Fact]
        public async Task TheWordSearchedForIsTakenLiterally()
        {
            await ReadAllAsync([.. Posts.File(1, "100%_done.rar", 1), .. Posts.File(2, "100xydone.rar", 1)]);

            Assert.Single(await _store.FindAsync(["100%_d"], 10));
            Assert.Equal(2, (await _store.FindAsync(["DONE"], 10)).Count);

            // Every word given has to be there.
            Assert.Single(await _store.FindAsync(["done", "xy"], 10));
            Assert.Empty(await _store.FindAsync([], 10));
        }

        [Fact]
        public async Task AStringOfWordsIsFoundByAllOfThem()
        {
            await ReadAllAsync(
            [
                .. Posts.File(1, "The.Long.Chronicles.2020.rar", 2),
                .. Posts.File(10, "Another.Chronicles.2019.rar", 2, poster: "other@example.test"),
            ]);

            var release = Assert.Single(await _search.FindAsync("The Long Chronicles 2020"));

            Assert.Contains("The.Long.Chronicles.2020", release.Files[0].Subject);
        }
    }
}
