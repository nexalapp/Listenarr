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
using System.Net;
using Listenarr.Application.Search.Guards;
using Listenarr.Application.Search.Nzb;
using Listenarr.Infrastructure.HostedServices;
using Listenarr.Infrastructure.Search.AbookLink;
using Listenarr.Infrastructure.Search.Nzb;
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Infrastructure.Search.AbookLink
{
    /// <summary>
    /// That a thank is not pressed for a post the indexes have already dropped.
    ///
    /// <para>
    /// A thank is public, cannot be taken back, and there are a hundred and twenty an
    /// hour. Binsearch keeps a post 700 days and NZBIndex 1,000, so a post older than
    /// both can only be on the metered index - and with that one not being asked, a
    /// thank pressed to read the search string buys nothing at all.
    /// </para>
    /// </summary>
    [Trait("Name", "AbookGrabResolverAgeTests")]
    [Trait("Category", "AbookLink")]
    public sealed class AbookGrabResolverAgeTests : BaseTests
    {
        private static readonly DateTime Now = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

        // As a release is laid out: a heading first, so the fields start on lines of
        // their own, and the search string under the forum's "Hidden content" once thanked.
        private const string Identity =
            "General Information<br />===================<br />Title: A Book<br />Author: An Author<br />";
        private const string Gated = Identity + "You must thank this post to see the content.<br />";
        private const string Shown =
            Identity + "Hidden content:<br />Search:<br />Code:<br />deadbeefdeadbeefdeadbeefdeadbeef<br />";

        private const string FourYearsAgo = "March 02, 2022, 09:15:00 AM";

        private sealed class Clock : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
        }

        private sealed class Index(string name, int order, int? keepsDays, bool metered = false) : INzbResolver
        {
            public string Name => name;
            public int Order => order;
            public bool IsMetered => metered;
            public TimeSpan? Retention => keepsDays is { } days ? TimeSpan.FromDays(days) : null;
            public int Asked { get; private set; }

            /// <summary>What it says when asked; nothing held, unless a test says otherwise.</summary>
            public bool Holds { get; set; }

            public Task<NzbResolverResult> ResolveAsync(string searchString, CancellationToken ct = default)
            {
                Asked++;
                return Task.FromResult(Holds
                    ? NzbResolverResult.Found(name, $"https://example.test/{name}.nzb", [])
                    : NzbResolverResult.Failed(name, NzbResolutionFailure.NotIndexed, "Nothing indexed."));
            }
        }

        private sealed class Harness
        {
            private readonly string _posted;
            private readonly string _edit;
            private readonly string _title;
            private readonly bool _alreadyShown;

            public Harness(string? posted, string edit = "", string title = "An Author - A Book (2022)", bool alreadyShown = false)
            {
                _posted = posted is null ? string.Empty : $"&#171; <strong> on:</strong> {posted} &#187;";
                _edit = edit;
                _title = title;
                _alreadyShown = alreadyShown;

                var handler = new DelegatingHandlerMock((request, _) =>
                {
                    var url = request.RequestUri!.ToString();
                    Requested.Add(url);
                    var thanking = url.Contains("action=thank", StringComparison.Ordinal);
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(Page(thanking || _alreadyShown ? Shown : Gated))
                    });
                });

                var indexers = new Mock<IIndexerRepository>();
                indexers.Setup(repository => repository.GetAllAsync(It.IsAny<CancellationToken>()))
                    .ReturnsAsync([
                        new Indexer
                        {
                            Id = 1,
                            Name = "Abook.link",
                            Implementation = "AbookLink",
                            AdditionalSettings = """{"abook_session_cookie":"PHPSESSID=test"}"""
                        }
                    ]);

                var secrets = new Mock<ISecretProtector>();
                secrets.Setup(protector => protector.Unprotect(It.IsAny<string>())).Returns<string>(value => value);

                Thanks.Setup(budget => budget.TryReserveAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new AbookThankReservation(true, 7, null, 1, null));

                var clock = new Clock();
                var availability = new AbookLinkAvailability(
                    new AbookLinkOutage(), Mock.Of<IToastService>(), clock, NullLogger<AbookLinkAvailability>.Instance);

                Resolver = new AbookGrabResolver(
                    new FixedGates(new SmfReleaseGate(
                        new AbookLinkClient(
                            new HttpClient(handler), new LaneRegistry(), availability, NullLogger<AbookLinkClient>.Instance),
                        new AbookLinkSession(new HttpClient(handler), availability, NullLogger<AbookLinkSession>.Instance),
                        indexers.Object,
                        secrets.Object,
                        clock,
                        NullLogger<SmfReleaseGate>.Instance)),
                    new NzbResolverChain(
                        [NzbIndex, Binsearch, NzbKing],
                        new MeteredIndexYield(),
                        Mock.Of<IConfigurationService>(),
                        Mock.Of<IToastService>(),
                        clock,
                        NullLogger<NzbResolverChain>.Instance),
                    Thanks.Object,
                    new AbookThankYield(),
                    Mock.Of<IToastService>(),
                    clock,
                    NullLogger<AbookGrabResolver>.Instance);
            }

            public Index NzbIndex { get; } = new("NZBIndex", 10, 1000);

            public Index Binsearch { get; } = new("Binsearch", 20, 700);

            public Index NzbKing { get; } = new("NZBKing", 30, null, metered: true);

            public Mock<IAbookThankBudget> Thanks { get; } = new();

            public List<string> Requested { get; } = [];

            public AbookGrabResolver Resolver { get; }

            public bool Thanked => Requested.Any(url => url.Contains("action=thank", StringComparison.Ordinal));

            // SMF's stock topic template: the date in the header above the post's body,
            // the edit beneath it, and the thank link among the post's buttons.
            private string Page(string body) => $"""
                <html><head><title>abook.link - {_title}</title></head><body>
                <div class="keyinfo">
                  <h5 id="subject_900"><a href="https://old.abook.link/book/index.php?topic=71604.msg900#msg900">{_title}</a></h5>
                  <div class="smalltext">{_posted}</div>
                  <div id="msg_900_quick_mod"></div>
                </div>
                <ul class="quickbuttons"><li><a href="https://old.abook.link/book/index.php?action=thank;msg=900;member=12;topic=71604">Say Thanks</a></li></ul>
                <div class="post"><div class="inner" id="msg_900">{body}</div></div>
                <div class="moderatorbar">
                  <div class="smalltext modified" id="modified_900">{_edit}</div>
                  <div class="smalltext reportlinks"><a href="#">Report to moderator</a></div>
                </div>
                </body></html>
                """;
        }

        [Fact]
        public async Task APostOlderThanEveryFreeIndexKeeps_IsNotThanked_WhileTheMeteredIndexIsNotAsked()
        {
            var harness = new Harness(FourYearsAgo);

            var grab = await harness.Resolver.ResolveAsync(71604, meteredAllowed: false);

            Assert.False(harness.Thanked);
            harness.Thanks.Verify(
                budget => budget.TryReserveAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
            Assert.Equal(0, harness.NzbIndex.Asked + harness.Binsearch.Asked + harness.NzbKing.Asked);

            Assert.False(grab.Succeeded);
            Assert.False(grab.Thanked);
            Assert.Equal(AbookGrabStages.TooOld, grab.Stage);
            Assert.Contains("1,739 days ago", grab.Detail);
            Assert.Contains("not thanked", grab.Detail);

            // Waiting on the one index that could hold it, not written off: it is asked
            // the day that index may be.
            Assert.True(grab.Resolution!.WaitingOnMetered);
            Assert.Contains(grab.Resolution.Attempts, attempt =>
                attempt.Resolver == "Binsearch" && attempt.Detail!.Contains("keeps 700", StringComparison.Ordinal));
        }

        [Fact]
        public async Task TheSamePost_IsThanked_WhenTheMeteredIndexMayBeAsked_AndOnlyThatOneIs()
        {
            var harness = new Harness(FourYearsAgo);
            harness.NzbKing.Holds = true;

            var grab = await harness.Resolver.ResolveAsync(71604, meteredAllowed: true);

            Assert.True(harness.Thanked);
            Assert.True(grab.Succeeded);
            Assert.Equal(1, harness.NzbKing.Asked);
            Assert.Equal(0, harness.NzbIndex.Asked + harness.Binsearch.Asked);
        }

        [Fact]
        public async Task APostOneIndexStillKeeps_IsThanked_AndTheOtherIsLeftUnasked()
        {
            // 917 days: inside NZBIndex's thousand, outside Binsearch's seven hundred.
            var harness = new Harness("June 01, 2024, 09:15:00 AM");

            var grab = await harness.Resolver.ResolveAsync(71604, meteredAllowed: false);

            Assert.True(harness.Thanked);
            Assert.Equal(1, harness.NzbIndex.Asked);
            Assert.Equal(0, harness.Binsearch.Asked);
            Assert.Equal(AbookGrabStages.ResolveNzb, grab.Stage);
        }

        [Fact]
        public async Task AnOldPostEditedLastMonth_IsAsNewAsItsEdit()
        {
            var harness = new Harness(
                FourYearsAgo, edit: "&#171; <em>Last Edit: November 20, 2026, 08:00:00 AM by An Uploader</em> &#187;");
            harness.Binsearch.Holds = true;

            var grab = await harness.Resolver.ResolveAsync(71604, meteredAllowed: false);

            Assert.True(harness.Thanked);
            Assert.True(grab.Succeeded);
            Assert.Equal(1, harness.NzbIndex.Asked);
            Assert.Equal(1, harness.Binsearch.Asked);
        }

        [Fact]
        public async Task APageThatDoesNotSayWhenItWasPosted_IsTreatedAsNew()
        {
            // Unknown is never old. If the forum changes how it prints a date, the
            // check stops helping; it must not start refusing.
            var harness = new Harness(posted: null);

            await harness.Resolver.ResolveAsync(71604, meteredAllowed: false);

            Assert.True(harness.Thanked);
            Assert.Equal(1, harness.NzbIndex.Asked);
            Assert.Equal(1, harness.Binsearch.Asked);
        }

        [Fact]
        public async Task AnOldPostAlreadyShowingItsSearchString_CostsNoThank_AndStillAsksNobodyWhoDroppedIt()
        {
            var harness = new Harness(FourYearsAgo, alreadyShown: true);

            var grab = await harness.Resolver.ResolveAsync(71604, meteredAllowed: false);

            Assert.False(harness.Thanked);
            Assert.Equal(0, harness.NzbIndex.Asked + harness.Binsearch.Asked + harness.NzbKing.Asked);
            Assert.Equal(AbookGrabStages.ResolveNzb, grab.Stage);
            Assert.True(grab.Resolution!.WaitingOnMetered);
        }

        [Fact]
        public async Task ARequestIsRefusedBeforeItIsThanked()
        {
            var harness = new Harness("November 30, 2026, 10:11:12 AM", title: "[REQUEST] Someone - A Book (2024)");

            var grab = await harness.Resolver.ResolveAsync(71604, meteredAllowed: true);

            Assert.False(harness.Thanked);
            Assert.False(grab.Thanked);
            Assert.Equal("Classify", grab.Stage);
        }
    }
}
