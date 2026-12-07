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
using Listenarr.Infrastructure.Search.Usenet;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Infrastructure.Search.Usenet
{
    /// <summary>
    /// The conversation with a news server, against one that answers over a real socket.
    /// What a real provider does beyond this - its limits, its pace - is not a fact
    /// about this code and is not claimed here.
    /// </summary>
    [Trait("Name", "NntpNewsServerTests")]
    [Trait("Category", "UsenetIndex")]
    public sealed class NntpNewsServerTests : BaseTests
    {
        private static NewsServerSettings ServerAt(int port, string user = "reader", string? password = "protected:secret") =>
            new("127.0.0.1", port, false, user, password, Posts.Group, false);

        private static string? Signing(string command) => command switch
        {
            "AUTHINFO USER reader" => "381 PASS required\r\n",
            "AUTHINFO PASS secret" => "281 Welcome\r\n",
            "QUIT" => "205 bye\r\n",
            _ => null,
        };

        [Fact]
        public async Task ItSignsIn_WithThePasswordAsItWasEntered_NotAsItIsKept()
        {
            await using var server = new ScriptedNntpServer("200 news.example.test ready", Signing);

            await using (await new NntpNewsServer(new MarkingProtector()).OpenAsync(ServerAt(server.Port)))
            {
            }

            Assert.Equal(["AUTHINFO USER reader", "AUTHINFO PASS secret"], server.Received.Take(2));
        }

        [Fact]
        public async Task ARefusedSignInIsReportedInTheServersWords()
        {
            await using var server = new ScriptedNntpServer(
                "200 ready",
                command => command.StartsWith("AUTHINFO USER", StringComparison.Ordinal)
                    ? "381 more\r\n"
                    : command.StartsWith("AUTHINFO PASS", StringComparison.Ordinal) ? "481 Authentication failed\r\n" : null);

            var refused = await Assert.ThrowsAsync<NewsServerException>(
                () => new NntpNewsServer(new MarkingProtector()).OpenAsync(ServerAt(server.Port)));

            Assert.Contains("481", refused.Message);
            Assert.Contains("Authentication failed", refused.Message);
            Assert.DoesNotContain("secret", refused.Message);
        }

        [Fact]
        public async Task TooManyConnectionsIsSaidAsTheServerSaidIt()
        {
            // What a provider answers when the download client already holds every
            // connection the account is sold with.
            await using var server = new ScriptedNntpServer("502 Too many connections", _ => null);

            var refused = await Assert.ThrowsAsync<NewsServerException>(
                () => new NntpNewsServer(new MarkingProtector()).OpenAsync(ServerAt(server.Port)));

            Assert.Contains("Too many connections", refused.Message);
        }

        [Fact]
        public async Task SomethingThatIsNotANewsServerIsCalledThat()
        {
            await using var server = new ScriptedNntpServer("HTTP/1.1 400 Bad Request", _ => null);

            var wrong = await Assert.ThrowsAsync<NewsServerException>(
                () => new NntpNewsServer(new MarkingProtector()).OpenAsync(ServerAt(server.Port)));

            Assert.Contains("not NNTP", wrong.Message);
        }

        [Fact]
        public async Task NothingListeningIsReportedWithTheAddress()
        {
            int port;
            await using (var server = new ScriptedNntpServer("200 ready", _ => null))
            {
                port = server.Port;
            }

            var unreachable = await Assert.ThrowsAsync<NewsServerException>(
                () => new NntpNewsServer(new MarkingProtector()).OpenAsync(ServerAt(port)));

            Assert.Contains($"127.0.0.1:{port}", unreachable.Message);
        }

        [Fact]
        public async Task ALineBreakInTheLoginIsRefusedBeforeAnythingIsSent()
        {
            await using var server = new ScriptedNntpServer("200 ready", Signing);

            await Assert.ThrowsAsync<NewsServerException>(
                () => new NntpNewsServer(new MarkingProtector()).OpenAsync(ServerAt(server.Port, user: "reader\r\nGROUP x")));

            Assert.Empty(server.Received);
        }

        [Fact]
        public async Task TheGroupsSizeAndAStretchOfItsListingAreRead()
        {
            const string listing =
                "224 Overview information follows\r\n"
                + "101\t[1/2] - \"book.part1.rar\" yEnc (1/2)\tposter@example.test\tMon, 01 May 2023 12:00:00 +0000 (UTC)\t<a1@example.test>\t\t740154\t5690\r\n"
                + "102\t[1/2] - \"book.part1.rar\" yEnc (2/2)\tposter@example.test\tMon, 01 May 2023 12:00:01 GMT\t<a2@example.test>\t\t512\t4\tXref: x\r\n"
                + "..103\tnot an overview line\r\n"
                + ".\r\n";
            await using var server = new ScriptedNntpServer("201 ready", command => command switch
            {
                "GROUP alt.binaries.mp3.abooks" => "211 9000 100 9100 alt.binaries.mp3.abooks\r\n",
                "XOVER 101-103" => listing,
                "XOVER 5-6" => "423 No articles in that range\r\n",
                _ => Signing(command),
            });

            await using var session = await new NntpNewsServer(new MarkingProtector()).OpenAsync(ServerAt(server.Port));
            var status = await session.SelectGroupAsync(Posts.Group);
            var lines = new List<OverviewLine>();
            var bytes = await session.ReadOverviewAsync(101, 103, lines.Add);

            Assert.Equal(new NewsGroupStatus(9000, 100, 9100), status);
            Assert.Equal(2, lines.Count);
            Assert.Equal(101, lines[0].Number);
            Assert.Equal("[1/2] - \"book.part1.rar\" yEnc (1/2)", lines[0].Subject);
            Assert.Equal("<a1@example.test>", lines[0].MessageId);
            Assert.Equal(740154, lines[0].Bytes);
            Assert.Equal(new DateTime(2023, 5, 1, 12, 0, 0, DateTimeKind.Utc), lines[0].PostedUtc);
            Assert.Equal(new DateTime(2023, 5, 1, 12, 0, 1, DateTimeKind.Utc), lines[1].PostedUtc);
            Assert.True(bytes > 200);

            // A stretch the server has nothing left in is an answer, not a fault.
            Assert.Equal(0, await session.ReadOverviewAsync(5, 6, _ => Assert.Fail("nothing was listed")));
        }

        [Fact]
        public async Task AGroupTheServerDoesNotCarryIsNamed()
        {
            await using var server = new ScriptedNntpServer(
                "200 ready", command => command.StartsWith("GROUP", StringComparison.Ordinal) ? "411 No such group\r\n" : Signing(command));

            await using var session = await new NntpNewsServer(new MarkingProtector()).OpenAsync(ServerAt(server.Port));
            var missing = await Assert.ThrowsAsync<NewsServerException>(() => session.SelectGroupAsync("alt.binaries.nothing"));

            Assert.Contains("alt.binaries.nothing", missing.Message);
        }

        [Theory]
        [InlineData("7\tsubject\tposter\tnot a date\t<id@x>\t\t10\t1", true)]
        [InlineData("7\tsubject\tposter\tdate\t\t\t10\t1", false)] // no message-id: nothing to fetch it by
        [InlineData("x\tsubject\tposter\tdate\t<id@x>\t\t10\t1", false)]
        [InlineData("7\tsubject\tposter", false)]
        public void OnlyALineThatCanBeFetchedByIsAnArticle(string line, bool isArticle)
        {
            Assert.Equal(isArticle, OverviewLineParser.TryParse(line, out var article));
            if (isArticle)
            {
                Assert.Null(article.PostedUtc);
            }
        }

        [Fact]
        public void ASubjectSentAsUtf8IsReadAsUtf8()
        {
            // The wire is read a byte to a character; "Ünïcode" arrives as its UTF-8 bytes.
            var wire = System.Text.Encoding.Latin1.GetString(System.Text.Encoding.UTF8.GetBytes("Ünïcode"));

            Assert.True(OverviewLineParser.TryParse($"7\t{wire} (1/1)\tposter\tdate\t<id@x>\t\t10\t1", out var article));
            Assert.Equal("Ünïcode (1/1)", article.Subject);
        }
    }
}
