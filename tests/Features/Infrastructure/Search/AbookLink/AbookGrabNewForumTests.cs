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
using Listenarr.Application.Search.Guards;
using Listenarr.Application.Search.Nzb;
using Listenarr.Infrastructure.Search.AbookLink;
using Listenarr.Infrastructure.Search.Nzb;
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Infrastructure.Search.AbookLink
{
    /// <summary>
    /// Fetching a release that lives on the new forum: the same rules about when a
    /// thank is worth pressing, with the press itself made the new forum's way.
    ///
    /// <para>
    /// What must not happen is a number crossing between the forums. The new one
    /// renumbered every post it was given - the old forum's 107230 is its 94704 - so
    /// a thank or a fetch sent to the wrong forum lands on somebody else's book.
    /// </para>
    /// </summary>
    [Trait("Name", "AbookGrabNewForumTests")]
    [Trait("Category", "AbookLink")]
    public sealed class AbookGrabNewForumTests : BaseTests
    {
        private static readonly DateTime Now = new(2026, 12, 5, 18, 0, 0, DateTimeKind.Utc);

        private sealed class Index(string name, int order, bool holds) : INzbResolver
        {
            public string Name => name;
            public int Order => order;
            public bool IsMetered => false;
            public TimeSpan? Retention => TimeSpan.FromDays(1000);
            public List<string> Asked { get; } = [];

            public Task<NzbResolverResult> ResolveAsync(string searchString, CancellationToken ct = default)
            {
                Asked.Add(searchString);
                return Task.FromResult(holds
                    ? NzbResolverResult.Found(name, $"https://example.test/{name}.nzb", [])
                    : NzbResolverResult.Failed(name, NzbResolutionFailure.NotIndexed, "Nothing indexed."));
            }
        }

        private readonly FakeNewForum _site = new();
        private readonly HandClock _clock = new(Now);
        private readonly Mock<IAbookThankBudget> _thanks = new();
        private readonly Mock<IAbookReleaseGate> _oldForum = new();
        private readonly Index _index = new("NZBIndex", 10, holds: true);

        private AbookGrabResolver Resolver()
        {
            _oldForum.SetupGet(gate => gate.Site).Returns(AbookSite.Old);
            _thanks.Setup(budget => budget.TryReserveAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AbookThankReservation(true, 7, null, 1, null));

            return new AbookGrabResolver(
                new FixedGates(_oldForum.Object, new FlarumReleaseGate(_site.Client(new FlarumSession(), _clock))),
                new NzbResolverChain(
                    [_index],
                    new MeteredIndexYield(),
                    Mock.Of<IConfigurationService>(),
                    Mock.Of<IToastService>(),
                    _clock,
                    NullLogger<NzbResolverChain>.Instance),
                _thanks.Object,
                new AbookThankYield(),
                Mock.Of<IToastService>(),
                _clock,
                NullLogger<AbookGrabResolver>.Instance);
        }

        private FakeDiscussion Posted(bool locked, DateTime? createdAt = null)
        {
            var discussion = new FakeDiscussion
            {
                Id = 94704,
                FirstPostId = 113766,
                Title = "An Author - A Book (2026)",
                Locked = locked,
                CreatedAt = createdAt ?? Now.AddDays(-2)
            };
            _site.Discussions.Add(discussion);
            return discussion;
        }

        [Fact]
        public async Task AShutPostIsThankedOnItsFirstPost_AndThenFetched()
        {
            var discussion = Posted(locked: true);

            var grab = await Resolver().ResolveAsync(AbookTopicRef.New(94704), meteredAllowed: false, default);

            Assert.True(grab.Succeeded);
            Assert.True(grab.Thanked);
            Assert.Equal("https://example.test/NZBIndex.nzb", grab.NzbUrl);
            Assert.Equal([discussion.SearchString], _index.Asked);

            // Pressed on the post, whose number is not the discussion's, and said the
            // way the forum's own page says it.
            Assert.Contains("PATCH /api/posts/113766", _site.Requests);
            Assert.Equal(
                """{"data":{"type":"posts","id":"113766","attributes":{"isLiked":true}}}""",
                Assert.Single(_site.Written));
            _thanks.Verify(budget => budget.ReconcileAsync(7, true, null, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task TheThankIsFiledApartFromTheOldForumsNumbers()
        {
            Posted(locked: true);

            await Resolver().ResolveAsync(AbookTopicRef.New(94704), meteredAllowed: false, default);

            // One ledger, one column for the topic, two forums counting from one: the
            // new forum's are kept below zero, where the old forum's 94704 never is.
            _thanks.Verify(budget => budget.TryReserveAsync(-94704, It.IsAny<CancellationToken>()), Times.Once);
            _thanks.Verify(budget => budget.TryReserveAsync(94704, It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task APostAlreadyOpenToTheAccountIsNotThankedAgain()
        {
            // Every thank given on the old forum came across as one given here, so most
            // of what was ever fetched is already open.
            Posted(locked: false);

            var grab = await Resolver().ResolveAsync(AbookTopicRef.New(94704), meteredAllowed: false, default);

            Assert.True(grab.Succeeded);
            Assert.False(grab.Thanked);
            Assert.Equal(0, _site.Thanks);
            _thanks.Verify(
                budget => budget.TryReserveAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task WhenTheBudgetIsSpent_NothingIsPressed()
        {
            Posted(locked: true);
            var resolver = Resolver();
            _thanks.Setup(budget => budget.TryReserveAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AbookThankReservation(false, null, "120 thanks in the last hour.", 120, null));

            var grab = await resolver.ResolveAsync(AbookTopicRef.New(94704), meteredAllowed: false, default);

            Assert.False(grab.Succeeded);
            Assert.Equal(AbookGrabStages.SayThanks, grab.Stage);
            Assert.False(grab.Thanked);
            Assert.Equal(0, _site.Thanks);
        }

        [Fact]
        public async Task APostOlderThanTheIndexesKeepIsNotThanked_OnThisForumEither()
        {
            Posted(locked: true, createdAt: Now.AddDays(-1400));

            var grab = await Resolver().ResolveAsync(AbookTopicRef.New(94704), meteredAllowed: false, default);

            Assert.False(grab.Succeeded);
            Assert.Equal(AbookGrabStages.TooOld, grab.Stage);
            Assert.Equal(0, _site.Thanks);
            Assert.Empty(_index.Asked);
        }

        [Fact]
        public async Task ATopicTheForumNoLongerHasWasNeverOpened()
        {
            var grab = await Resolver().ResolveAsync(AbookTopicRef.New(115056), meteredAllowed: false, default);

            Assert.False(grab.Succeeded);
            Assert.Equal(AbookGrabStages.ReadTopic, grab.Stage);
            Assert.True(AbookGrabStages.NeverOpenedThePost(grab.Stage));
        }

        [Fact]
        public async Task ABareNumberIsTheOldForums_AndTheNewForumIsNotAskedAboutIt()
        {
            Posted(locked: true);
            _oldForum.Setup(gate => gate.ReadAsync(94704, It.IsAny<CancellationToken>()))
                .ReturnsAsync(AbookGateReading.Failed(AbookGrabStages.ReadTopic, "The old forum's own answer."));

            var grab = await Resolver().ResolveAsync(94704, meteredAllowed: false);

            // Every reference stored before the move is a bare number. Asked of the new
            // forum, 94704 is a different book - and a thank on it would be public.
            Assert.Equal("The old forum's own answer.", grab.Detail);
            Assert.Empty(_site.Requests);
        }
    }
}
