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
using Listenarr.Tests.Common;
using Listenarr.Tests.Features.Infrastructure.Search.Usenet;

namespace Listenarr.Tests.Features.Application.Search.Usenet
{
    /// <summary>
    /// The parts of the index that are plain reasoning: what a subject says, where a
    /// release is, what a read of the group would cost, and what the settings page may
    /// be told.
    /// </summary>
    [Trait("Name", "UsenetIndexRulesTests")]
    [Trait("Category", "UsenetIndex")]
    public sealed class UsenetIndexRulesTests : BaseTests
    {
        // The shapes most common in the library's kept NZBs (measured 2026-12-06), with
        // the names replaced.
        [Theory]
        [InlineData("[03/12] - \"name.part03.rar\" yEnc (17/70)", "[03/12] - \"name.part03.rar\" yEnc (1/70)", 17, 70)]
        [InlineData("[03/12] - \"name.part03.rar\" yEnc  52428800 (17/70)", "[03/12] - \"name.part03.rar\" yEnc 52428800 (1/70)", 17, 70)]
        [InlineData("[03/12] - \"name.vol003+04.par2\" yEnc (2/9) 6291456", "[03/12] - \"name.vol003+04.par2\" yEnc (1/9) 6291456", 2, 9)]
        [InlineData("Some Title - Author (Read by N) 03/12 \"name.r02\" (5/70)", "Some Title - Author (Read by N) 03/12 \"name.r02\" (1/70)", 5, 70)]
        [InlineData("Rel.Name-GRP [03/12] - \"name.r02\" yEnc (03/12) (5/70)", "Rel.Name-GRP [03/12] - \"name.r02\" yEnc (03/12) (1/70)", 5, 70)]
        [InlineData("\"name.nfo\" [01/12] yEnc (1/1)", "\"name.nfo\" [01/12] yEnc (1/1)", 1, 1)]
        [InlineData("a file posted whole", "a file posted whole", 1, 1)]
        [InlineData("not a counter (70/17)", "not a counter (70/17)", 1, 1)]
        public void ASubjectNamesItsFileAndCountsItsPart(string subject, string file, int part, int parts)
        {
            Assert.Equal(new UsenetSubject(file, part, parts), UsenetSubject.Parse(subject));
        }

        [Fact]
        public void EveryPartOfAFileNamesTheSameFile()
        {
            var names = Enumerable.Range(1, 70)
                .Select(part => UsenetSubject.Parse($"[03/12] - \"name.part03.rar\" yEnc ({part}/70)").FileSubject)
                .Distinct();

            Assert.Single(names);
        }

        [Fact]
        public void AReleasesAddressSurvivesBeingWrittenAsAUrl()
        {
            var locator = new UsenetIndexLocator(Posts.Group, "abook.link - A&B=C %20", "Poster <p@example.test>");

            Assert.True(UsenetIndexLocator.TryParse(locator.ToUrl(), out var read));
            Assert.Equal(locator, read);
            Assert.StartsWith("usenet-index:", locator.ToUrl());
        }

        [Theory]
        [InlineData("https://nzbindex.nl/download/1.nzb")]
        [InlineData("usenet-index:release?g=&q=x&p=y")]
        [InlineData("usenet-index:release?g=group")]
        [InlineData(null)]
        public void AnythingElseIsNotOne(string? url)
        {
            Assert.False(UsenetIndexLocator.TryParse(url, out _));
        }

        [Fact]
        public void FilesPostedSideBySideAreReadInOneRequest_AndOnesFarApartAreNot()
        {
            static IndexedFile At(long first, long last) => new("s" + first, "p", Posts.Posted, first, last, 1, 1, 1);

            var runs = UsenetIndexSearch.Runs([At(9_000_000, 9_000_050), At(1_000, 1_070), At(1_071, 1_140), At(4_000, 4_070)]);

            Assert.Equal([(1_000L, 4_070L), (9_000_000L, 9_000_050L)], runs);
        }

        [Fact]
        public void AFilePostedTwiceMonthsApartIsReadAtBothEnds_NotAcrossTheMonthsBetween()
        {
            // The same subject from the same poster, posted again 40 million articles on.
            var twice = new IndexedFile("s", "p", Posts.Posted, 1_000_000, 41_000_070, 70, 140, 1);

            var runs = UsenetIndexSearch.Runs([twice]);

            Assert.Equal([(1_000_000L, 1_100_000L), (40_900_070L, 41_000_070L)], runs);
        }

