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

using System.Collections.Concurrent;
using Listenarr.Application.Audiobooks.AutoGrab;
using Listenarr.Application.Audiobooks.Discover;
using Listenarr.Application.Audiobooks.Suggestions;
using Listenarr.Application.Search.Guards;
using Listenarr.Infrastructure.Library.Suggestions.Workers;
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Infrastructure.Library.Suggestions
{
    /// <summary>
    /// That a free runner takes the next book at once.
    ///
    /// <para>
    /// The queue used to be served in batches: four books taken together and all four
    /// waited on before any more were taken. A check answering in three seconds then sat
    /// idle beside one taking ninety, which on the live instance is what "3 of 4" meant
    /// most of the time - one slow book and two finished ones waiting on it, while
    /// nineteen hundred waited behind them.
    /// </para>
    /// </summary>
    [Trait("Name", "SuggestionReleaseCheckRunnersTests")]
    [Trait("Category", "Suggestions")]
    public sealed class SuggestionReleaseCheckRunnersTests : BaseTests
    {
        private const string Slow = "B0SLOWBOOK";

        private readonly List<ServiceProvider> _providers = [];
        private readonly ConcurrentQueue<string> _started = new();
        private readonly TaskCompletionSource _slowFinishes =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async Task DisposeAsync()
        {
            _slowFinishes.TrySetResult();
            foreach (var provider in _providers)
            {
                await provider.DisposeAsync();
            }

            await base.DisposeAsync();
        }

        [Fact]
        public async Task AFreeRunnerTakesTheNextBookWithoutWaitingForASlowOne()
        {
            // Two runners and six books, the first of which never answers until it is
            // let go. In batches that is two checks started and then nothing; with
            // runners the second one works through the rest meanwhile.
            var processor = Build(runners: 2, books: 6);

            var cycle = processor.RunCycleAsync(CancellationToken.None);
            await WaitUntil(() => _started.Count >= 4);

            Assert.True(
                _started.Count >= 4,
                $"a free runner should have taken more books while the slow one was held; started {_started.Count}");
            Assert.Contains(Slow, _started);

            _slowFinishes.SetResult();
            await cycle;

            // And every book is served, not just the ones the first pass took.
            Assert.Equal(6, _started.Distinct().Count());
        }

        [Fact]
        public async Task NoMoreThanTheCeilingRunAtOnce()
        {
            var processor = Build(runners: 2, books: 6);

            var cycle = processor.RunCycleAsync(CancellationToken.None);
            await WaitUntil(() => _started.Count >= 3);

            // The slow one is still held, so one runner is occupied; the other may be
            // between books, but three in flight would mean the ceiling was not kept.
            Assert.True(
                processor.InFlight.Count <= 2,
                $"{processor.InFlight.Count} in flight against a ceiling of 2");

            _slowFinishes.SetResult();
            await cycle;
        }

        private static async Task WaitUntil(Func<bool> done)
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!done() && DateTime.UtcNow < deadline)
            {
                await Task.Delay(10);
            }
        }

        /// <summary>
        /// Library books, monitored and fileless and never checked, which is the shortest
        /// route to a work list of a known length.
        /// </summary>
        private SuggestionReleaseCheckProcessor Build(int runners, int books)
        {
            var settings = new ApplicationSettings
            {
                SuggestionReleaseCheckIntervalSeconds = 0,
                SuggestionReleaseCheckConcurrency = runners,
                PrepareReleasesEnabled = false
            };

            var configuration = new Mock<IConfigurationService>();
            configuration.Setup(c => c.GetApplicationSettingsAsync()).ReturnsAsync(settings);

            var suggestions = new Mock<ISuggestionService>();
            suggestions.Setup(s => s.GetAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new SuggestionSnapshot([], [], [], new SuggestionCoverage(0, 0, 0, 0), []));

            var store = new Mock<ISuggestionReleaseRepository>();
            store.Setup(s => s.GetAllAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Dictionary<string, SuggestionRelease>(StringComparer.OrdinalIgnoreCase));

            var library = new Mock<ILibraryListService>();
            library.Setup(l => l.GetAllAsync()).ReturnsAsync(
                [.. Enumerable.Range(0, books).Select(index => new LibraryAudiobookListItem
                {
                    Id = index + 1,
                    Title = index == 0 ? "The Slow One" : $"Book {index}",
                    Asin = index == 0 ? Slow : $"B0BOOK{index:00}",
                    Authors = ["Author"],
                    Wanted = true,
                    Monitored = true
                })]);

            var discover = new Mock<IDiscoverService>();
            discover.Setup(d => d.GetFeedAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string source, CancellationToken _) => new DiscoverFeed(
                    source, [], 1, true, null,
                    new DiscoverRefreshStatus(false, 0, 0, null, null, null, 0)));

            var checks = new Mock<ISuggestionReleaseService>();
            checks.Setup(c => c.CheckAsync(
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<CancellationToken>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<string?>()))
                .Returns(async (string asin, string _, IReadOnlyList<string> _,
                    CancellationToken _, string? _, int? _, int? _, string? _) =>
                {
                    _started.Enqueue(asin);
                    if (asin == Slow)
                    {
                        await _slowFinishes.Task;
                    }

                    return new SuggestionRelease { Asin = asin, Status = SuggestionReleaseStatus.NotFound };
                });

            // The queue asks which quotas are open before it builds its list.
            var thanks = new Mock<IAbookThankBudget>();
            thanks.Setup(t => t.CheckAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AbookThankDecision(true, null, 0, null));

            var services = new ServiceCollection();
            services.AddSingleton(thanks.Object);
            services.AddSingleton(new NzbKingOutage());
            services.AddSingleton(configuration.Object);
            services.AddSingleton(suggestions.Object);
            services.AddSingleton(store.Object);
            services.AddSingleton(library.Object);
            services.AddSingleton(discover.Object);
            services.AddSingleton(checks.Object);
            var provider = services.BuildServiceProvider();
            _providers.Add(provider);

            return new SuggestionReleaseCheckProcessor(
                NullLogger<SuggestionReleaseCheckProcessor>.Instance,
                provider.GetRequiredService<IServiceScopeFactory>(),
                new GrabQueuePace(TimeProvider.System),
                TimeProvider.System);
        }
    }
}
