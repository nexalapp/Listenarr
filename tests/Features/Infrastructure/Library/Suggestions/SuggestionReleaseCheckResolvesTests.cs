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
using Listenarr.Application.Search.Guards;
using Listenarr.Infrastructure.Library.Suggestions.Workers;
using Listenarr.Tests.Common;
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
        private const int LibraryBookId = 7;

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
                p => p.PrepareAsync(Asin, It.IsAny<CancellationToken>(), It.IsAny<DateTime?>()), Times.Once);
        }

        [Fact]
        public async Task AReleaseAlreadyResolvedIsSentWithoutResolvingItAgain()
        {
            // Preparing fetches the post and asks the indexes for its articles. That is
            // the whole cost of the step, and for a release already Ready the answer is
            // written down - so repeating it buys nothing and can lose the book, because a
            // second attempt that comes back anything but Ready abandons the grab.
            //
            // Measured 2026-11-18: 218 books carried a Ready release and none was sent.
            // All four runners sat in "resolving", re-asking about books whose answer was
            // already in hand.
            var harness = Harness(
                ReleasePreparationState.NotPrepared,
                alreadyStored: new SuggestionRelease
                {
                    Asin = Asin,
                    Status = SuggestionReleaseStatus.Found,
                    Preparation = ReleasePreparationState.Ready,
                    CheckedAt = DateTime.UtcNow,
                });

            await harness.Processor.RunCycleAsync(CancellationToken.None);

            harness.Preparation.Verify(
                p => p.PrepareAsync(It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<DateTime?>()), Times.Never);
            harness.Grabs.Verify(
                g => g.SendForAsync(LibraryBookId, It.IsAny<CancellationToken>(), It.IsAny<string?>()),
                Times.Once);
        }

        [Fact]
        public async Task TheBookIsGrabbedOnTheSameRunnerOnceItResolves()
        {
            var harness = Harness(ReleasePreparationState.Ready);

            await harness.Processor.RunCycleAsync(CancellationToken.None);

            // Not a message to another worker with a list and a timer of its own: the
            // runner that found it sends it, before it takes another book.
            harness.Grabs.Verify(
                g => g.SendForAsync(LibraryBookId, It.IsAny<CancellationToken>(), It.IsAny<string?>()),
                Times.Once);
        }

        [Theory]
        [InlineData(ReleasePreparationState.NeedsMeteredIndex)]
        [InlineData(ReleasePreparationState.Unresolvable)]
        [InlineData(ReleasePreparationState.NotPrepared)]
        public async Task NothingIsGrabbedForABookNothingWouldSend(ReleasePreparationState state)
        {
            // Sending on "a post exists" is how the backfill came to report fifteen
            // skipped and nothing sent, cycle after cycle: it acted on an event that did
            // not mean what it needed, for books whose articles had expired.
            var harness = Harness(state);

            await harness.Processor.RunCycleAsync(CancellationToken.None);

            harness.Grabs.Verify(
                g => g.SendForAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task NothingIsResolvedWhenNoReleaseWasFound()
        {
            var harness = Harness(ReleasePreparationState.Ready, found: false);

            await harness.Processor.RunCycleAsync(CancellationToken.None);

            harness.Preparation.Verify(
                p => p.PrepareAsync(It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<DateTime?>()), Times.Never);
            harness.Grabs.Verify(
                g => g.SendForAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task PreparationSwitchedOffSendsNothingThatHasNotBeenResolved()
        {
            // This used to grab on Found, as the best that would ever be known with
            // nothing resolving. Measured 2026-12-04, the one time it was switched off on
            // the live instance: 787 books added to the library in three hours on nothing
            // but a post existing, 755 of which no index could then supply, and 151
            // thanks pressed along the way. Somebody who switches resolving off is asking
            // for less to happen, not for the check that guards the library to go with it.
            var harness = Harness(ReleasePreparationState.Ready, prepareEnabled: false);

            await harness.Processor.RunCycleAsync(CancellationToken.None);

            harness.Preparation.Verify(
                p => p.PrepareAsync(It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<DateTime?>()), Times.Never);
            harness.Grabs.Verify(
                g => g.SendForAsync(It.IsAny<int>(), It.IsAny<CancellationToken>(), It.IsAny<string?>()),
                Times.Never);
        }

        [Fact]
        public async Task PreparationSwitchedOffStillSendsWhatIsAlreadyResolved()
        {
            // The answer is in hand; sending it resolves nothing and costs no request.
            var harness = Harness(
                ReleasePreparationState.NotPrepared,
                prepareEnabled: false,
                alreadyStored: new SuggestionRelease
                {
                    Asin = Asin,
                    Status = SuggestionReleaseStatus.Found,
                    Preparation = ReleasePreparationState.Ready,
                    CheckedAt = DateTime.UtcNow,
                });

            await harness.Processor.RunCycleAsync(CancellationToken.None);

            harness.Grabs.Verify(
                g => g.SendForAsync(LibraryBookId, It.IsAny<CancellationToken>(), It.IsAny<string?>()),
                Times.Once);
        }

        [Fact]
        public async Task AReleaseThatNeedsAThankIsNotTakenWhileNoneCanBePressed()
        {
            // A blocked quota holds the book it blocks. Taken anyway, the runner reads
            // the forum post, is refused at the thank, and puts the book back for the
            // next list - which is how a spent allowance became two requests a second.
            var harness = Harness(
                ReleasePreparationState.Ready,
                thanksOpen: [false],
                alreadyStored: UnreadForumPost());

            await harness.Processor.RunCycleAsync(CancellationToken.None);

            harness.Preparation.Verify(
                p => p.PrepareAsync(It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<DateTime?>()), Times.Never);
        }

        [Fact]
        public async Task AReleaseThatNeedsAThankIsHeldWhenTheAllowanceRanOutAfterTheListWasBuilt()
        {
            // The list is minutes old by the time a book is taken from it. Open when it
            // was built, spent when the runner arrives: the runner asks before it reads.
            var harness = Harness(
                ReleasePreparationState.Ready,
                thanksOpen: [true, false],
                alreadyStored: UnreadForumPost());

            await harness.Processor.RunCycleAsync(CancellationToken.None);

            harness.Preparation.Verify(
                p => p.PrepareAsync(It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<DateTime?>()), Times.Never);
            harness.Grabs.Verify(
                g => g.SendForAsync(It.IsAny<int>(), It.IsAny<CancellationToken>(), It.IsAny<string?>()),
                Times.Never);
        }

        [Fact]
        public async Task AReleaseThatNeedsAThankIsResolvedWhileOneCanBePressed()
        {
            var harness = Harness(
                ReleasePreparationState.Ready,
                thanksOpen: [true],
                alreadyStored: UnreadForumPost());

            await harness.Processor.RunCycleAsync(CancellationToken.None);

            harness.Preparation.Verify(
                p => p.PrepareAsync(Asin, It.IsAny<CancellationToken>(), It.IsAny<DateTime?>()), Times.Once);
        }

        /// <summary>A forum post found, never read: resolving it would press thank.</summary>
        private static SuggestionRelease UnreadForumPost() => new()
        {
            Asin = Asin,
            Status = SuggestionReleaseStatus.Found,
            Preparation = ReleasePreparationState.NotPrepared,
            IndexerName = AutoGrabCandidate.AbookLinkIndexerName,
            CheckedAt = DateTime.UtcNow,
        };

        private sealed record TestHarness(
            SuggestionReleaseCheckProcessor Processor,
            Mock<IReleasePreparationService> Preparation,
            Mock<IAutoGrabBackfillService> Grabs);

        /// <summary>
        /// One library book, monitored and fileless, never checked - which is the shortest
        /// route to a single target in the work list.
        /// </summary>
        private TestHarness Harness(
            ReleasePreparationState prepared,
            bool found = true,
            bool prepareEnabled = true,
            SuggestionRelease? alreadyStored = null,
            bool[]? thanksOpen = null)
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
            var stored = new Dictionary<string, SuggestionRelease>(StringComparer.OrdinalIgnoreCase);
            if (alreadyStored is not null)
            {
                stored[alreadyStored.Asin] = alreadyStored;
            }

            store.Setup(s => s.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync(stored);
            store.Setup(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string asin, CancellationToken _) => stored.GetValueOrDefault(asin));

            var library = new Mock<ILibraryListService>();
            library.Setup(l => l.GetAllAsync()).ReturnsAsync([
                new LibraryAudiobookListItem
                {
                    Id = LibraryBookId,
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
                    It.IsAny<CancellationToken>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<string?>()))
                .ReturnsAsync(new SuggestionRelease
                {
                    Asin = Asin,
                    Status = found ? SuggestionReleaseStatus.Found : SuggestionReleaseStatus.NotFound
                });

            var preparation = new Mock<IReleasePreparationService>();
            preparation.Setup(p => p.PrepareAsync(
                    It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<DateTime?>()))
                .ReturnsAsync(prepared);

            var grabs = new Mock<IAutoGrabBackfillService>();
            grabs.Setup(g => g.SendForAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);

            // What the thank budget answers each time it is asked, the last answer
            // repeating: once when the list is built, and again when a book is taken.
            var answers = new Queue<bool>(thanksOpen ?? [true]);
            var thanks = new Mock<IAbookThankBudget>();
            thanks.Setup(t => t.CheckAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(() =>
                {
                    var open = answers.Count > 1 ? answers.Dequeue() : answers.Peek();
                    return new AbookThankDecision(open, open ? null : "No room.", 0, null);
                });

            var services = new ServiceCollection();
            services.AddSingleton(thanks.Object);
            services.AddSingleton(new NzbKingOutage());
            services.AddSingleton(configuration.Object);
            services.AddSingleton(suggestions.Object);
            services.AddSingleton(store.Object);
            services.AddSingleton(library.Object);
            services.AddSingleton(discover.Object);
            services.AddSingleton(checks.Object);
            services.AddSingleton(preparation.Object);
            services.AddSingleton(grabs.Object);
            var provider = services.BuildServiceProvider();
            _providers.Add(provider);

            var processor = new SuggestionReleaseCheckProcessor(
                NullLogger<SuggestionReleaseCheckProcessor>.Instance,
                provider.GetRequiredService<IServiceScopeFactory>(),
                new GrabQueuePace(TimeProvider.System),
                TimeProvider.System);

            return new TestHarness(processor, preparation, grabs);
        }
    }
}