        [Fact]
        public async Task TheProbeSaysWhatReadingTheGroupWouldTake()
        {
            // 2,000 articles in 50 files at the top of a group the server says holds
            // 4,000,000, the oldest of them from 2019.
            List<OverviewLine> articles =
            [
                .. Posts.File(1_000, "oldest.rar", 5, posted: new DateTime(2019, 3, 2, 0, 0, 0, DateTimeKind.Utc)),
                .. Enumerable.Range(0, 50).SelectMany(file => Posts.File(3_998_001 + (file * 40), $"f{file}.rar", 40)),
            ];
            var session = new CountingSession(new FakeNewsSession(Posts.Group, articles) { LowestListed = 1 }, 4_000_000);

            var result = await new UsenetIndexProbe(new FakeNewsServer(() => session))
                .RunAsync(NewsServerSettings.Empty with { Host = "news.example.test" });

            Assert.True(result.Reached);
            Assert.Null(result.Problem);
            Assert.Equal((4_000_000L, 1L, 4_000_000L), (result.Articles, result.Low, result.High));
            Assert.Equal((2_000, 50), (result.SampleArticles, result.SampleFiles));
            Assert.Equal(new DateTime(2019, 3, 2, 0, 0, 0, DateTimeKind.Utc), result.OldestPostedUtc);
            Assert.Equal(Posts.Posted, result.NewestPostedUtc);

            // Scaled from the sample: 200 bytes an article, one file to forty articles.
            Assert.Equal(4_000_000L * 200, result.EstimatedDownloadBytes);
            Assert.Equal(100_000, result.EstimatedFiles);
            Assert.Equal(100_000L * UsenetIndexProbe.StoreBytesPerFile, result.EstimatedStoreBytes);
        }

