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
using Listenarr.Application.Search.Usenet;
using Listenarr.Infrastructure.Search.Providers.UsenetIndex;
using Listenarr.Infrastructure.Search.Usenet;
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Infrastructure.Search.Usenet
{
    /// <summary>
    /// The own index searched by title, the way every other indexer is, against the
    /// index's real file and a group held in memory.
    /// </summary>
    [Trait("Name", "UsenetIndexTitleSearchTests")]
    [Trait("Category", "UsenetIndex")]
    public sealed class UsenetIndexTitleSearchTests : BaseTests
    {
        private const string Herbert = "herbert@example.test";

        private readonly SqliteUsenetIndexStore _store;
        private readonly UsenetIndexReader _reader;
        private readonly UsenetIndexSearch _search;
        private readonly UsenetIndexSearchProvider _titles;
        private readonly Indexer _row = new() { Id = 7, Name = "Own index", Implementation = UsenetIndexRow.Implementation };

        public UsenetIndexTitleSearchTests()
        {
            var paths = new Mock<IApplicationPathService>();
            var root = FileService.GetTempDirectory("usenet-index-titles");
            paths.Setup(p => p.ResolveFromConfig(It.IsAny<string[]>()))
                .Returns((string[] segments) => Path.Join([root, .. segments]));
            _store = new SqliteUsenetIndexStore(paths.Object);
            _reader = new UsenetIndexReader(_store, TimeProvider.System);
            _search = new UsenetIndexSearch(_store);
            _titles = new UsenetIndexSearchProvider(_search, _store, NullLogger<UsenetIndexSearchProvider>.Instance);
        }

        /// <summary>
        /// Two books of one series from one poster, months of the group apart; the first
        /// of them again from somebody else; and a book that has nothing to do with it.
        /// </summary>
        private static List<OverviewLine> AGroup(IEnumerable<int>? missingFromDune = null) =>
        [
            .. Posts.File(10_000, "Frank Herbert - Dune - 01.mp3", 20, Herbert, 1, 2, missing: missingFromDune),
            .. Posts.File(10_020, "Frank Herbert - Dune - 02.mp3", 20, Herbert, 2, 2),
            .. Posts.File(30_000, "Herbert, Frank - Dune (Unabridged).m4b", 30, "someone@example.test"),
            .. Posts.File(40_000, "Ted Chiang - Exhalation.m4b", 30, "someone@example.test"),
            .. Posts.File(60_000, "Frank Herbert - Dune Messiah - 01.mp3", 20, Herbert, 1, 2),
            .. Posts.File(60_020, "Frank Herbert - Dune Messiah - 02.mp3", 20, Herbert, 2, 2),
        ];

        private async Task<FakeNewsSession> ReadAllAsync(List<OverviewLine> articles)
        {
            var session = new FakeNewsSession(Posts.Group, articles);
            var status = await session.SelectGroupAsync(Posts.Group);
            while (!(await _reader.ReadNextAsync(session, Posts.Group, status)).NothingToRead)
            {
            }

            return session;
        }

        private Task<List<IndexerSearchResult>> SearchAsync(string title, string author) =>
            _titles.SearchAsync(_row, $"{author} {title}", null, new SearchRequest { Title = title, Author = author });

        [Fact]
        public async Task ATitleFindsEveryPostWhoseSubjectsCarryIt_EachAsAReleaseOfItsOwn()
        {
            await ReadAllAsync(AGroup());

            var found = (await SearchAsync("Dune", "Frank Herbert")).OrderBy(result => result.Title, StringComparer.Ordinal).ToList();

            // The poster's two books are two releases though both carry the words: they
            // sit in different parts of the group. Which of the three is the book asked
            // for is the matcher's to say, as it is for any indexer's answers.
            Assert.Equal(
                ["Frank Herbert - Dune", "Frank Herbert - Dune Messiah", "Herbert, Frank - Dune (Unabridged)"],
                found.Select(result => result.Title));

            var dune = found[0];
            Assert.Equal(("Frank Herbert", "Dune"), (dune.Artist, dune.Album));
            Assert.Equal((2, 40 * 740_000L, "MP3", "Usenet"), (dune.Files, dune.Size, dune.Format, dune.DownloadType));
            Assert.Equal((7, "Own index", "UsenetIndex"), (dune.IndexerId, dune.Source, dune.IndexerImplementation));
            Assert.StartsWith("usenet-index:", dune.Id, StringComparison.Ordinal);
            Assert.Equal(3, found.Select(result => result.Id).Distinct().Count());
            Assert.Equal("M4B", found[2].Format);
        }

        [Fact]
        public async Task WhatASearchFindsCanBeSent_AndItIsThatPostAndNotThePostersOther()
        {
            var session = await ReadAllAsync(AGroup());
            var messiah = (await SearchAsync("Dune", "Frank Herbert")).Single(result => result.Title.EndsWith("Messiah", StringComparison.Ordinal));
            Assert.True(UsenetIndexLocator.TryParse(messiah.NzbUrl, out var locator));
            session.Asked.Clear();

            var source = new UsenetIndexNzbSource(
                new FakeNewsServer(() => session),
                new MemoryNewsServerSettings(NewsServerSettings.Empty with { Host = "news.example.test" }),
                _search);
            var nzb = System.Text.Encoding.UTF8.GetString(await source.WriteAsync(locator!));

            Assert.Contains("Dune Messiah - 01.mp3", nzb);
            Assert.Contains("Dune Messiah - 02.mp3", nzb);
            Assert.DoesNotContain("Dune - 01.mp3", nzb);
            Assert.Equal([(60_000L, 60_039L)], session.Asked);
        }

        [Fact]
        public async Task AnAddressStillFindsItsPostAfterTheReadHasAddedToIt()
        {
            // Taken when only the second file had been read, the address names an
            // article of that file; the post is found by it once the first has arrived.
            var session = await ReadAllAsync(AGroup());
            var source = new UsenetIndexNzbSource(
                new FakeNewsServer(() => session),
                new MemoryNewsServerSettings(NewsServerSettings.Empty with { Host = "news.example.test" }),
                _search);

            var nzb = System.Text.Encoding.UTF8.GetString(
                await source.WriteAsync(new UsenetIndexLocator(Posts.Group, "dune herbert", Herbert, 10_025)));

            Assert.Contains("Frank Herbert - Dune - 01.mp3", nzb);
            Assert.DoesNotContain("Messiah", nzb);
        }

        [Fact]
        public async Task AReleaseTheReadHasOnlyPartlyReachedIsNotOffered()
        {
            await ReadAllAsync(AGroup(missingFromDune: Enumerable.Range(1, 15)));

            var found = await SearchAsync("Dune", "Frank Herbert");

            Assert.DoesNotContain(found, result => result.Title == "Frank Herbert - Dune");
            Assert.Contains(found, result => result.Title == "Frank Herbert - Dune Messiah");
        }

        [Fact]
        public async Task NothingIsFoundInAnIndexThatHasReadNothing_OrForASearchWithNoWords()
        {
            Assert.Empty(await SearchAsync("Dune", "Frank Herbert"));

            await ReadAllAsync(AGroup());

            Assert.Empty(await _titles.SearchAsync(_row, " - "));
            Assert.Empty(await SearchAsync("The Left Hand of Darkness", "Ursula K. Le Guin"));
        }
    }
}
