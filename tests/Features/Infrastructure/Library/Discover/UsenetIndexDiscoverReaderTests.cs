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
using Listenarr.Application.Search.Usenet;
using Listenarr.Domain.Audiobooks.Discover;
using Listenarr.Infrastructure.Library.Discover;
using Listenarr.Infrastructure.Search.Usenet;
using Listenarr.Tests.Common;
using Listenarr.Tests.Features.Infrastructure.Search.Usenet;

namespace Listenarr.Tests.Features.Infrastructure.Library.Discover
{
    /// <summary>
    /// What the own index offers the Suggested page: the posts that name themselves,
    /// newest first, a page of the index at a time.
    /// </summary>
    [Trait("Name", "UsenetIndexDiscoverReaderTests")]
    [Trait("Category", "UsenetIndex")]
    public sealed class UsenetIndexDiscoverReaderTests : BaseTests
    {
        private const string Uploader = "uploader@example.test";
        private static readonly DateTime Posted = new(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc);
        private static readonly DiscoverSelectedSection Everything = new("posts", "Everything posted");

        private readonly SqliteUsenetIndexStore _store;
        private readonly Mock<IDiscoverRepository> _discover = new();

        public UsenetIndexDiscoverReaderTests()
        {
            var paths = new Mock<IApplicationPathService>();
            var root = FileService.GetTempDirectory("usenet-index-discover");
            paths.Setup(p => p.ResolveFromConfig(It.IsAny<string[]>()))
                .Returns((string[] segments) => Path.Join([root, .. segments]));
            _store = new SqliteUsenetIndexStore(paths.Object);
        }

        private UsenetIndexDiscoverReader Reader(bool server = true) => new(
            _store,
            new MemoryNewsServerSettings(server ? NewsServerSettings.Empty with { Host = "news.example.test" } : NewsServerSettings.Empty),
            _discover.Object);

        private static IndexedFile File(long first, string subject, int parts = 10, int seen = -1, long bytes = 12_000_000) =>
            new($"{subject} yEnc (1/{parts})", Uploader, Posted.AddSeconds(first), first, first + parts - 1, parts, seen < 0 ? parts : seen, bytes);

        private Task ReadAsync(IReadOnlyCollection<IndexedFile> files, bool toTheStart = false) =>
            _store.AddAsync(
                files,
                new UsenetIndexCursor(Posts.Group, 1, files.Max(file => file.LastArticle), files.Count, 0, Posted, toTheStart, Posted));

        /// <summary>Files nobody could name, one article each, standing in for the rest of the group.</summary>
        private static IEnumerable<IndexedFile> Noise(long from, int count) =>
            Enumerable.Range(0, count).Select(index => File(from + (index * 10L), $"\"q8f3k29dk{index + from}x7.bin\"", parts: 1));

        [Fact]
        public async Task WithNoIndexSetUp_OrNothingReadYet_TheTabSaysWhichAndWhereToGo()
        {
            Assert.Contains("Add one under Settings", await Reader(server: false).UnavailableReasonAsync());
            Assert.Contains("Start reading", await Reader().UnavailableReasonAsync());

            await ReadAsync([File(100, "\"q8f3k29dk2l0s9d8f7x.bin\"")]);

            Assert.Null(await Reader().UnavailableReasonAsync());
        }

