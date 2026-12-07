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
using System.Text;
using System.Xml.Linq;
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Infrastructure.DownloadClients.Nzbget
{
    /// <summary>
    /// The news server is read out of NZBGet's own configuration when the operator asks
    /// for it: which of several is the one to copy, and what is said when there is none
    /// or NZBGet will not part with the password.
    /// </summary>
    [Trait("Name", "NzbgetNewsServerSourceTests")]
    [Trait("Category", "UsenetIndex")]
    public sealed class NzbgetNewsServerSourceTests : BaseTests
    {
        [Fact]
        public void EveryServerIsReadFromTheFlatListOfOptions()
        {
            var servers = NzbgetNewsServerReader.Parse(Config(
                ("MainDir", "/downloads"),
                ("Server1.Active", "yes"),
                ("Server1.Level", "0"),
                ("Server1.Host", "news.example.test"),
                ("Server1.Port", "563"),
                ("Server1.Encryption", "yes"),
                ("Server1.Username", "reader"),
                ("Server1.Password", "s3cret"),
                ("Server1.Connections", "20"),
                ("Server2.Active", "no"),
                ("Server2.Host", "old.example.test"),
                ("Server2.Port", "119"),
                ("Server2.Encryption", "no"),
                ("Category1.Name", "audiobooks")));

            Assert.Equal(2, servers.Count);
            Assert.Equal(
                new NzbgetNewsServer(1, true, 0, "news.example.test", 563, true, "reader", "s3cret", 20),
                servers[0]);
            Assert.Equal((2, false, "old.example.test", 119, false), (servers[1].Number, servers[1].Active, servers[1].Host, servers[1].Port, servers[1].Encrypted));
            Assert.DoesNotContain("s3cret", servers[0].ToString());
        }

        [Fact]
        public void TheMainAccountIsCopied_NotAFillAccountListedBeforeIt()
        {
            // Server1 is a block account NZBGet only falls back on; Server3 is switched off.
            var answer = NzbgetNewsServerSource.Choose(
                "NZBGet",
                [
                    new NzbgetNewsServer(1, true, 1, "block.example.test", 563, true, "block", "b", 10),
                    new NzbgetNewsServer(2, true, 0, "main.example.test", 563, true, "main", "m", 30),
                    new NzbgetNewsServer(3, false, 0, "off.example.test", 563, true, "off", "o", 30),
                ]);

            Assert.Null(answer.Problem);
            Assert.Equal(("main.example.test", 2, 2, 30), (answer.Server!.Host, answer.Server.Number, answer.Server.Of, answer.Server.Connections));
        }

        [Theory]
        [InlineData("***", "***")]
        [InlineData("reader", "***")]
        [InlineData("reader", "")]
        public void APasswordNzbgetWillNotPartWithIsNotCopiedAsOne(string username, string password)
        {
            var answer = NzbgetNewsServerSource.Choose(
                "NZBGet", [new NzbgetNewsServer(1, true, 0, "news.example.test", 563, true, username, password, 10)]);

            Assert.Null(answer.Server);
            Assert.Contains("would not give out the server's password", answer.Problem);
        }

        [Fact]
        public void NothingInUseIsSaidAsThat()
        {
            var answer = NzbgetNewsServerSource.Choose(
                "NZBGet", [new NzbgetNewsServer(1, false, 0, "news.example.test", 563, true, "reader", "p", 10)]);

            Assert.Null(answer.Server);
            Assert.Equal("NZBGet has no news server in use.", answer.Problem);
        }

        [Fact]
        public async Task TheEnabledNzbgetIsAskedForItsConfiguration_WithTheLoginTheAppAlreadyHas()
        {
            var handler = new RecordingHandler(HttpStatusCode.OK, ConfigXml(
                ("Server1.Active", "yes"),
                ("Server1.Host", "news.example.test"),
                ("Server1.Port", "563"),
                ("Server1.Encryption", "yes"),
                ("Server1.Username", "reader"),
                ("Server1.Password", "s3cret"),
                ("Server1.Connections", "8")));
            var source = Source(
                handler,
                new DownloadClientConfiguration { Name = "Off", Type = "nzbget", Host = "off.test", Port = 6789, IsEnabled = false },
                new DownloadClientConfiguration { Name = "Torrents", Type = "qbittorrent", Host = "qb.test", Port = 8080 },
                new DownloadClientConfiguration { Name = "NZBGet", Type = "nzbget", Host = "nzbget.test", Port = 6789, Username = "control", Password = "ctl" });

            var answer = await source.ReadAsync();

            Assert.Equal(("NZBGet", "news.example.test", 563, true, "reader", "s3cret", 8),
                (answer.Server!.ClientName, answer.Server.Host, answer.Server.Port, answer.Server.UseTls, answer.Server.Username, answer.Server.Password, answer.Server.Connections));
            Assert.Equal("nzbget.test", handler.Uri!.Host);
            Assert.Contains("<methodName>config</methodName>", handler.Body);
            Assert.Equal("Basic", handler.Scheme);
        }

        [Fact]
        public async Task AnNzbgetThatRefusesIsReportedByItsStatus_AndNothingOfItsAnswerIsRepeated()
        {
            var source = Source(
                new RecordingHandler(HttpStatusCode.Unauthorized, "<html>secret-looking body</html>"),
                new DownloadClientConfiguration { Name = "NZBGet", Type = "nzbget", Host = "nzbget.test", Port = 6789 });

            var answer = await source.ReadAsync();

            Assert.Null(answer.Server);
            Assert.Equal("NZBGet did not give out its configuration: it answered HTTP 401.", answer.Problem);
        }

        [Fact]
        public async Task WithNoNzbgetThereIsNothingToCopy()
        {
            var handler = new RecordingHandler(HttpStatusCode.OK, ConfigXml());
            var source = Source(
                handler, new DownloadClientConfiguration { Name = "SAB", Type = "sabnzbd", Host = "sab.test", Port = 8080 });

            var answer = await source.ReadAsync();

            Assert.Null(answer.Server);
            Assert.Contains("No NZBGet download client is enabled", answer.Problem);
            Assert.Null(handler.Uri);
        }

        private static NzbgetNewsServerSource Source(HttpMessageHandler handler, params DownloadClientConfiguration[] clients)
        {
            var repository = new Mock<IDownloadClientConfigurationRepository>();
            repository.Setup(r => r.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync([.. clients]);
            var services = new ServiceCollection().AddScoped(_ => repository.Object).BuildServiceProvider();
            return new NzbgetNewsServerSource(
                services.GetRequiredService<IServiceScopeFactory>(),
                new OneClientFactory(new HttpClient(handler)),
                NullLogger<NzbgetNewsServerSource>.Instance);
        }

        private static XElement Config(params (string Name, string Value)[] options) =>
            XDocument.Parse(ConfigXml(options)).Root!.Element("params")!.Element("param")!.Element("value")!;

        private static string ConfigXml(params (string Name, string Value)[] options) =>
            new XElement(
                "methodResponse",
                new XElement(
                    "params",
                    new XElement(
                        "param",
                        new XElement(
                            "value",
                            new XElement(
                                "array",
                                new XElement(
                                    "data",
                                    options.Select(option => new XElement(
                                        "value",
                                        new XElement(
                                            "struct",
                                            new XElement("member", new XElement("name", "Name"), new XElement("value", new XElement("string", option.Name))),
                                            new XElement("member", new XElement("name", "Value"), new XElement("value", new XElement("string", option.Value))))))))))))
            .ToString();

        private sealed class OneClientFactory(HttpClient client) : IHttpClientFactory
        {
            public HttpClient CreateClient(string name) => client;
        }

        private sealed class RecordingHandler(HttpStatusCode status, string answer) : HttpMessageHandler
        {
            public Uri? Uri { get; private set; }

            public string Body { get; private set; } = string.Empty;

            public string? Scheme { get; private set; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Uri = request.RequestUri;
                Scheme = request.Headers.Authorization?.Scheme;
                Body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
                return new HttpResponseMessage(status) { Content = new StringContent(answer, Encoding.UTF8, "text/xml") };
            }
        }
    }
}
