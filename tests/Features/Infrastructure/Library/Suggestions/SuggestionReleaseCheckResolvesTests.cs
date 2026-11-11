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

using Listenarr.Application.Audiobooks.AutoGrab;
using Listenarr.Application.Audiobooks.Discover;
using Listenarr.Application.Audiobooks.Suggestions;
using Listenarr.Infrastructure.Library.Suggestions.Workers;
using Listenarr.Tests.Common;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Infrastructure.Library.Suggestions
{
    /// <summary>
    /// That one pass answers the whole question.
    ///
    /// <para>
    /// The check used to stop at "a post exists" and a second worker resolved the NZB
    /// later, one book every forty-five seconds against a check rate of about five
    /// hundred an hour. The arithmetic only ever went one way: measured 2026-11-10,
    /// 15,724 books were found-but-unresolved, eight days of preparation behind a queue
    /// that was filling faster than that. These tests hold the merge in place.
    /// </para>
    /// </summary>
    [Trait("Name", "SuggestionReleaseCheckResolvesTests")]
    [Trait("Category", "Suggestions")]
    public sealed class SuggestionReleaseCheckResolvesTests : BaseTests
    {
        private const string Asin = "B0TESTBOOK";

        private readonly List<ServiceProvider> _providers = [];

        public override async Task DisposeAsync()
        {
            foreach (var provider in _providers)
            {
                await provider.DisposeAsync();
            }

            await base.DisposeAsync();
        }

        [Fact]
        public async Task AFoundReleaseIsResolvedOnTheSamePass()
        {
            var harness = Harness(ReleasePreparationState.Ready);

            await harness.Processor.RunCycleAsync(CancellationToken.None);

            harness.Preparation.Verify(
                p => p.PrepareAsync(Asin, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task AutoGrabIsWokenForABookThatResolved()
        {
            var harness = Harness(ReleasePreparationState.Ready);

            await harness.Processor.RunCycleAsync(CancellationToken.None);

            harness.AutoGrab.Verify(t => t.RunNow(), Times.Once);
        }

        [Theory]
        [InlineData(ReleasePreparationState.NeedsMeteredIndex)]
        [InlineData(ReleasePreparationState.Unresolvable)]
        [InlineData(ReleasePreparationState.NotPrepared)]
        public async Task AutoGrabIsNotWokenForABookNothingWouldSend(ReleasePreparationState state)
        {
            // Waking it on "a post exists" is how the backfill came to report fifteen
            // skipped and nothing sent, cycle after cycle: it was being told about an
            // event it does not act on, for books whose articles had expired.
            var harness = Harness(state);

            await harness.Processor.RunCycleAsync(CancellationToken.None);

            harness.AutoGrab.Verify(t => t.RunNow(), Times.Never);
        }

        [Fact]
        public async Task NothingIsResolvedWhenNoReleaseWasFound()
        {
            var harness = Harness(ReleasePreparationState.Ready, found: false);

            await harness.Processor.RunCycleAsync(CancellationToken.None);

            harness.Preparation.Verify(
                p => p.PrepareAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
            harness.AutoGrab.Verify(t => t.RunNow(), Times.Never);
        }

        [Fact]
        public async Task PreparationSwitchedOffLeavesTheBookWhereTheOldSplitLeftIt()
        {
            // An operator's choice, and the one case where half an answer is the right
            // answer: the standalone worker is what finishes it. Auto-grab is woken on
            // Found instead, because Ready is never coming.
            var harness = Harness(ReleasePreparationState.Ready, prepareEnabled: false);

            await harness.Processor.RunCycleAsync(CancellationToken.None);

            harness.Preparation.Verify(
                p => p.PrepareAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
            harness.AutoGrab.Verify(t => t.RunNow(), Times.Once);
        }

        private sealed record TestHarness(
            SuggestionReleaseCheckProcessor Processor,
            Mock<IReleasePreparationService> Preparation,
            Mock<IAutoGrabTrigger> AutoGrab);

        /// <summary>
        /// One library book, monitored and fileless, never checked - which is the shortest
        /// route to a single target in the work list.
        /// </summary>
        private TestHarness Harness(
            ReleasePreparationState prepared,
            bool found = true,
            bool prepareEnabled = true)
        {
            var settings = new ApplicationSettings
            {
                SuggestionReleaseCheckIntervalSeconds = 0,
                SuggestionReleaseCheckConcurrency = 4,
                PrepareReleasesEnabled = prepareEnabled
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
            library.Setup(l => l.GetAllAsync()).ReturnsAsync([
                new LibraryAudiobookListItem
                {
                    Id = 7,
                    Title = "A Book",
                    Asin = Asin,
                    Authors = ["Author"],
                    Wanted = true,
                    Monitored = true
                }
            ]);

            var discover = new Mock<IDiscoverService>();
            discover.Setup(d => d.GetFeedAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string source, CancellationToken _) => new DiscoverFeed(
                    source, [], 1, true, null,
                    new DiscoverRefreshStatus(false, 0, 0, null, null, null, 0)));

            var checks = new Mock<ISuggestionReleaseService>();
            checks.Setup(c => c.CheckAsync(
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(),
                    It.IsAny<CancellationToken>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<int?>()))
                .ReturnsAsync(new SuggestionRelease
                {
                    Asin = Asin,
                    Status = found ? SuggestionReleaseStatus.Found : SuggestionReleaseStatus.NotFound
                });

            var preparation = new Mock<IReleasePreparationService>();
            preparation.Setup(p => p.PrepareAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(prepared);

            var autoGrab = new Mock<IAutoGrabTrigger>();

            var services = new ServiceCollection();
            services.AddSingleton(configuration.Object);
            services.AddSingleton(suggestions.Object);
            services.AddSingleton(store.Object);
            services.AddSingleton(library.Object);
            services.AddSingleton(discover.Object);
            services.AddSingleton(checks.Object);
            services.AddSingleton(preparation.Object);
            var provider = services.BuildServiceProvider();
            _providers.Add(provider);

            var processor = new SuggestionReleaseCheckProcessor(
                NullLogger<SuggestionReleaseCheckProcessor>.Instance,
                provider.GetRequiredService<IServiceScopeFactory>(),
                autoGrab.Object,
                TimeProvider.System);

            return new TestHarness(processor, preparation, autoGrab);
        }
    }
}