        [Fact]
        public async Task ItListsThePostsThatNameThemselves_Whole_NewestFirst()
        {
            await ReadAsync(
            [
                File(100, "Jane Roe - The Long Night (2019) 1/2 \"The Long Night.mp3\""),
                File(110, "Jane Roe - The Long Night (2019) 2/2 \"The Long Night.par2\""),
                File(200, "[1/2] - \"q8f3k29dk2l0s9d8f7x.part1.rar\""),
                File(210, "[2/2] - \"q8f3k29dk2l0s9d8f7x.part2.rar\""),
                // Half of it has arrived: not offered until the read has the rest.
                File(300, "Ann Lee - Half Read (2020) 1/2 \"Half Read.mp3\"", seen: 4),
                File(310, "Ann Lee - Half Read (2020) 2/2 \"Half Read.par2\"", seen: 4),
                // A cover posted alone under a readable name.
                File(400, "\"Some Readable Cover Art.mp3\"", bytes: 400_000),
                File(500, "Sam.Poe-Glass.Harbor-2021-AUDiOBOOK-MP3 [1/2] - \"01-glass_harbor.mp3\""),
                File(510, "Sam.Poe-Glass.Harbor-2021-AUDiOBOOK-MP3 [2/2] - \"02-glass_harbor.mp3\""),
            ]);

            var page = await Reader().GetPageAsync(Everything, 1);

            Assert.True(page.Succeeded);
            Assert.Equal(
                [("Glass Harbor", "Sam Poe"), ("The Long Night", "Jane Roe")],
                page.Items.Select(item => (item.Book.Title, item.Book.Authors.Single())));

            var first = page.Items[0];
            Assert.Equal("Sam.Poe-Glass.Harbor-2021-AUDiOBOOK-MP3", first.SourceNote);
            Assert.Equal(Posted.AddSeconds(500), first.PostedAt);
            Assert.False(first.Resolved);
            Assert.Null(first.Book.Asin);

            // Read again, the same post is the same row.
            Assert.Equal(
                page.Items.Select(item => item.ExternalId),
                (await Reader().GetPageAsync(Everything, 1)).Items.Select(item => item.ExternalId));
        }

        [Fact]
        public async Task APostLyingAcrossTheEdgeOfAPageIsListedOnce_Whole_WhereItsNewestFileFalls()
        {
            // 5,700 files, newest first: the post's four sit two either side of the
            // five-thousandth, which is where the first page ends.
            const int total = UsenetIndexDiscoverReader.FilesAPage + 700;
            var files = Noise(10, 698)
                .Concat(Enumerable.Range(0, 4).Select(part =>
                    File(6_980 + 10 + (part * 10L), $"Jane Roe - The Long Night (2019) {part + 1}/4 \"The Long Night {part + 1}.mp3\"")))
                .Concat(Noise(7_100, total - 702))
                .ToList();
            await ReadAsync(files, toTheStart: true);

            var first = await Reader().GetPageAsync(Everything, 1);
            var second = await Reader().GetPageAsync(Everything, 2);

            Assert.Equal("Jane Roe - The Long Night (2019)", Assert.Single(first.Items).SourceNote);
            Assert.True(first.HasMore);
            Assert.True(second.Succeeded);
            Assert.Empty(second.Items);
            Assert.False(second.HasMore);
        }

        [Fact]
        public async Task APageTheReadHasNotFilledIsWaitedFor_NotGivenOutHalfFull_ExceptTheFirst()
        {
            await ReadAsync([.. Noise(10, UsenetIndexDiscoverReader.FilesAPage + 200)]);

            var first = await Reader().GetPageAsync(Everything, 1);
            var second = await Reader().GetPageAsync(Everything, 2);

            Assert.True(first.Succeeded);
            Assert.True(second.NotYet);
            Assert.False(second.Succeeded);
            Assert.Contains("not read that far back yet", second.Reason);
        }

        [Fact]
        public async Task ItsSectionsAreGenres_AndEverythingIsReadIntoOneStream()
        {
            // Everything the source holds, wherever it stands: a post already moved
            // under a followed genre still counts towards what that genre offers.
            _discover
                .Setup(d => d.GetSourceItemsAsync(DiscoverSources.UsenetIndex, It.IsAny<CancellationToken>()))
                .ReturnsAsync(
                [
                    new DiscoverItem { Enriched = true, Book = new DiscoverBook { Title = "The Long Night", Genres = ["Horror"] } },
                ]);
            var reader = Reader();

            var options = await reader.ListSectionsAsync();

            Assert.Equal(("Horror", 1), (options[0].Name, options[0].Count));
            Assert.Equal(Everything.Id, reader.Stream!.Id);
            Assert.Equal(
                options[0].Id,
                reader.Shelve(new DiscoverBook { Genres = ["Horror"] }, lookedUp: true, [new DiscoverSelectedSection(options[0].Id, "Horror")]));
            Assert.Equal(20, ((IDiscoverSourceReader)reader).BooksAPage);

            // A generated name let in by an earlier rule is not one it would list now.
            Assert.True(reader.StillLists(new DiscoverItem { SourceNote = "Jane Roe - The Long Night (2019)" }));
            Assert.False(reader.StillLists(new DiscoverItem { SourceNote = "[kR7mWqa2ZxoLp9TbeY4]" }));
        }
    }
}