        [Fact]
        public async Task AServerThatCannotBeReachedIsReportedNotThrown()
        {
            var failing = new Mock<INewsServer>();
            failing.Setup(s => s.OpenAsync(It.IsAny<NewsServerSettings>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new NewsServerException("The server refused the sign-in (481): Authentication failed"));

            var result = await new UsenetIndexProbe(failing.Object)
                .RunAsync(NewsServerSettings.Empty with { Host = "news.example.test" });

            Assert.False(result.Reached);
            Assert.Contains("481", result.Problem);
            Assert.False((await new UsenetIndexProbe(failing.Object).RunAsync(NewsServerSettings.Empty)).Reached);
        }

        [Fact]
        public async Task ThePasswordGoesInAndNeverComesBackOut()
        {
            var settings = new MemoryNewsServerSettings(NewsServerSettings.Empty);
            var service = Service(settings);

            Assert.Null(await service.SaveServerAsync(new NewsServerUpdate(" news.example.test ", 563, true, "reader", "hunter2", null)));

            Assert.Equal("protected:hunter2", settings.Current.ProtectedPassword);
            var view = await service.GetAsync();
            Assert.Equal(("news.example.test", 563, "reader", true), (view.Server.Host, view.Server.Port, view.Server.Username, view.Server.HasPassword));
            Assert.DoesNotContain("hunter2", System.Text.Json.JsonSerializer.Serialize(view));

            // Saving again without one keeps the one held.
            Assert.Null(await service.SaveServerAsync(new NewsServerUpdate(null, 119, false, null, "", null)));
            Assert.Equal(("protected:hunter2", 119, false), (settings.Current.ProtectedPassword, settings.Current.Port, settings.Current.UseTls));
        }

        [Theory]
        [InlineData("https://news.example.test", 563, null)]
        [InlineData("news.example.test:563", 563, null)]
        [InlineData("news.example.test", 0, null)]
        [InlineData("news.example.test", 563, "not a group")]
        public async Task WhatIsNotAServerIsRefusedWithAReason(string host, int port, string? group)
        {
            var settings = new MemoryNewsServerSettings(NewsServerSettings.Empty);

            Assert.NotNull(await Service(settings).SaveServerAsync(new NewsServerUpdate(host, port, true, "u", "p", group)));
            Assert.False(settings.Current.HasServer);
        }

        [Fact]
        public async Task ReadingCannotBeSwitchedOnWithoutAServer_AndGoesOffWhenTheServerIsTakenAway()
        {
            var settings = new MemoryNewsServerSettings(NewsServerSettings.Empty);
            var service = Service(settings);

            Assert.NotNull(await service.SetIndexingAsync(true));
            Assert.False(settings.Current.Indexing);

            await service.SaveServerAsync(new NewsServerUpdate("news.example.test", null, null, "u", "p", null));
            Assert.Null(await service.SetIndexingAsync(true));
            Assert.True(settings.Current.Indexing);
            Assert.NotNull(await service.ClearAsync()); // not while it is being read

            await service.SaveServerAsync(new NewsServerUpdate("", null, null, null, null, null));
            Assert.False(settings.Current.Indexing);
        }

        [Fact]
        public async Task TheDownloadClientsServerIsCopiedWhenAskedFor_AndItsPasswordIsNeverShown()
        {
            var settings = new MemoryNewsServerSettings(NewsServerSettings.Empty);
            var service = Service(
                settings,
                new DownloadClientNewsServerAnswer(
                    new DownloadClientNewsServer("NZBGet", 2, 3, "news.example.test", 563, true, "reader", "hunter2", 20),
                    null));

            var copy = await service.CopyFromDownloadClientAsync();

            Assert.Null(copy.Problem);
            Assert.Equal(
                "Copied from NZBGet: server 2, the first of the 3 it uses. NZBGet is set to hold 20 connections to it, and the index needs one more.",
                copy.Note);
            Assert.Equal(
                ("news.example.test", 563, true, "reader", "protected:hunter2"),
                (settings.Current.Host, settings.Current.Port, settings.Current.UseTls, settings.Current.Username, settings.Current.ProtectedPassword));
            // Copying a login is not switching the reading on.
            Assert.False(settings.Current.Indexing);
            Assert.DoesNotContain("hunter2", System.Text.Json.JsonSerializer.Serialize(await service.GetAsync()));
            Assert.DoesNotContain("hunter2", copy.ToString());
        }

        [Fact]
        public async Task ADownloadClientWithNothingToCopySaysWhy_AndLeavesWhatWasSavedAlone()
        {
            var settings = new MemoryNewsServerSettings(NewsServerSettings.Empty);
            await Service(settings).SaveServerAsync(new NewsServerUpdate("typed.example.test", 563, true, "typed", "typed-secret", null));

            var copy = await Service(settings, new DownloadClientNewsServerAnswer(null, "NZBGet has no news server in use."))
                .CopyFromDownloadClientAsync();

            Assert.Equal("NZBGet has no news server in use.", copy.Problem);
            Assert.Null(copy.Note);
            Assert.Equal(("typed.example.test", "protected:typed-secret"), (settings.Current.Host, settings.Current.ProtectedPassword));
        }

        [Fact]
        public void AServerOnItsWayThroughIsNeverWrittenOutWithItsPassword()
        {
            var server = new DownloadClientNewsServer("NZBGet", 1, 1, "news.example.test", 563, true, "reader", "hunter2", 20);

            Assert.DoesNotContain("hunter2", server.ToString());
            Assert.DoesNotContain("hunter2", $"{new DownloadClientNewsServerAnswer(server, null)}");
        }

        private static UsenetIndexService Service(
            INewsServerSettingsStore settings, DownloadClientNewsServerAnswer? downloadClient = null)
        {
            var store = new Mock<IUsenetIndexStore>();
            store.Setup(s => s.MeasureAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new UsenetIndexSize(0, 0));
            var source = new Mock<IDownloadClientNewsServerSource>();
            source.Setup(s => s.ReadAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(downloadClient ?? new DownloadClientNewsServerAnswer(null, "No download client."));
            return new UsenetIndexService(
                settings,
                new MarkingProtector(),
                store.Object,
                new UsenetIndexProbe(Mock.Of<INewsServer>()),
                new UsenetIndexActivity(),
                source.Object);
        }

        /// <summary>A session whose server claims more articles than the test holds.</summary>
        private sealed class CountingSession(FakeNewsSession inner, long count) : INewsSession
        {
            public async Task<NewsGroupStatus> SelectGroupAsync(string group, CancellationToken ct = default) =>
                await inner.SelectGroupAsync(group, ct) with { Count = count };

            public Task<long> ReadOverviewAsync(long first, long last, Action<OverviewLine> onLine, CancellationToken ct = default) =>
                inner.ReadOverviewAsync(first, last, onLine, ct);

            public ValueTask DisposeAsync() => inner.DisposeAsync();
        }
    }
}
