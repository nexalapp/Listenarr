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
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Application.Audiobooks.AutoGrab
{
    /// <summary>
    /// What a run adds, and in what order.
    ///
    /// <para>
    /// This adds books to somebody's library without being asked each time, so the
    /// promises worth pinning are the ones that bound it: only a book a check already
    /// found a release for, never more than the run allows, each book once however many
    /// lists offer it, and the lists drawn from in the order they were put in.
    /// </para>
    /// </summary>
    [Trait("Name", "AutoGrabServiceTests")]
    [Trait("Category", "Application")]
    public sealed class AutoGrabServiceTests : BaseTests
    {
        private static readonly DateTime Now = new(2026, 10, 25, 12, 0, 0, DateTimeKind.Utc);

        private readonly Mock<IConfigurationService> _configuration = new();
        private readonly Mock<ISuggestionService> _suggestions = new();
        private readonly Mock<IDiscoverService> _discover = new();
        private readonly Mock<ISuggestionReleaseRepository> _releases = new();
        private readonly Mock<IAudiobookRepository> _audiobooks = new();
        private readonly Mock<IAutoGrabBackfillService> _backfill = new();
        private readonly Mock<ILibraryAddService> _library = new();
        private readonly Mock<IAbookThankBudget> _thanks = new();
        private readonly ApplicationSettings _settings = new();
        private readonly Dictionary<string, SuggestionRelease> _found = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<LibraryAddOperationRequest> _added = [];

        private readonly List<SuggestedBook> _authorBooks = [];
        private readonly List<SuggestedBook> _seriesBooks = [];
        private readonly List<DiscoverSectionFeed> _chartSections = [];

        private AutoGrabService BuildService()
        {
            _configuration.Setup(c => c.GetApplicationSettingsAsync()).ReturnsAsync(_settings);
            _suggestions.Setup(s => s.GetAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new SuggestionSnapshot(
                    [new AuthorSuggestionGroup("An author", null, null, 1, false, _authorBooks)],
                    [new SeriesSuggestionGroup("A series", null, 1, false, _seriesBooks)],
                    [],
                    new SuggestionCoverage(0, 0, 0, 0),
                    []));
            _discover.Setup(d => d.GetFeedAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string source, CancellationToken _) => new DiscoverFeed(
                    source, _chartSections, 5, true, null, DiscoverRefreshStatus.Idle));
            _releases.Setup(r => r.GetAllAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => _found);
            _library
                .Setup(l => l.AddToLibraryAsync(
                    It.IsAny<LibraryAddOperationRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((LibraryAddOperationRequest request, CancellationToken _) =>
                {
                    _added.Add(request);
                    return new LibraryAddOperationResult
                    {
                        Added = true,
                        DownloadSent = true,
                        Message = "Added"
                    };
                });

            _thanks
                .Setup(t => t.CheckAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AbookThankDecision(true, null, 0, null));

            return new AutoGrabService(
                _configuration.Object,
                _suggestions.Object,
                _discover.Object,
                _releases.Object,
                _audiobooks.Object,
                _backfill.Object,
                _library.Object,
                _thanks.Object,
                new FixedClock(Now),
                NullLogger<AutoGrabService>.Instance);
        }

        [Fact]
        public async Task Preview_WithNothingTicked_PlansNothingAndSaysWhy()
        {
            Configure(enabled: true);
            Offer(_seriesBooks, "B1", "Drive");
            Found("B1");

            var plan = await BuildService().PreviewAsync();

            Assert.Empty(plan.Candidates);
            Assert.Equal("No list is ticked.", plan.Unavailable);
        }

        [Fact]
        public async Task Preview_OffersOnlyBooksACheckFoundAReleaseFor()
        {
            Configure(enabled: true, new AutoGrabSource(AutoGrabSources.Series));
            Offer(_seriesBooks, "B1", "Has a release");
            Offer(_seriesBooks, "B2", "Nobody holds this");
            Found("B1");

            var plan = await BuildService().PreviewAsync();

            Assert.Equal(["B1"], plan.Candidates.Select(candidate => candidate.Asin));
        }

        [Fact]
        public async Task Preview_LeavesOutABookWhoseCheckCameBackNotFound()
        {
            Configure(enabled: true, new AutoGrabSource(AutoGrabSources.Series));
            Offer(_seriesBooks, "B1", "Checked and absent");
            _found["B1"] = new SuggestionRelease { Asin = "B1", Status = SuggestionReleaseStatus.NotFound };

            Assert.Empty((await BuildService().PreviewAsync()).Candidates);
        }

        [Fact]
        public async Task Preview_DrawsFromTheListsInTheOrderTheyWereGiven()
        {
            Configure(enabled: true,
                new AutoGrabSource(AutoGrabSources.Discover, "1"),
                new AutoGrabSource(AutoGrabSources.Series));
            Offer(_seriesBooks, "B1", "From the series");
            Chart("1", "Science Fiction & Fantasy", ("B2", "From the chart"));
            Found("B1", "B2");

            var plan = await BuildService().PreviewAsync();

            Assert.Equal(["B2", "B1"], plan.Candidates.Select(candidate => candidate.Asin));
        }

        [Fact]
        public async Task Preview_OffersABookOnceHoweverManyListsHaveIt()
        {
            Configure(enabled: true,
                new AutoGrabSource(AutoGrabSources.Series),
                new AutoGrabSource(AutoGrabSources.Discover, "1"));
            Offer(_seriesBooks, "B1", "Drive");
            Chart("1", "Science Fiction & Fantasy", ("B1", "Drive"));
            Found("B1");

            var plan = await BuildService().PreviewAsync();

            var candidate = Assert.Single(plan.Candidates);
            // The list it is counted against is the one that gets to it first.
            Assert.Equal("From your series", candidate.SourceLabel);
        }

        [Fact]
        public async Task Preview_PlansEveryWaitingBook()
        {
            // There is no count per run any more: what a run does is bounded by the
            // lanes it draws through, not by a number chosen in advance.
            Configure(enabled: true, new AutoGrabSource(AutoGrabSources.Series));
            for (var index = 1; index <= 5; index++)
            {
                Offer(_seriesBooks, $"B{index}", $"Book {index}");
                Found($"B{index}");
            }

            var plan = await BuildService().PreviewAsync();

            Assert.Equal(5, plan.Candidates.Count);
            Assert.Equal(5, plan.Available);
        }

        [Fact]
        public async Task Preview_CountsWhatEachListContributed()
        {
            Configure(enabled: true,
                new AutoGrabSource(AutoGrabSources.Series),
                new AutoGrabSource(AutoGrabSources.Discover, "1"));
            Offer(_seriesBooks, "B1", "One");
            Chart("1", "Science Fiction & Fantasy", ("B2", "Two"), ("B3", "Three"));
            Found("B1", "B2", "B3");

            var plan = await BuildService().PreviewAsync();

            Assert.Equal(
                [("From your series", 1), ("Science Fiction & Fantasy", 2)],
                plan.BySource.Select(count => (count.Label, count.Available)));
        }

        [Fact]
        public async Task Grab_AddsTheBookMonitoredAndSearching()
        {
            Configure(enabled: true, new AutoGrabSource(AutoGrabSources.Series));
            Offer(_seriesBooks, "B1", "Drive", author: "James S. A. Corey", image: "https://example.invalid/c.jpg");
            Found("B1");

            var outcome = await GrabFirstAsync();

            var request = Assert.Single(_added);
            // Monitored and AutoSearch together are what make the add path send the
            // release the check already found, instead of searching again.
            Assert.True(request.Monitored);
            Assert.True(request.AutoSearch);
            // And that nobody asked for it. Monitored+AutoSearch make the add path send
            // the release; Automatic is what lets the failure of that send clear itself
            // out of the queue afterwards. Without it every book a followed list brought
            // in was stamped asked-for-by-hand - thirteen Kris Longknife failures sat in
            // the queue on 2026-11-04 for exactly that reason.
            Assert.True(request.Automatic);
            Assert.Equal("B1", request.Metadata.Asin);
            Assert.Equal("Drive", request.Metadata.Title);
            Assert.Equal("James S. A. Corey", Assert.Single(request.Metadata.Authors!));
            // The catalogue record travels with it: a book grabbed by the queue looks
            // like the same book added by hand.
            Assert.Equal("https://example.invalid/c.jpg", request.Metadata.ImageUrl);
            Assert.True(outcome.Added);
        }

        [Fact]
        public async Task Grab_StampsEveryBookAsAutomatic_NotJustTheFirst()
        {
            Configure(enabled: true, new AutoGrabSource(AutoGrabSources.Series));
            Offer(_seriesBooks, "B1", "Drive");
            Offer(_seriesBooks, "B2", "Mutineer");
            Offer(_seriesBooks, "B3", "Afraid");
            Found("B1", "B2", "B3");

            var service = BuildService();
            foreach (var candidate in (await service.PreviewAsync()).Candidates)
            {
                await service.GrabAsync(candidate);
            }

            // NotEmpty before All: a universal claim over an empty list is satisfied by
            // nothing at all, and this list is built by the code under test, so it is
            // exactly the shape that passes while testing nothing.
            Assert.NotEmpty(_added);
            Assert.Equal(3, _added.Count);
            Assert.All(_added, request => Assert.True(request.Automatic));
        }

        [Fact]
        public async Task Grab_HoldsABookWhenTheThankBudgetIsSpent()
        {
            // This book comes from abook.link, so it costs a thank. Adding it anyway
            // would leave a book in the library that nothing will download - which is
            // exactly the backlog this rule replaced. It is held, not failed: it stays
            // found and un-grabbed, and the queue offers it again when the allowance
            // comes round.
            Configure(enabled: true, new AutoGrabSource(AutoGrabSources.Series));
            Offer(_seriesBooks, "B1", "Needs a thank");
            Found("B1");

            var service = BuildService();
            _thanks
                .Setup(t => t.CheckAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AbookThankDecision(false, "the hourly thank limit", 120, null));

            var outcome = await GrabFirstAsync(service);

            Assert.Empty(_added);
            Assert.False(outcome.Added);
            Assert.Equal("the hourly thank limit", outcome.Error);
        }

        [Fact]
        public async Task Grab_TakesAReleaseThatNeedsNoThankWhileTheBudgetIsSpent()
        {
            // Holding the whole queue on a spent allowance would strand every Newznab
            // release behind a rationed one, this pass and every pass after.
            Configure(enabled: true, new AutoGrabSource(AutoGrabSources.Series));
            Offer(_seriesBooks, "B1", "Needs no thank");
            _found["B1"] = new SuggestionRelease
            {
                Asin = "B1",
                Status = SuggestionReleaseStatus.Found,
                IndexerName = "NZBgeek (Prowlarr)",
                ReleaseTitle = "Some release"
            };

            var service = BuildService();
            _thanks
                .Setup(t => t.CheckAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AbookThankDecision(false, "spent", 120, null));

            var outcome = await GrabFirstAsync(service);

            Assert.True(outcome.Added);
            Assert.Equal("Needs no thank", Assert.Single(_added).Metadata!.Title);
        }

        [Fact]
        public async Task Grab_DoesNotSpendTheThankBudgetOnAReleaseThatNeedsNoThank()
        {
            Configure(enabled: true, new AutoGrabSource(AutoGrabSources.Series));
            Offer(_seriesBooks, "B1", "From a Newznab indexer");
            _found["B1"] = new SuggestionRelease
            {
                Asin = "B1",
                Status = SuggestionReleaseStatus.Found,
                IndexerName = "NZBgeek (Prowlarr)",
                ReleaseTitle = "Some release"
            };

            var outcome = await GrabFirstAsync();

            // A Newznab release posts nothing to anybody's forum, so the thank budget is
            // none of its business and must not even be asked.
            Assert.True(outcome.Added);
            _thanks.Verify(t => t.CheckAsync(It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task Grab_ReportsABookThatWillNotAddWithoutThrowing()
        {
            Configure(enabled: true, new AutoGrabSource(AutoGrabSources.Series));
            Offer(_seriesBooks, "B1", "Breaks");
            Found("B1");

            // Built first: the general setup inside would otherwise win over this one,
            // because Moq takes the setup registered last.
            var service = BuildService();
            _library
                .Setup(l => l.AddToLibraryAsync(
                    It.IsAny<LibraryAddOperationRequest>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("no root folder"));

            var outcome = await GrabFirstAsync(service);

            // One book that will not add must not take the runner down with it.
            Assert.False(outcome.Added);
            Assert.Equal("no root folder", outcome.Error);
        }

        [Fact]
        public async Task Grab_DoesNotCountABookAlreadyHeldAsAFailure()
        {
            Configure(enabled: true, new AutoGrabSource(AutoGrabSources.Series));
            Offer(_seriesBooks, "B1", "Already yours");
            Found("B1");

            var service = BuildService();
            _library
                .Setup(l => l.AddToLibraryAsync(
                    It.IsAny<LibraryAddOperationRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LibraryAddOperationResult { Added = false, AlreadyExists = true });

            var outcome = await GrabFirstAsync(service);

            Assert.False(outcome.Added);
            Assert.Null(outcome.Error);
        }

        /// <summary>Grabs the first book the plan offers, which is what a runner does.</summary>
        private async Task<AutoGrabOutcome> GrabFirstAsync(IAutoGrabService? service = null)
        {
            service ??= BuildService();
            var plan = await service.PreviewAsync();
            return await service.GrabAsync(plan.Candidates[0]);
        }

        private void Configure(bool enabled, params AutoGrabSource[] sources) =>
            _settings.AutoGrabSettingsJson = AutoGrabSettingsJson.Write(
                new AutoGrabSettings(enabled, 60, sources));

        [Fact]
        public async Task AReleaseForABookAlreadyHeldIsTakenOutOfTheQueue()
        {
            // Left unrecorded it stays Ready and comes round on every pass: measured
            // 2026-11-28, 5,158 of 7,777 Ready releases were for books that already have
            // files, each re-read every cycle - 624,675 metadata reads in a day, which is
            // what made four runners look like one.
            var release = Held("B001", id: 7, withFiles: true, out var service);

            await service.GrabAsync(Candidate("B001"));

            Assert.Equal(ReleasePreparationState.Unresolvable, release.Preparation);
            _releases.Verify(r => r.SaveAsync(release, It.IsAny<CancellationToken>()), Times.Once);
            _backfill.Verify(
                b => b.SendForAsync(It.IsAny<int>(), It.IsAny<CancellationToken>(), It.IsAny<string?>()),
                Times.Never);
        }

        [Fact]
        public async Task AMonitoredBookWithNoFilesIsLeftWaiting()
        {
            // Only a book that needs nothing is retired. One in the library but still
            // empty is exactly what the queue exists to fill.
            var release = Held("B002", id: 8, withFiles: false, out var service);

            await service.GrabAsync(Candidate("B002"));

            // Still Ready, and now actually sent: the add was the only thing that ever
            // despatched a download, so a book already in the library got nothing at all.
            Assert.Equal(ReleasePreparationState.Ready, release.Preparation);
            _releases.Verify(
                r => r.SaveAsync(It.IsAny<SuggestionRelease>(), It.IsAny<CancellationToken>()), Times.Never);
            _backfill.Verify(
                b => b.SendForAsync(8, It.IsAny<CancellationToken>(), It.IsAny<string?>()), Times.Once);
        }

        /// <summary>
        /// A book the library already has, offered again. The service is built first on
        /// purpose: building it registers the library mock, so an override set before
        /// that is silently replaced.
        /// </summary>
        private SuggestionRelease Held(string asin, int id, bool withFiles, out AutoGrabService service)
        {
            Configure(true, new AutoGrabSource("series", null, true));
            service = BuildService();

            var existing = new Audiobook { Id = id, Title = "Already here", Monitored = true };
            if (withFiles)
            {
                existing.Files = [new AudiobookFile { Id = 1, AudiobookId = id }];
            }

            _library
                .Setup(l => l.AddToLibraryAsync(
                    It.IsAny<LibraryAddOperationRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new LibraryAddOperationResult
                {
                    AlreadyExists = true,
                    Message = "Audiobook already exists in library",
                    Audiobook = existing,
                });
            _audiobooks.Setup(r => r.GetByIdAsync(id)).ReturnsAsync(existing);

            var release = new SuggestionRelease
            {
                Asin = asin,
                Status = SuggestionReleaseStatus.Found,
                Preparation = ReleasePreparationState.Ready,
            };
            _releases.Setup(r => r.GetAsync(asin, It.IsAny<CancellationToken>())).ReturnsAsync(release);
            return release;
        }

        private static AutoGrabCandidate Candidate(string asin) =>
            new(asin,
                new SuggestedBook(asin, "A book", null, ["An author"], [], null, null, null, null, [],
                    null, null, null, null, null, "Audible", null, null, null, null),
                "series", "From your series", null, null, null);

        private static void Offer(
            List<SuggestedBook> into,
            string asin,
            string title,
            string author = "An author",
            string? image = null) =>
            into.Add(new SuggestedBook(
                asin, title, null, [author], [], image, null, null, null, [], null, null, null, null, null,
                "Audible", null, null, null, null));

        private void Chart(string sectionId, string name, params (string Asin, string Title)[] books) =>
            _chartSections.Add(new DiscoverSectionFeed(
                sectionId, name, 1, null, null, null, 0,
                books.Select((book, index) => new DiscoverEntry(
                    index + 1, null, null, null, true,
                    new SuggestedBook(
                        book.Asin, book.Title, null, ["An author"], [], null, null, null, null, [],
                        null, null, null, null, null, "Audible", null, null, null, null)))
                    .ToList()));

        private void Found(params string[] asins)
        {
            foreach (var asin in asins)
            {
                _found[asin] = new SuggestionRelease
                {
                    Asin = asin,
                    Status = SuggestionReleaseStatus.Found,
                    IndexerName = "Abook.link",
                    ReleaseTitle = $"Some release for {asin}"
                };
            }
        }

        private sealed class FixedClock(DateTime utcNow) : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => new(utcNow, TimeSpan.Zero);
        }

        [Fact]
        public async Task Preview_PutsTheReleasesThatCostNothingFirst()
        {
            // Measured on the live library: the queue was 91% abook.link, so a Newznab
            // release was reached at about one in eleven - stuck behind books that are
            // rationed, when it is free and could be fetched at once.
            Configure(enabled: true, new AutoGrabSource(AutoGrabSources.Series));
            foreach (var asin in new[] { "A1", "A2", "A3" })
            {
                Offer(_seriesBooks, asin, $"Abook {asin}");
                Found(asin);
            }

            Offer(_seriesBooks, "N1", "Newznab one");
            _found["N1"] = new SuggestionRelease
            {
                Asin = "N1",
                Status = SuggestionReleaseStatus.Found,
                IndexerName = "NZBgeek (Prowlarr)",
                ReleaseTitle = "Free to grab"
            };

            var plan = await BuildService().PreviewAsync();

            Assert.Equal("N1", plan.Candidates[0].Asin);
            Assert.Equal(4, plan.Candidates.Count);
            // The rationed ones keep the order their lists gave them.
            Assert.Equal(["A1", "A2", "A3"], plan.Candidates.Skip(1).Select(c => c.Asin));
        }
    }
}
