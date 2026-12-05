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
using Listenarr.Application.Audiobooks.Suggestions;
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Application.Audiobooks.AutoGrab
{
    /// <summary>
    /// What the automatic path is allowed to grab, and what it is allowed to grab twice.
    ///
    /// <para>
    /// The quality scorer rates format, language, size, seeders and age and starts every
    /// release at 100. Nothing in it compares a title or an author, so the automatic
    /// search grabbed the best-scoring release of whatever its loose query returned.
    /// Measured 2026-10-30 over five grabs: one right, four wrong, one of which imported
    /// and had to be unpicked by hand. The identity gate is the rule below, applied as a
    /// rejection rather than a penalty - a release that is a different book does not
    /// become this one by being the only thing left, which is exactly the position a
    /// retry after a failure is in.
    /// </para>
    /// <para>
    /// The gate itself is private to <c>DownloadService.SearchAndDownloadAsync</c>, which
    /// takes eighteen dependencies; what is asserted here is the rule it applies, against
    /// the real release titles that were measured. If the gate is ever rewired to another
    /// rule, these keep passing and the wrong books come back - so change them together.
    /// </para>
    /// </summary>
    [Trait("Name", "AutomaticGrabIdentityTests")]
    [Trait("Category", "Application")]
    public sealed class AutomaticGrabIdentityTests : BaseTests
    {
        [Theory]
        // The four that were grabbed wrongly, as the indexer titled them.
        [InlineData("A Little History of Poetry", "His Illegal Self", "Peter Carey", false)]
        [InlineData("Mana Runners", "Fringe Runner", "Rachel Aukes", false)]
        [InlineData("Tales of Light and Life", "Stories of Light and Dark", "Various", false)]
        [InlineData("John Carey - A Little History of Poetry", "His Illegal Self", "Peter Carey", false)]
        // A shared surname is not an identification: Carey is in both, the title is not.
        [InlineData("Peter Carey - A Little History of Poetry", "His Illegal Self", "Peter Carey", false)]
        // And the ordinary right answer still passes, however the poster wrote it.
        [InlineData("Peter Carey - His Illegal Self (2008) [MP3]", "His Illegal Self", "Peter Carey", true)]
        [InlineData("His Illegal Self by Peter Carey", "His Illegal Self", "Peter Carey", true)]
        public void OnlyAReleaseThatNamesTheBookAndItsAuthorIsGrabbed(
            string releaseTitle, string bookTitle, string author, bool expected) =>
            Assert.Equal(
                expected,
                SuggestionReleaseMatch.TitleAndAuthorMatch(releaseTitle, bookTitle, [author]));

        [Fact]
        public void AnEbookPostedUnderTheBooksNameIsNotTheRecording()
        {
            // 34.8 MB against ten and a half hours is under one kbps.
            Assert.False(SuggestionReleaseMatch.CouldBeTheRecording(36_490_000, 630));
            Assert.True(SuggestionReleaseMatch.CouldBeTheRecording(300_000_000, 630));
        }

        [Fact]
        public async Task TheBackfillSendsTheStoredReleaseForEveryBookWaiting()
        {
            var sent = new List<int>();
            var backfill = Build(
                waiting: [Item(1, "Red Winter"), Item(2, "Drive")],
                inFlight: [],
                onGrab: book => { sent.Add(book.Id); return true; });

            var report = await backfill.RunAsync(10);

            Assert.Equal(2, report.Considered);
            Assert.Equal(2, report.Sent);
            Assert.Equal([1, 2], sent);
        }

        [Fact]
        public async Task TheBackfillSaysATimerAskedForTheBook()
        {
            // The retirement rule only retires a failure a timer caused; a book a person
            // added keeps its failure visible. The backfill is a timer, and when this flag
            // was missing it was the dominant grab path, so nothing retired at all.
            var asked = new List<bool>();
            var releases = new Mock<ISuggestionReleaseService>();
            releases
                // Every argument spelled out: an optional parameter added to this method
                // is source-compatible but setup-incompatible, so a shorter expression
                // tree silently stops matching and the mock returns default.
                .Setup(r => r.GrabStoredAsync(
                    It.IsAny<Audiobook>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>()))
                .ReturnsAsync((Audiobook _, CancellationToken _, bool automatic, string? _) =>
                {
                    asked.Add(automatic);
                    return true;
                });

            await BuildWith(releases, [Item(1, "Red Winter")]).RunAsync(10);

            Assert.Equal([true], asked);
        }

        [Fact]
        public async Task ABookWhoseDownloadIsAlreadyRunningIsNotSentAgain()
        {
            // Wanted stays true for the whole life of the download - monitored, fileless
            // and obtainable are all still true while it runs - so without this guard a
            // backfill on a timer sends every book again on every cycle.
            var sent = new List<int>();
            var backfill = Build(
                waiting: [Item(1, "Red Winter"), Item(2, "Drive")],
                inFlight: [2],
                onGrab: book => { sent.Add(book.Id); return true; });

            var report = await backfill.RunAsync(10);

            Assert.Equal(1, report.Considered);
            Assert.Equal([1], sent);
        }

        [Fact]
        public async Task OnlyTheCapGoesPerRun()
        {
            var sent = new List<int>();
            var backfill = Build(
                waiting: [.. Enumerable.Range(1, 40).Select(id => Item(id, $"Book {id}"))],
                inFlight: [],
                onGrab: book => { sent.Add(book.Id); return true; });

            await backfill.RunAsync(15);

            Assert.Equal(15, sent.Count);
        }

        [Fact]
        public async Task OneBookThatWillNotSendDoesNotAbandonTheRest()
        {
            var sent = new List<int>();
            var backfill = Build(
                waiting: [Item(1, "One"), Item(2, "Two"), Item(3, "Three")],
                inFlight: [],
                onGrab: book => book.Id == 2
                    ? throw new InvalidOperationException("the forum said no")
                    : Also(sent, book.Id));

            var report = await backfill.RunAsync(10);

            Assert.Equal([1, 3], sent);
            Assert.Equal(2, report.Sent);
            Assert.Equal(1, report.Skipped);
        }

        [Fact]
        public async Task AReleaseNobodyHasResolvedYetIsLeftForPreparation()
        {
            // Found says abook.link holds a post, not that anything can be fetched for
            // it. Sending one in that state resolves it on the download path instead:
            // the post is read, thanked if it is gated, and the metered index asked
            // whatever the setting says - and nothing learned is written down, so the
            // same books come round every cycle. Measured 2026-12-05: 757 waiting, none
            // sent, fifteen skipped, three requests to an index that was switched off.
            var sent = new List<int>();
            var backfill = Build(
                waiting: [Item(1, "Not resolved"), Item(2, "Not resolved either"), Item(3, "Ready to send")],
                inFlight: [],
                onGrab: book => Also(sent, book.Id),
                preparation: PreparedAmong(
                    3,
                    (1, ReleasePreparationState.NotPrepared),
                    (2, ReleasePreparationState.NotPrepared)));

            var report = await backfill.RunAsync(10);

            Assert.Equal([3], sent);
            Assert.Equal(1, report.Considered);
        }

        [Theory]
        [InlineData(false, new int[0])]
        [InlineData(true, new[] { 1 })]
        public async Task AReleaseTheMeteredIndexResolvedIsOnlySentWhileThatIndexMayBeAsked(
            bool meteredAllowed, int[] expected)
        {
            // Its NZB is fetched from that index. With the index switched off the fetch
            // is refused, and it would be refused again every ten minutes from the front
            // of the queue.
            var sent = new List<int>();
            var checks = PreparedAmong(1);
            checks["B000000001"].ResolvedVia = "NZBKing";
            var backfill = Build(
                waiting: [Item(1, "Held by the metered index")],
                inFlight: [],
                onGrab: book => Also(sent, book.Id),
                preparation: checks,
                meteredAllowed: meteredAllowed);

            await backfill.RunAsync(10);

            Assert.Equal(expected, sent);
        }

        [Fact]
        public async Task ABookThatNeedsAnNzbByHandIsNotAttempted()
        {
            var sent = new List<int>();
            var backfill = Build(
                waiting: [Item(1, "Needs a file by hand"), Item(2, "Worth a try")],
                inFlight: [],
                onGrab: book => Also(sent, book.Id),
                preparation: PreparedAmong(2, (1, ReleasePreparationState.Unresolvable)));

            var report = await backfill.RunAsync(10);

            Assert.Equal([2], sent);
            Assert.Equal(1, report.Considered);
        }

        [Fact]
        public async Task OneTheFreeIndexesLackIsNotAttemptedAutomatically()
        {
            // This used to be attempted, on the reasoning that NeedsMeteredIndex means
            // only "the free indexes had nothing and preparation was not allowed to spend
            // NZBKing", and a grab is allowed to spend it. Right in principle; wrong by
            // three orders of magnitude.
            //
            // Measured 2026-11-10, with preparation allowed the metered index for eighty
            // minutes: 1,517 NZBKing tokens, 1,293 books resolved, and exactly **one**
            // resolved via NZBKing - the only such book in the database. 687 of them came
            // back reading "No index holds this release", so NZBKing did not have them
            // either. The name says a metered index would help; the detail says nothing
            // holds it at all.
            //
            // An automatic attempt therefore costs a token, a queue slot ahead of a book
            // that can be sent, and - since a failed grab blocklists its release - a
            // blocked release, about 1,400 times for each book gained. A person grabbing
            // by hand still asks the metered index; that path is unchanged.
            var sent = new List<int>();
            var backfill = Build(
                waiting: [Item(1, "Maybe on the metered index"), Item(2, "Worth a try")],
                inFlight: [],
                onGrab: book => Also(sent, book.Id),
                preparation: PreparedAmong(2, (1, ReleasePreparationState.NeedsMeteredIndex)));

            await backfill.RunAsync(10);

            Assert.Equal([2], sent);
        }

        [Fact]
        public async Task ABookThatHasLostItsAttemptsForTodayIsLeftAlone()
        {
            // Under Fire was grabbed eight times in ninety minutes: its block was recorded
            // from NZBgeek's size and the stored release carries abook.link's, 11% apart,
            // so the blocklist missed it and the timer sent it again every cycle. The cap
            // holds whether or not the next size disagreement fits the tolerance.
            var sent = new List<int>();
            var backfill = Build(
                waiting: [Item(1, "Under Fire"), Item(2, "Worth a try")],
                inFlight: [],
                onGrab: book => Also(sent, book.Id),
                failuresToday: new Dictionary<int, int> { [1] = 5 });

            await backfill.RunAsync(10);

            Assert.Equal([2], sent);
        }

        [Fact]
        public async Task AFewFailuresTodayDoNotStopABookBeingTriedAgain()
        {
            var sent = new List<int>();
            var backfill = Build(
                waiting: [Item(1, "Two strikes")],
                inFlight: [],
                onGrab: book => Also(sent, book.Id),
                failuresToday: new Dictionary<int, int> { [1] = 2 });

            await backfill.RunAsync(10);

            Assert.Equal([1], sent);
        }

        [Fact]
        public async Task ABookNobodyHasAReleaseForIsNotAttempted()
        {
            // The regression that stalled it: filtering on the preparation state alone let
            // through every book whose last check said NotFound. Seven cycles in a row
            // reported fifteen skipped and nothing sent, because the front of the queue was
            // all unobtainable while 524 books that did have a release went unreached.
            var sent = new List<int>();
            var backfill = Build(
                waiting: [Item(1, "Nobody holds this"), Item(2, "Somebody does")],
                inFlight: [],
                onGrab: book => Also(sent, book.Id),
                preparation: new Dictionary<string, SuggestionRelease>(StringComparer.OrdinalIgnoreCase)
                {
                    ["B000000001"] = new()
                    {
                        Asin = "B000000001",
                        Status = SuggestionReleaseStatus.NotFound,
                        Preparation = ReleasePreparationState.NotPrepared,
                    },
                    // Ready, not NeedsMeteredIndex: this book is only here to be the one
                    // that does get sent, and a book the free indexes lack is no longer
                    // sent automatically either. What this test is about is the one above.
                    ["B000000002"] = new()
                    {
                        Asin = "B000000002",
                        Status = SuggestionReleaseStatus.Found,
                        Preparation = ReleasePreparationState.Ready,
                    },
                });

            var report = await backfill.RunAsync(10);

            Assert.Equal([2], sent);
            Assert.Equal(1, report.Considered);
        }

        [Fact]
        public async Task ABookNeverCheckedIsNotAttemptedEither()
        {
            // No stored check at all means no release to grab; GrabStoredAsync would
            // return false and the cycle's budget would be spent finding that out.
            var sent = new List<int>();
            var backfill = Build(
                waiting: [Item(1, "Never checked")],
                inFlight: [],
                onGrab: book => Also(sent, book.Id),
                preparation: new Dictionary<string, SuggestionRelease>(StringComparer.OrdinalIgnoreCase));

            var report = await backfill.RunAsync(10);

            Assert.Empty(sent);
            Assert.Equal(0, report.Considered);
        }

        /// <summary>A Found check for each book, with its NZB already in hand.</summary>
        private static Dictionary<string, SuggestionRelease> Found(
            IReadOnlyList<LibraryAudiobookListItem> waiting) =>
            waiting.ToDictionary(
                item => item.Asin!,
                item => new SuggestionRelease
                {
                    Asin = item.Asin!,
                    Status = SuggestionReleaseStatus.Found,
                    Preparation = ReleasePreparationState.Ready,
                },
                StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Found checks for books 1..<paramref name="count"/>, with the named ones at the
        /// preparation state given. The unnamed ones are Ready, so they are the books a
        /// test expects to see sent.
        /// </summary>
        private static Dictionary<string, SuggestionRelease> PreparedAmong(
            int count, params (int Id, ReleasePreparationState State)[] states)
        {
            var map = Enumerable.Range(1, count).ToDictionary(
                id => $"B{id:D9}",
                id => new SuggestionRelease
                {
                    Asin = $"B{id:D9}",
                    Status = SuggestionReleaseStatus.Found,
                    Preparation = ReleasePreparationState.Ready,
                },
                StringComparer.OrdinalIgnoreCase);

            foreach (var (id, state) in states)
            {
                map[$"B{id:D9}"].Preparation = state;
            }

            return map;
        }

        private static Dictionary<string, SuggestionRelease> Prepared(
            params (int Id, ReleasePreparationState State)[] states) =>
            states.ToDictionary(
                state => $"B{state.Id:D9}",
                state => new SuggestionRelease
                {
                    Asin = $"B{state.Id:D9}",
                    Status = SuggestionReleaseStatus.Found,
                    Preparation = state.State
                },
                StringComparer.OrdinalIgnoreCase);

        private static bool Also(List<int> sent, int id)
        {
            sent.Add(id);
            return true;
        }

        private static LibraryAudiobookListItem Item(int id, string title) =>
            new() { Id = id, Title = title, Asin = $"B{id:D9}", Wanted = true };

        private static IAutoGrabBackfillService BuildWith(
            Mock<ISuggestionReleaseService> releases,
            IReadOnlyList<LibraryAudiobookListItem> waiting)
        {
            var library = new Mock<ILibraryListService>();
            library.Setup(l => l.GetAllAsync()).ReturnsAsync(waiting);

            var books = new Mock<IAudiobookRepository>();
            books.Setup(r => r.GetByIdAsync(It.IsAny<int>()))
                .ReturnsAsync((int id) => new Audiobook { Id = id, Title = $"Book {id}", Asin = $"B{id:D9}" });

            var downloads = new Mock<IDownloadRepository>();
            downloads.Setup(r => r.GetActiveAudiobookIdsAsync(It.IsAny<IEnumerable<DownloadStatus>>()))
                .ReturnsAsync([]);
            downloads.Setup(r => r.GetByAudiobookIdAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync([]);

            var checks = new Mock<ISuggestionReleaseRepository>();
            checks.Setup(r => r.GetAllAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(Found(waiting));

            // Metered asking allowed, which is what lets a NeedsMeteredIndex book be
            // offered at all: the state records that nothing asked, not that nothing holds it.
            var configuration = new Mock<IConfigurationService>();
            configuration.Setup(c => c.GetApplicationSettingsAsync())
                .ReturnsAsync(new ApplicationSettings { PrepareReleasesMayUseMeteredIndexes = true });

            return new AutoGrabBackfillService(
                library.Object,
                books.Object,
                downloads.Object,
                checks.Object,
                releases.Object,
                configuration.Object,
                TimeProvider.System,
                NullLogger<AutoGrabBackfillService>.Instance);
        }

        private static IAutoGrabBackfillService Build(
            IReadOnlyList<LibraryAudiobookListItem> waiting,
            IReadOnlyList<int> inFlight,
            Func<Audiobook, bool> onGrab,
            IReadOnlyDictionary<string, SuggestionRelease>? preparation = null,
            IReadOnlyDictionary<int, int>? failuresToday = null,
            bool meteredAllowed = true)
        {
            var library = new Mock<ILibraryListService>();
            library.Setup(l => l.GetAllAsync()).ReturnsAsync(waiting);

            var books = new Mock<IAudiobookRepository>();
            books.Setup(r => r.GetByIdAsync(It.IsAny<int>()))
                .ReturnsAsync((int id) => new Audiobook { Id = id, Title = $"Book {id}", Asin = $"B{id:D9}" });

            var downloads = new Mock<IDownloadRepository>();
            downloads.Setup(r => r.GetActiveAudiobookIdsAsync(It.IsAny<IEnumerable<DownloadStatus>>()))
                .ReturnsAsync([.. inFlight]);
            downloads.Setup(r => r.GetByAudiobookIdAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((int id, CancellationToken _) =>
                    [.. Enumerable.Range(0, failuresToday?.GetValueOrDefault(id) ?? 0)
                        .Select(_ => new Download
                        {
                            Status = DownloadStatus.Failed,
                            StartedAt = DateTime.UtcNow.AddHours(-1)
                        })]);

            // Unless a test says otherwise, every waiting book has a release found for it -
            // which is what the backfill now requires and what the other cases are about.
            var checks = new Mock<ISuggestionReleaseRepository>();
            checks.Setup(r => r.GetAllAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(preparation ?? Found(waiting));

            var releases = new Mock<ISuggestionReleaseService>();
            releases
                .Setup(r => r.GrabStoredAsync(
                    It.IsAny<Audiobook>(), It.IsAny<CancellationToken>(), It.IsAny<bool>(), It.IsAny<string?>()))
                .ReturnsAsync((Audiobook book, CancellationToken _, bool _, string? _) => onGrab(book));

            // Metered asking allowed, which is what lets a NeedsMeteredIndex book be
            // offered at all: the state records that nothing asked, not that nothing holds it.
            var configuration = new Mock<IConfigurationService>();
            configuration.Setup(c => c.GetApplicationSettingsAsync())
                .ReturnsAsync(new ApplicationSettings { PrepareReleasesMayUseMeteredIndexes = meteredAllowed });

            return new AutoGrabBackfillService(
                library.Object,
                books.Object,
                downloads.Object,
                checks.Object,
                releases.Object,
                configuration.Object,
                TimeProvider.System,
                NullLogger<AutoGrabBackfillService>.Instance);
        }
    }
}
