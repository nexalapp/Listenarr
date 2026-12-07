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
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Infrastructure.Search.Usenet
{
    /// <summary>
    /// Where the news server's settings are kept: the own index's row of the indexer
    /// list, with a login entered before it was a row carried into one.
    /// </summary>
    [Trait("Name", "IndexerNewsServerSettingsStoreTests")]
    [Trait("Category", "UsenetIndex")]
    public sealed class IndexerNewsServerSettingsStoreTests : BaseTests
    {
        private static readonly TimeSpan LongEnoughToAskAgain = TimeSpan.FromSeconds(3);

        private readonly MemoryIndexers _indexers = new();
        private readonly HandClock _clock = new();
        private readonly string _oldFile;
        private readonly IndexerNewsServerSettingsStore _store;

        public IndexerNewsServerSettingsStoreTests()
        {
            var root = FileService.GetTempDirectory("news-server-row");
            _oldFile = Path.Join(root, "news-server.json");
            var paths = new Mock<IApplicationPathService>();
            paths.Setup(p => p.ResolveFromConfig(It.IsAny<string[]>()))
                .Returns((string[] segments) => Path.Join([root, .. segments]));

            var services = new ServiceCollection();
            services.AddScoped<IIndexerRepository>(_ => _indexers);
            _store = new IndexerNewsServerSettingsStore(
                services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
                new LegacyNewsServerFile(paths.Object),
                _clock,
                NullLogger<IndexerNewsServerSettingsStore>.Instance);
        }

        private static NewsServerSettings AServer(bool reading = false) =>
            new("news.example.test", 563, true, "reader", "protected:hunter2", "alt.binaries.mp3.abooks", reading);

        private async Task<Indexer> ARowAsync(Action<Indexer>? change = null, bool reading = false)
        {
            var row = UsenetIndexRow.New();
            UsenetIndexRow.Write(row, AServer(reading));
            change?.Invoke(row);
            return await _indexers.AddAsync(row);
        }

        [Fact]
        public async Task WithNoRow_ThereIsNoServer_AndNoneIsMadeUp()
        {
            Assert.Equal(NewsServerSettings.Empty, await _store.ReadAsync());

            await _store.SaveAsync(NewsServerSettings.Empty);

            Assert.Empty(_indexers.Rows);
        }

        [Fact]
        public async Task TheSettingsAreTheRows()
        {
            await _indexers.AddAsync(new Indexer { Name = "Somebody's indexer", Implementation = "Newznab", Url = "https://indexer.example.test" });
            await ARowAsync(reading: true);

            Assert.Equal(AServer(reading: true), await _store.ReadAsync());
        }

        [Fact]
        public async Task ARowSwitchedOffIsNoServerAtAll_SoNothingIsReadFromItOrFetchedThroughIt()
        {
            await ARowAsync(row => row.IsEnabled = false, reading: true);

            var settings = await _store.ReadAsync();

            Assert.False(settings.HasServer);
            Assert.False(settings.Indexing);
        }

        [Fact]
        public async Task WhatThePersonChangesInTheFormIsSeenWithinSeconds()
        {
            var row = await ARowAsync();
            Assert.False((await _store.ReadAsync()).Indexing);

            UsenetIndexRow.Write(row, AServer() with { Host = "other.example.test" });
            await _indexers.UpdateAsync(row);

            // Asked again at once, the answer in hand is given: the worker asks between
            // every stretch it reads, and the row is not re-read for each.
            Assert.Equal("news.example.test", (await _store.ReadAsync()).Host);

            _clock.Pass(LongEnoughToAskAgain);
            Assert.Equal("other.example.test", (await _store.ReadAsync()).Host);
        }

        [Fact]
        public async Task SwitchingTheReadingOnWritesToTheRow_AndLeavesTheRestOfItAsThePersonSetIt()
        {
            await ARowAsync(row =>
            {
                row.Name = "My provider";
                row.Priority = 40;
                row.EnableAutomaticSearch = true;
            });

            await _store.SaveAsync((await _store.ReadAsync()) with { Indexing = true });

            var row = Assert.Single(_indexers.Rows);
            Assert.True(UsenetIndexRow.Read(row).Indexing);
            Assert.Equal(("My provider", 40, true), (row.Name, row.Priority, row.EnableAutomaticSearch));
            Assert.True((await _store.ReadAsync()).Indexing); // and is seen at once by whoever asks next
        }

        [Fact]
        public async Task ALoginCopiedInWithNoRowYetMakesTheRow()
        {
            await _store.SaveAsync(AServer());

            var row = Assert.Single(_indexers.Rows);
            Assert.Equal(("Own index", "UsenetIndex", "nntps://news.example.test:563"), (row.Name, row.Implementation, row.Url));
            Assert.False(row.EnableAutomaticSearch);
            Assert.Equal(AServer(), await _store.ReadAsync());
        }

        [Fact]
        public async Task ALoginEnteredBeforeTheIndexWasARowIsCarriedIntoOne_OnceAndTheFileRemoved()
        {
            await File.WriteAllTextAsync(
                _oldFile,
                """{"host":"news.example.test","port":563,"useTls":true,"username":"reader","protectedPassword":"protected:hunter2","group":"alt.binaries.mp3.abooks","indexing":false}""");

            Assert.Equal(AServer(), await _store.ReadAsync());

            var row = Assert.Single(_indexers.Rows);
            Assert.Equal("protected:hunter2", UsenetIndexRow.Read(row).ProtectedPassword); // carried as it stood, never opened
            Assert.False(row.EnableAutomaticSearch);
            Assert.False(File.Exists(_oldFile));

            // Deleted afterwards, it stays deleted: a file that turned up again must not
            // bring back a server the person took away.
            await _indexers.DeleteAsync(row.Id);
            await File.WriteAllTextAsync(_oldFile, """{"host":"news.example.test"}""");
            _clock.Pass(LongEnoughToAskAgain);

            Assert.False((await _store.ReadAsync()).HasServer);
            Assert.Empty(_indexers.Rows);
        }

        [Fact]
        public async Task AnOldFileIsNotCarriedOverTheTopOfARowThatAlreadyExists_AndCannotComeBackLater()
        {
            var row = await ARowAsync();
            await File.WriteAllTextAsync(_oldFile, """{"host":"stale.example.test","username":"old"}""");

            Assert.Equal("news.example.test", (await _store.ReadAsync()).Host);
            Assert.Single(_indexers.Rows);
            Assert.False(File.Exists(_oldFile));

            await _indexers.DeleteAsync(row.Id);
            _clock.Pass(LongEnoughToAskAgain);
            Assert.False((await _store.ReadAsync()).HasServer);
        }
    }
}
