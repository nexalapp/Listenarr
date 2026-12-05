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
using Listenarr.Application.Search.AbookLink;
using Listenarr.Infrastructure.Search.AbookLink;
using Listenarr.Infrastructure.Search.Providers.AbookLink;
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Infrastructure.Search.AbookLink
{
    /// <summary>
    /// That there are two forums, that a caller gets the one it names, and that nothing
    /// read from one is mistaken for the other's.
    ///
    /// <para>
    /// On 2026-12-05 abook.link was replaced by a different forum and the old one moved
    /// to old.abook.link. The two number their posts independently, so "topic 71604"
    /// names a different book on each.
    /// </para>
    /// </summary>
    [Trait("Name", "AbookForumsTests")]
    [Trait("Category", "Infrastructure")]
    public sealed class AbookForumsTests : BaseTests
    {
        private readonly Mock<IAbookLinkBrowser> _old = new();

        private ServiceProvider Services()
        {
            // The registrations the application makes, with the old forum's reader
            // stood in for: it is the keys and what they resolve to that is under test.
            var services = new ServiceCollection();
            services.AddScoped(_ => _old.Object);
            services.AddKeyedScoped<IAbookForum>(
                AbookSite.Old, (provider, _) => provider.GetRequiredService<IAbookLinkBrowser>());
            services.AddKeyedScoped<IAbookForum, FlarumAbookForum>(AbookSite.New);
            services.AddScoped<IAbookForums, AbookForums>();
            services.AddSingleton<IAbookSiteRouting, AbookSiteRouting>();
            return services.BuildServiceProvider();
        }

        [Fact]
        public void EachSiteGetsItsOwnReader()
        {
            using var services = Services();
            var forums = services.GetRequiredService<IAbookForums>();

            Assert.Same(_old.Object, forums.For(AbookSite.Old));
            Assert.IsType<FlarumAbookForum>(forums.For(AbookSite.New));
            Assert.Equal(AbookSite.New, forums.For(AbookSite.New).Site);
        }

        [Fact]
        public void UntilTheNewForumCanBeRead_EverythingIsSentToTheOldOne()
        {
            var routing = new AbookSiteRouting();

            Assert.Equal(AbookSite.Old, routing.Search);
            Assert.Equal(AbookSite.Old, routing.Boards);
        }

        [Fact]
        public async Task TheNewForumSaysItIsNotConnected_AndAsksNobodyElseInstead()
        {
            using var services = Services();
            var forum = services.GetRequiredService<IAbookForums>().For(AbookSite.New);

            var search = await forum.SearchAsync("dune", 5);
            var topic = await forum.GetTopicAsync(71604);
            var boards = await forum.ListBoardsAsync();
            var page = await forum.BoardTopicsAsync("7", 1);

            Assert.False(search.Succeeded);
            Assert.False(topic.Succeeded);
            Assert.False(boards.Succeeded);
            Assert.False(page.Succeeded);
            Assert.Contains("not connected yet", search.Reason);
            Assert.Contains("invitation", boards.Reason);

            // A request for the new forum that quietly read the old one would return a
            // different book under the same number.
            _old.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task ASearchGoesToTheForumRoutingNames_AndItsResultsSayWhichForumTheyAreFrom()
        {
            _old.SetupGet(forum => forum.Site).Returns(AbookSite.Old);
            _old.Setup(forum => forum.SearchAsync("dune", It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AbookBrowseResult(
                    true,
                    1,
                    [
                        new AbookCandidate(71604, "Frank Herbert - Dune", new AbookPost
                        {
                            Outcome = AbookParseOutcome.Complete,
                            Title = "Dune",
                            Author = "Frank Herbert"
                        })
                    ],
                    new AbookParseReport(),
                    null));

            using var services = Services();
            var provider = new AbookLinkSearchProvider(
                services.GetRequiredService<IAbookForums>(),
                services.GetRequiredService<IAbookSiteRouting>(),
                NullLogger<AbookLinkSearchProvider>.Instance);

            var results = await provider.SearchAsync(
                new Indexer { Id = 3, Name = "Abook.link", Implementation = "AbookLink" }, "dune");

            var result = Assert.Single(results);
            Assert.Equal("abook:71604", result.Id);
            Assert.Equal("https://old.abook.link/book/index.php?topic=71604", result.ResultUrl);
            Assert.Equal("https://old.abook.link/book/index.php?topic=71604", result.SourceLink);
        }

        [Theory]
        [InlineData(AbookSite.Old, "abook:71604", "https://old.abook.link/book/index.php?topic=71604")]
        [InlineData(AbookSite.New, "abook:new:71604", "https://abook.link/d/71604")]
        public void ATopicNumberIsAlwaysWrittenWithItsForum(AbookSite site, string id, string url)
        {
            // The plain form stays the old forum's: every result stored before the move
            // is one. A new-forum id does not parse as a plain topic number, which is
            // what keeps it out of the old forum's grab path.
            Assert.Equal(id, AbookSites.ResultId(site, 71604));
            Assert.Equal(url, AbookSites.TopicUrl(site, 71604));
            Assert.False(int.TryParse(AbookSites.ResultId(AbookSite.New, 71604)["abook:".Length..], out _));

            // What the fetching path reads is the reference, and it reads a number.
            Assert.Equal("71604", AbookSites.Reference(AbookSite.Old, 71604));
            Assert.False(int.TryParse(AbookSites.Reference(AbookSite.New, 71604), out _));
        }

        [Theory]
        [InlineData("https://abook.link/book/index.php?topic=71604", "https://old.abook.link/book/index.php?topic=71604")]
        [InlineData("https://ABOOK.link/book/index.php?board=7.20", "https://old.abook.link/book/index.php?board=7.20")]
        [InlineData("https://old.abook.link/book/index.php?topic=71604", "https://old.abook.link/book/index.php?topic=71604")]
        [InlineData("https://abook.link/d/812", "https://abook.link/d/812")]
        [InlineData("https://www.audible.com/pd/B0036NC0V2", "https://www.audible.com/pd/B0036NC0V2")]
        [InlineData(null, null)]
        public void ALinkSavedBeforeTheMoveOpensWhereThePageIsNow(string? saved, string? expected) =>
            Assert.Equal(expected, AbookSites.Current(saved));
    }
}
