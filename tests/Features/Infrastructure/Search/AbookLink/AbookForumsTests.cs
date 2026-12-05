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
using Microsoft.Extensions.Configuration;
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

        private readonly Mock<IAbookForum> _new = new();

        private ServiceProvider Services(params (string Key, string Value)[] configured)
        {
            // The registrations the application makes, with each forum's reader stood
            // in for: it is the keys and what they resolve to that is under test.
            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
                .AddInMemoryCollection(configured.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value)))
                .Build());
            services.AddScoped(_ => _old.Object);
            services.AddKeyedScoped<IAbookForum>(
                AbookSite.Old, (provider, _) => provider.GetRequiredService<IAbookLinkBrowser>());
            services.AddKeyedScoped<IAbookForum>(AbookSite.New, (_, _) => _new.Object);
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
            Assert.Same(_new.Object, forums.For(AbookSite.New));
        }

        [Fact]
        public void WithNothingConfigured_EverythingIsSentToTheOldForum()
        {
            // The old forum is what every stored topic number refers to, and it goes on
            // working if the new one will not sign in.
            using var services = Services();
            var routing = services.GetRequiredService<IAbookSiteRouting>();

            Assert.Equal(AbookSite.Old, routing.Search);
            Assert.Equal(AbookSite.Old, routing.Boards);
        }

        [Theory]
        [InlineData("new", AbookSite.New)]
        [InlineData(" New ", AbookSite.New)]
        [InlineData("Old", AbookSite.Old)]
        // Not a forum: the old one, which is the one that cannot send a number astray.
        [InlineData("both", AbookSite.Old)]
        [InlineData("7", AbookSite.Old)]
        [InlineData("", AbookSite.Old)]
        public void WhatIsConfiguredIsReadForgivingly_AndAnythingElseIsTheOldForum(string configured, AbookSite expected)
        {
            using var services = Services(("AbookRouting:Search", configured));

            Assert.Equal(expected, services.GetRequiredService<IAbookSiteRouting>().Search);
        }

        [Fact]
        public void WithNoConfigurationAtAll_ItIsStillTheOldForum()
        {
            // Whatever composes the services without a configuration - a test, a tool -
            // gets the defaults, not a failure to start.
            var routing = new AbookSiteRouting();

            Assert.Equal(AbookSite.Old, routing.Search);
            Assert.Equal(AbookSite.Old, routing.Boards);
        }

        [Fact]
        public void EachKindOfQuestionIsRoutedByItself_FromConfiguration()
        {
            using var services = Services(("AbookRouting:Boards", "New"));
            var routing = services.GetRequiredService<IAbookSiteRouting>();

            // New posts are only on the new forum; the archive, with its edit dates, is
            // only whole on the old one. So the two are set apart.
            Assert.Equal(AbookSite.New, routing.Boards);
            Assert.Equal(AbookSite.Old, routing.Search);
        }

        [Theory]
        [InlineData("71604", AbookSite.Old, 71604, 71604)]
        [InlineData(" 71604 ", AbookSite.Old, 71604, 71604)]
        [InlineData("new:94704", AbookSite.New, 94704, -94704)]
        [InlineData("NEW:94704", AbookSite.New, 94704, -94704)]
        public void AReferenceSaysWhichForumNumberedIt(string stored, AbookSite site, int id, int ledgerKey)
        {
            var topic = AbookTopicRef.Parse(stored);

            Assert.Equal(new AbookTopicRef(site, id), topic);
            Assert.Equal(ledgerKey, topic!.Value.LedgerKey);

            // And says it again when written back, so nothing is lost on the way round.
            Assert.Equal(topic, AbookTopicRef.Parse(topic.Value.Reference));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("new:")]
        [InlineData("new:abc")]
        [InlineData("old:71604")]
        [InlineData("-5")]
        [InlineData("0")]
        [InlineData("https://abook.link/d/94704")]
        public void WhatIsNotAReferenceIsNotGuessedAt(string? stored) =>
            Assert.Null(AbookTopicRef.Parse(stored));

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

        [Fact]
        public async Task RoutedToTheNewForum_ASearchResultCarriesTheNewForumsNameForItsTopic()
        {
            _new.SetupGet(forum => forum.Site).Returns(AbookSite.New);
            _new.Setup(forum => forum.SearchAsync("dune", It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AbookBrowseResult(
                    true,
                    1,
                    [
                        new AbookCandidate(94704, "Frank Herbert - Dune", new AbookPost
                        {
                            Outcome = AbookParseOutcome.Complete,
                            Title = "Dune",
                            Author = "Frank Herbert"
                        })
                    ],
                    new AbookParseReport(),
                    null));

            using var services = Services(("AbookRouting:Search", "New"));
            var provider = new AbookLinkSearchProvider(
                services.GetRequiredService<IAbookForums>(),
                services.GetRequiredService<IAbookSiteRouting>(),
                NullLogger<AbookLinkSearchProvider>.Instance);

            var results = await provider.SearchAsync(
                new Indexer { Id = 3, Name = "Abook.link", Implementation = "AbookLink" }, "dune");

            // What is stored for later is the reference, and it has to come back as the
            // new forum's: read as a bare 94704 it would be fetched, and thanked, on the
            // old forum, where that number is another book.
            var result = Assert.Single(results);
            Assert.Equal("abook:new:94704", result.Id);
            Assert.Equal(AbookTopicRef.New(94704), AbookTopicRef.Parse(result.DownloadReference));
            Assert.Equal("https://abook.link/d/94704", result.ResultUrl);
            _old.VerifyNoOtherCalls();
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
