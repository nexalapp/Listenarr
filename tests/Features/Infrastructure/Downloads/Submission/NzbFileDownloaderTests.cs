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
using System.Net;
using Listenarr.Application.Search.Guards;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Infrastructure.Downloads.Submission
{
    /// <summary>
    /// That fetching an NZB from NZBKing is treated as asking NZBKing.
    ///
    /// <para>
    /// A release that index resolved keeps its NZB there. The site went offline on
    /// 2026-11-30 and the metered index was switched off, and 3,459 resolved releases
    /// went on being fetched from it regardless: the switch governed the search and
    /// nothing governed the download.
    /// </para>
    /// </summary>
    [Trait("Name", "NzbFileDownloaderTests")]
    [Trait("Category", "Infrastructure")]
    public sealed class NzbFileDownloaderTests : BaseTests
    {
        private const string OnNzbKing = "https://nzbking.com/nzb:5f1c9a7e/";
        private const string OnNzbIndex = "https://nzbindex.nl/download/123456.nzb";

        [Fact]
        public async Task AReleaseFromTheOwnIndexIsWrittenHere_AndNothingIsFetchedForIt()
        {
            // Its address names a release, not a place: there is no NZB anywhere to get.
            // Here the index holds nothing, which is said as that rather than as a failed
            // request to a host that does not exist.
            var harness = new Harness(meteredAllowed: true);
            var address = new UsenetIndexLocator("alt.binaries.mp3.abooks", "token", "poster").ToUrl();

            var gone = await Assert.ThrowsAsync<DownloadClientSubmissionException>(
                () => harness.Downloader.DownloadAsync(address, null));

            Assert.Contains("no longer holds", gone.Message);
            Assert.Empty(harness.Requested);
        }

        private sealed class Harness
        {
            public Harness(bool meteredAllowed)
            {
                Settings.PrepareReleasesMayUseMeteredIndexes = meteredAllowed;

                var handler = new DelegatingHandlerMock((request, _) =>
                {
                    Requested.Add(request.RequestUri!.ToString());
                    return Task.FromResult(new HttpResponseMessage(Status)
                    {
                        Content = new StringContent("<nzb/>")
                    });
                });

                var clients = new Mock<IHttpClientFactory>();
                clients.Setup(factory => factory.CreateClient("DownloadClient"))
                    .Returns(() => new HttpClient(handler, disposeHandler: false));

                var index = new Mock<IUsenetIndexStore>();
                index.Setup(store => store.FindAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync([]);

                var configuration = new Mock<IConfigurationService>();
                configuration.Setup(c => c.GetApplicationSettingsAsync()).ReturnsAsync(Settings);

                Downloader = new NzbFileDownloader(
                    clients.Object,
                    Mock.Of<IIndexerRepository>(),
                    Outage,
                    configuration.Object,
                    TimeProvider.System,
                    new UsenetIndexNzbSource(
                        Mock.Of<INewsServer>(),
                        Mock.Of<INewsServerSettingsStore>(),
                        new UsenetIndexSearch(index.Object)));
            }

            public ApplicationSettings Settings { get; } = new();

            public NzbKingOutage Outage { get; } = new();

            public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

            public List<string> Requested { get; } = [];

            public NzbFileDownloader Downloader { get; }
        }

        [Fact]
        public async Task WithTheMeteredIndexOff_NothingIsFetchedFromIt()
        {
            var harness = new Harness(meteredAllowed: false);

            var refused = await Assert.ThrowsAsync<DownloadClientSubmissionException>(
                () => harness.Downloader.DownloadAsync(OnNzbKing, null));

            Assert.Empty(harness.Requested);
            Assert.Contains("metered index is switched off", refused.Message);
        }

        [Fact]
        public async Task SwitchedOffAltogether_NothingIsFetchedFromIt_WhateverElseIsAllowed()
        {
            var harness = new Harness(meteredAllowed: true);
            harness.Settings.NzbKingEnabled = false;

            var refused = await Assert.ThrowsAsync<DownloadClientSubmissionException>(
                () => harness.Downloader.DownloadAsync(OnNzbKing, null));

            Assert.Empty(harness.Requested);
            Assert.Contains("NZBKing is switched off", refused.Message);

            // And it is NZBKing that is off, not fetching.
            Assert.NotEmpty(await harness.Downloader.DownloadAsync(OnNzbIndex, null));
        }

        [Fact]
        public async Task WithTheMeteredIndexOff_EveryOtherIndexIsFetchedFromAsBefore()
        {
            var harness = new Harness(meteredAllowed: false);

            var bytes = await harness.Downloader.DownloadAsync(OnNzbIndex, null);

            Assert.NotEmpty(bytes);
            Assert.Equal([OnNzbIndex], harness.Requested);
        }

        [Fact]
        public async Task WithItOnAndAnswering_TheFileIsFetched()
        {
            var harness = new Harness(meteredAllowed: true);

            var bytes = await harness.Downloader.DownloadAsync(OnNzbKing, null);

            Assert.NotEmpty(bytes);
            Assert.Single(harness.Requested);
        }

        [Fact]
        public async Task WhenItStopsAnswering_ThreeFetchesAreEnoughToStopTheRest()
        {
            // The same circuit the search uses, so a fetch that fails rests the search
            // and a search that fails rests the fetching.
            var harness = new Harness(meteredAllowed: true) { Status = HttpStatusCode.ServiceUnavailable };

            for (var send = 0; send < 20; send++)
            {
                await Assert.ThrowsAsync<DownloadClientSubmissionException>(
                    () => harness.Downloader.DownloadAsync(OnNzbKing, null));
            }

            Assert.Equal(3, harness.Requested.Count);
            Assert.True(harness.Outage.IsResting(DateTime.UtcNow));

            var refused = await Assert.ThrowsAsync<DownloadClientSubmissionException>(
                () => harness.Downloader.DownloadAsync(OnNzbKing, null));
            Assert.Contains("NZBKing has not been answering", refused.Message);
            Assert.Contains("HTTP 503", refused.Message);
        }

        [Fact]
        public async Task AnotherIndexFailingSaysNothingAboutNzbKing()
        {
            var harness = new Harness(meteredAllowed: true) { Status = HttpStatusCode.NotFound };

            for (var send = 0; send < 10; send++)
            {
                await Assert.ThrowsAsync<DownloadClientSubmissionException>(
                    () => harness.Downloader.DownloadAsync(OnNzbIndex, null));
            }

            Assert.Equal(10, harness.Requested.Count);
            Assert.False(harness.Outage.IsResting(DateTime.UtcNow));
        }

        [Theory]
        [InlineData("https://nzbking.com/nzb:1/", true)]
        [InlineData("https://www.nzbking.com/nzb:1/", true)]
        [InlineData("https://NZBKing.com/rss/search/?q=x", true)]
        [InlineData("https://nzbindex.nl/download/1.nzb", false)]
        [InlineData("https://notnzbking.com/nzb:1/", false)]
        [InlineData("https://example.test/?from=nzbking.com", false)]
        [InlineData("not a url", false)]
        [InlineData(null, false)]
        public void AnAddressIsOnNzbKingByItsHostAndNothingElse(string? url, bool expected) =>
            Assert.Equal(expected, NzbKingOutage.Hosts(url));
    }
}
