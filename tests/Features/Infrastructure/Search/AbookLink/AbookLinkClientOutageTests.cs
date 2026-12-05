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
using Listenarr.Application.Search.AbookLink;
using Listenarr.Application.Search.Guards;
using Listenarr.Infrastructure.HostedServices;
using Listenarr.Infrastructure.Search.AbookLink;
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Infrastructure.Search.AbookLink
{
    /// <summary>
    /// That abook.link is left alone once it has stopped answering.
    ///
    /// <para>
    /// On 2026-12-05 the forum was replaced by a different one at the same address. Every
    /// address the client asks for answered 404 from 10:08 UTC, and it went on asking at
    /// nine requests a minute for as long as anyone took to notice - 1,666 books were
    /// written down as "nobody holds this" in the meantime, on the strength of a search
    /// that had not run.
    /// </para>
    /// </summary>
    [Trait("Name", "AbookLinkClientOutageTests")]
    [Trait("Category", "Infrastructure")]
    public sealed class AbookLinkClientOutageTests : BaseTests
    {
        private const string Cookie = "PHPSESSID=test";

        private static readonly DateTime Start = new(2026, 12, 5, 10, 8, 0, DateTimeKind.Utc);

        private sealed class Clock(DateTime utc) : TimeProvider
        {
            public DateTime Utc { get; set; } = utc;

            public override DateTimeOffset GetUtcNow() => new(Utc, TimeSpan.Zero);
        }

        private sealed class Harness
        {
            public Harness()
            {
                var handler = new DelegatingHandlerMock((_, _) =>
                {
                    Requests++;
                    return Task.FromResult(new HttpResponseMessage(Status)
                    {
                        Content = new StringContent(Body)
                    });
                });

                var availability = new AbookLinkAvailability(
                    new AbookLinkOutage(), Toasts.Object, Clock, NullLogger<AbookLinkAvailability>.Instance);

                Client = new AbookLinkClient(
                    new HttpClient(handler), new LaneRegistry(), availability, NullLogger<AbookLinkClient>.Instance);
                Session = new AbookLinkSession(
                    new HttpClient(handler), availability, NullLogger<AbookLinkSession>.Instance);
            }

            public AbookLinkSession Session { get; }

            public HttpStatusCode Status { get; set; } = HttpStatusCode.NotFound;

            public string Body { get; set; } = """{"errors":[{"status":"404","code":"not_found"}]}""";

            public int Requests { get; private set; }

            public Clock Clock { get; } = new(Start);

            public Mock<IToastService> Toasts { get; } = new();

            public AbookLinkClient Client { get; }

            public async Task SearchAsync(int times)
            {
                for (var ask = 0; ask < times; ask++)
                {
                    await Client.SearchAsync(Cookie, "dune");
                }
            }
        }

        [Fact]
        public async Task AFewErrorsDoNotStopTheAsking()
        {
            // A topic that has been removed answers 404 on a forum that is otherwise fine.
            var harness = new Harness();

            await harness.SearchAsync(7);
            var eighth = await harness.Client.GetTopicAsync(Cookie, 1000);

            Assert.Equal(8, harness.Requests);
            Assert.Equal("abook.link returned HTTP 404.", eighth.Reason);
        }

        [Fact]
        public async Task AfterEightInARowNothingMoreIsSent_WhateverIsAskedFor()
        {
            var harness = new Harness();
            await harness.SearchAsync(8);

            var search = await harness.Client.SearchAsync(Cookie, "dune");
            var topic = await harness.Client.GetTopicAsync(Cookie, 1000);
            var board = await harness.Client.GetBoardAsync(Cookie, "12", 0);
            var thank = await harness.Client.ThankAsync(Cookie, 1000);

            // The thank matters most: it is the one thing done there that others see.
            Assert.Equal(8, harness.Requests);
            Assert.All(
                new[] { search, topic, board, thank },
                response =>
                {
                    Assert.False(response.Succeeded);
                    Assert.Contains("abook.link has not been answering", response.Reason);
                    Assert.Contains("HTTP 404", response.Reason);
                });
        }

        [Fact]
        public async Task SigningInIsCountedToo_BecauseAfterARestartItIsAllThatIsAsked()
        {
            // With a username and password and no session yet, every search begins by
            // asking for the login page, fails there and never reaches a read. The first
            // build of this circuit watched only the reads, and so watched nothing: six
            // searches in its first minute live were six requests for a page that is gone.
            var harness = new Harness();
            var credentials = new AbookCredentials("reader-outage", "secret", null);

            for (var search = 0; search < 30; search++)
            {
                var signIn = await harness.Session.GetCookieAsync(credentials);
                Assert.False(signIn.Succeeded);
            }

            Assert.Equal(8, harness.Requests);

            // And what one of them learns, the other knows.
            var read = await harness.Client.SearchAsync(Cookie, "dune");
            Assert.Equal(8, harness.Requests);
            Assert.Contains("abook.link has not been answering", read.Reason);
            Assert.Contains("HTTP 404 for the login page", read.Reason);
        }

        [Fact]
        public async Task ItIsSaidOnce_WhenTheAskingStops()
        {
            var harness = new Harness();

            await harness.SearchAsync(40);

            harness.Toasts.Verify(
                toasts => toasts.PublishNotificationAsync(
                    "abook.link is not answering",
                    It.Is<string>(message => message.Contains("HTTP 404") && message.Contains("moved or changed")),
                    It.IsAny<string?>(),
                    It.IsAny<int?>()),
                Times.Once);
        }

        [Fact]
        public async Task AnAnswerAmongTheErrorsStartsTheCountAgain()
        {
            var harness = new Harness();
            await harness.SearchAsync(7);

            harness.Status = HttpStatusCode.OK;
            harness.Body = "<html><body>a page</body></html>";
            await harness.SearchAsync(1);

            harness.Status = HttpStatusCode.NotFound;
            await harness.SearchAsync(7);

            Assert.Equal(15, harness.Requests);
        }

        [Fact]
        public async Task ASignedOutPageIsTheForumAnswering_NotAnOutage()
        {
            // It needs a new cookie, which no amount of waiting supplies. Resting on it
            // would hide the one message that says what to do.
            var harness = new Harness
            {
                Status = HttpStatusCode.OK,
                Body = "<html><body><form id=\"frmLogin\">sign in</form></body></html>"
            };

            await harness.SearchAsync(30);

            Assert.Equal(30, harness.Requests);
            harness.Toasts.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task AfterTheRestOneRequestLooks_AndAFailureDoublesTheWait()
        {
            var harness = new Harness();
            await harness.SearchAsync(8);

            harness.Clock.Utc = Start.AddMinutes(15);
            await harness.SearchAsync(5);
            Assert.Equal(9, harness.Requests);

            // Fifteen minutes became thirty.
            harness.Clock.Utc = Start.AddMinutes(40);
            await harness.SearchAsync(5);
            Assert.Equal(9, harness.Requests);

            harness.Clock.Utc = Start.AddMinutes(46);
            await harness.SearchAsync(5);
            Assert.Equal(10, harness.Requests);
        }

        [Fact]
        public async Task WhenItAnswersAgain_TheAskingResumes_AndThatIsSaidToo()
        {
            var harness = new Harness();
            await harness.SearchAsync(8);

            harness.Clock.Utc = Start.AddMinutes(15);
            harness.Status = HttpStatusCode.OK;
            harness.Body = "<html><body>a page</body></html>";
            await harness.SearchAsync(6);

            Assert.Equal(14, harness.Requests);
            harness.Toasts.Verify(
                toasts => toasts.PublishNotificationAsync(
                    "abook.link is answering again",
                    It.IsAny<string>(),
                    It.IsAny<string?>(),
                    It.IsAny<int?>()),
                Times.Once);
        }
    }
}
