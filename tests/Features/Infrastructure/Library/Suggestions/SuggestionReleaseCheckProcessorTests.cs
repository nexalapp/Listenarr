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

using Listenarr.Application.Audiobooks.Suggestions;
using Listenarr.Infrastructure.Library.Suggestions.Workers;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Infrastructure.Library.Suggestions
{
    /// <summary>Which suggested books the background check asks about, and in what order.</summary>
    [Trait("Name", "SuggestionReleaseCheckProcessorTests")]
    [Trait("Category", "Suggestions")]
    public sealed class SuggestionReleaseCheckProcessorTests : BaseTests
    {
        private static readonly DateTime Now = new(2026, 10, 24, 0, 0, 0, DateTimeKind.Utc);
        private static readonly TimeSpan Week = TimeSpan.FromDays(7);

        [Fact]
        public void TheConcurrencyCeilingIsClampedRatherThanTrusted()
        {
            // Four by default. Zero or a negative is somebody turning it off by mistake
            // rather than asking for no checks at all - that is what the interval is for -
            // and the upper bound keeps a typo from queueing a thousand books against two
            // abook.link read slots.
            Assert.Equal(4, SuggestionReleaseCheckProcessor.ConcurrencyFrom(new ApplicationSettings()));
            Assert.Equal(4, SuggestionReleaseCheckProcessor.ConcurrencyFrom(null));
            Assert.Equal(1, SuggestionReleaseCheckProcessor.ConcurrencyFrom(
                new ApplicationSettings { SuggestionReleaseCheckConcurrency = 0 }));
            Assert.Equal(1, SuggestionReleaseCheckProcessor.ConcurrencyFrom(
                new ApplicationSettings { SuggestionReleaseCheckConcurrency = -5 }));
            Assert.Equal(16, SuggestionReleaseCheckProcessor.ConcurrencyFrom(
                new ApplicationSettings { SuggestionReleaseCheckConcurrency = 999 }));
            Assert.Equal(2, SuggestionReleaseCheckProcessor.ConcurrencyFrom(
                new ApplicationSettings { SuggestionReleaseCheckConcurrency = 2 }));
        }

        [Fact]
        public void ASuggestedBookCarriesTheListItCameFrom()
        {
            // The grab order keys its lists "kind" or "kind:sectionId"; a target has to
            // say which one it came from or the order cannot be applied to this queue.
            var targets = SuggestionReleaseCheckProcessor
                .Due(Snapshot([Book("A1")], [Book("S1")]), Checks(), Now, NoOrder, Week)
                .ToList();

            Assert.Equal("series", targets.Single(t => t.Asin == "S1").SourceKey);
            Assert.Equal("authors", targets.Single(t => t.Asin == "A1").SourceKey);
        }

        [Fact]
        public void ADiscoveredBookCarriesItsSection()
        {
            var targets = SuggestionReleaseCheckProcessor
                .DueInDiscover(
                    [(Book("D1"), "discover:18580606011"), (Book("B1"), "abook:9")],
                    Checks(), Now, NoOrder, Week)
                .ToList();

            Assert.Equal("discover:18580606011", targets.Single(t => t.Asin == "D1").SourceKey);
            Assert.Equal("abook:9", targets.Single(t => t.Asin == "B1").SourceKey);
        }

        [Fact]
        public void ABookReadyToSendIsServedBeforeOneThatOnlyNeedsChecking()
        {
            // Sending a resolved release takes seconds; a check takes about a minute. With
            // rank as the only order, 112 books with a fetchable release sat behind 4,500
            // unchecked ones - most of a day at the measured rate - and the queue managed
            // three grabs an hour against a backlog it could have sent at once.
            var checks = Checks(Check(
                "READY1", SuggestionReleaseStatus.Found, Now, ReleasePreparationState.Ready));

            var targets = SuggestionReleaseCheckProcessor
                .DueInDiscover(
                    [(Book("UNCHECKED1"), "abook:9"), (Book("READY1"), "abook:9")],
                    checks, Now, NoOrder, Week)
                .ToList();
            var ordered = SuggestionReleaseCheckProcessor.InGrabOrder([], targets, NoOrder, checks);

            Assert.Equal("READY1", ordered[0].Asin);
            Assert.False(ordered[0].NeedsCheck);
        }

        [Fact]
        public void AResolvedReleaseOutranksOneStillWaitingToResolve()
        {
            // "Needs no check" is true of every recently checked book, including the 2,491
            // sitting on "No index has this release yet" - they sorted to the front and
            // each spent a full resolve, while the books whose answer was already in hand
            // stayed buried behind them. Ready is the thing worth serving first.
            var checks = Checks(
                Check("FOUND1", SuggestionReleaseStatus.Found, Now, ReleasePreparationState.NotPrepared),
                Check("READY1", SuggestionReleaseStatus.Found, Now, ReleasePreparationState.Ready));

            var targets = SuggestionReleaseCheckProcessor
                .DueInDiscover(
                    [(Book("FOUND1"), "abook:9"), (Book("READY1"), "abook:9")],
                    checks, Now, NoOrder, Week)
                .ToList();
            var ordered = SuggestionReleaseCheckProcessor.InGrabOrder([], targets, NoOrder, checks);

            Assert.Equal("READY1", ordered[0].Asin);
            Assert.Equal("FOUND1", ordered[1].Asin);
        }

        [Fact]
        public void ABookWithNoAsinStillReachesTheQueue()
        {
            // Of the 868 books the Newly posted boards offered, 607 carried no ASIN -
            // "The Running Man [M4B]", "Tarzan and the Golden Lion [Read by David Stifel]".
            // Requiring one dropped them before anything looked at them, and nothing about
            // fetching a post needs Amazon to have an entry for it: the check searches on
            // the title and authors.
            var noAsin = new SuggestedBook(
                null, "The Running Man [M4B]", null, ["Stephen King"], [], null, null,
                "english", null, [], null, null, null, null,
                "https://abook.link/topic/12345", null, null, null, null, null);

            var targets = SuggestionReleaseCheckProcessor
                .DueInDiscover([(noAsin, "abook:9")], Checks(), Now, NoOrder, Week)
                .ToList();

            var target = Assert.Single(targets);
            Assert.Equal("abook:9", target.SourceKey);
            Assert.Equal("The Running Man [M4B]", target.Title);
            Assert.False(string.IsNullOrWhiteSpace(target.Asin));
        }

        [Fact]
        public void ABookWrittenOffBeforeItsOwnPostWasEverRead_IsAskedAgainOnce_AndCarriesThePostsAddress()
        {
            // Checked yesterday, found nowhere, and not due again for a week. But it was
            // listed from a post, and that post was never looked at.
            var listed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["OLD_VERDICT"] = "https://old.abook.link/book/index.php?topic=107230",
                ["NEW_VERDICT"] = "https://old.abook.link/book/index.php?topic=107231",
                ["FIRST_RULE"] = "https://old.abook.link/book/index.php?topic=107232",
                ["A_CHART_BOOK"] = "https://www.audible.com/pd/B000000001"
            };
            var checks = Checks(
                new SuggestionRelease
                {
                    Asin = "OLD_VERDICT",
                    Status = SuggestionReleaseStatus.NotFound,
                    Detail = "No confident match from Abook.link for \"a title\".",
                    CheckedAt = Now.AddDays(-1)
                },
                new SuggestionRelease
                {
                    Asin = "NEW_VERDICT",
                    Status = SuggestionReleaseStatus.NotFound,
                    Detail = "No confident match from Abook.link for \"a title\"." + SuggestionReleaseService.ListedPostTried + "it names another book.",
                    CheckedAt = Now.AddDays(-1)
                },
                new SuggestionRelease { Asin = "A_CHART_BOOK", Status = SuggestionReleaseStatus.NotFound, CheckedAt = Now.AddDays(-1) },
                // Turned away under the first, over-strict rule: asked again under this one.
                new SuggestionRelease
                {
                    Asin = "FIRST_RULE",
                    Status = SuggestionReleaseStatus.NotFound,
                    Detail = "No confident match from Abook.link for \"a title\". The post it was listed from was read first and could not be used.",
                    CheckedAt = Now.AddDays(-1)
                });

            var targets = SuggestionReleaseCheckProcessor.DueInDiscover(
                [
                    (Book("OLD_VERDICT"), "abook:9"), (Book("NEW_VERDICT"), "abook:9"),
                    (Book("A_CHART_BOOK"), "discover:1"), (Book("FIRST_RULE"), "abook:9")
                ],
                checks, Now, NoOrder, Week, listedAt: listed).ToList();

            Assert.Equal(["OLD_VERDICT", "FIRST_RULE"], targets.Select(target => target.Asin));
            Assert.All(targets, target => Assert.True(target.NeedsCheck));
            Assert.Equal("https://old.abook.link/book/index.php?topic=107230", targets[0].ListedAt);
        }

        [Fact]
        public void ABookWithNoIdentifierAtAllIsStillNamedByItsTitle()
        {
            // No ASIN, no ISBN, no link. It is still a book with a title and an author,
            // which is all the check searches on, so it is still worth asking about.
            var bare = new SuggestedBook(
                null, "Boston Jackie", null, ["Someone"], [], null, null,
                "english", null, [], null, null, null, null, null, null, null, null, null, null);

            var target = Assert.Single(SuggestionReleaseCheckProcessor
                .DueInDiscover([(bare, "abook:4")], Checks(), Now, NoOrder, Week));

            Assert.StartsWith("book:", target.Asin, StringComparison.Ordinal);
        }

        [Fact]
        public void AKeyIsStableAndAnAsinIsLeftAlone()
        {
            // Every row already stored answers to a bare ASIN, so a book that has one must
            // key to exactly that or every past check is orphaned.
            var withAsin = new SuggestedBook(
                "B0123456789", "Title", null, ["Author"], [], null, null, "english", null, [],
                null, null, null, null, "https://abook.link/topic/1", null, null, null, null, null);
            Assert.Equal("B0123456789", SuggestionKey.For(withAsin));

            var byLink = new SuggestedBook(
                null, "Title", null, ["Author"], [], null, null, "english", null, [],
                null, null, null, null, "https://abook.link/topic/1", null, null, null, null, null);
            Assert.Equal(SuggestionKey.For(byLink), SuggestionKey.For(byLink));
            Assert.StartsWith("link:", SuggestionKey.For(byLink), StringComparison.Ordinal);

            // Two different posts must not collide.
            var otherLink = byLink with { Link = "https://abook.link/topic/2" };
            Assert.NotEqual(SuggestionKey.For(byLink), SuggestionKey.For(otherLink));
        }

        [Fact]
        public void TheLibrarysOwnMissingBooksAreNotAFollowedList()
        {
            // They are checked first whatever the order says, so they carry no key - and
            // a key would be wrong: no list in the modal names them.
            var targets = SuggestionReleaseCheckProcessor
                .DueInLibrary([LibraryBook("wanted")], Checks(), Now, NoOrder, Week)
                .ToList();

            Assert.All(targets, target => Assert.Null(target.SourceKey));
        }

        [Fact]
        public void ABookOnTwoListsIsClaimedByTheOneTheGrabOrderPutsFirst()
        {
            // The rule the operator stated: grab it from the first section it appears in
            // the grab order. He Who Fights with Monsters is both a followed author's
            // book and a Science Fiction & Fantasy chart entry; the chart is ranked and
            // `authors` is not in the order at all, so the chart claims it.
            var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["discover:scifi"] = 0
            };

            var targets = SuggestionReleaseCheckProcessor.InGrabOrder(
                [],
                SuggestionReleaseCheckProcessor.Due(Snapshot([Book("HWFWM")], []), Checks(), Now, NoOrder, Week)
                    .Concat(SuggestionReleaseCheckProcessor.DueInDiscover([(Book("HWFWM"), "discover:scifi")], Checks(), Now, NoOrder, Week)),
                order);

            var claimed = Assert.Single(targets, target => target.Asin == "HWFWM");
            Assert.Equal("discover:scifi", claimed.SourceKey);
        }

        [Fact]
        public void RankingHappensBeforeDeduplicationNotAfter()
        {
            // Deduplicating an unsorted concatenation gives the book to whatever was
            // concatenated first, which is how the page came to show 6 of a list's 18.
            var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["abook:9"] = 0,
                ["discover:scifi"] = 1
            };

            var targets = SuggestionReleaseCheckProcessor.InGrabOrder(
                [],
                SuggestionReleaseCheckProcessor.DueInDiscover(
                    [(Book("SHARED"), "discover:scifi"), (Book("SHARED"), "abook:9")],
                    Checks(), Now, order, Week),
                order);

            Assert.Equal("abook:9", Assert.Single(targets).SourceKey);
        }

        [Fact]
        public void TheConfiguredOrderLeads_IncludingOverTheLibrary()
        {
            // This replaces "the library leads whatever the grab order says". That rule
            // applied the configured order only within the followed lists, so a section
            // ranked first waited behind every book the library wanted: measured
            // 2026-11-23, the queue was working "From your series" while 957 newly posted
            // books sat untouched behind seven thousand. The order in the settings is the
            // operator's whole statement of what matters, and a library book carries no
            // source key, so it ranks where "series" and "authors" sit - last.
            var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["discover:scifi"] = 0
            };

            var targets = SuggestionReleaseCheckProcessor.InGrabOrder(
                SuggestionReleaseCheckProcessor.DueInLibrary([LibraryBook("MINE")], Checks(), Now, NoOrder, Week),
                SuggestionReleaseCheckProcessor.DueInDiscover([(Book("THEIRS"), "discover:scifi")], Checks(), Now, NoOrder, Week),
                order);

            Assert.Equal("THEIRS", targets[0].Asin);
            Assert.Equal("discover:scifi", targets[0].SourceKey);
            Assert.Equal("MINE", targets[1].Asin);
        }

        [Fact]
        public void AReleaseAlreadyInHandStillLeadsWhateverListItCameFrom()
        {
            // Ranking must not undo the thing it sits beneath: sending a resolved release
            // costs seconds, asking about an unchecked one costs a request.
            var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["discover:scifi"] = 0
            };
            var checks = Checks(Check("MINE", SuggestionReleaseStatus.Found, Now));

            var targets = SuggestionReleaseCheckProcessor.InGrabOrder(
                SuggestionReleaseCheckProcessor.DueInLibrary([LibraryBook("MINE")], checks, Now, NoOrder, Week),
                SuggestionReleaseCheckProcessor.DueInDiscover([(Book("THEIRS"), "discover:scifi")], Checks(), Now, NoOrder, Week),
                order,
                checks);

            Assert.Equal("MINE", targets[0].Asin);
        }

        private static LibraryAudiobookListItem LibraryBook(
            string asin, bool wanted = true, bool unobtainable = false) => new()
            {
                Id = 1,
                Title = asin,
                Asin = asin,
                Authors = ["Author"],
                Wanted = wanted,
                Unobtainable = unobtainable
            };

        [Fact]
        public void TheListRankedFirstIsAskedAgainSoonest()
        {
            // What putting a list first is for. The window grows a step per place, so
            // the first list always has the shortest time to its next check.
            var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["discover:first"] = 0,
                ["discover:second"] = 1,
                ["abook:third"] = 2
            };

            var first = SuggestionReleaseCheckProcessor.RecheckWindow(
                "discover:first", SuggestionReleaseStatus.NotFound, order, Week);
            var second = SuggestionReleaseCheckProcessor.RecheckWindow(
                "discover:second", SuggestionReleaseStatus.NotFound, order, Week);
            var third = SuggestionReleaseCheckProcessor.RecheckWindow(
                "abook:third", SuggestionReleaseStatus.NotFound, order, Week);

            Assert.True(first < second);
            Assert.True(second < third);
            Assert.Equal(SuggestionReleaseCheckProcessor.RankedRecheckStep, first);
        }

        [Fact]
        public void AListTheGrabOrderDoesNotNameKeepsTheFullWindow()
        {
            // The library's own books, followed authors and series: nothing ranks them,
            // so nothing about them should get faster or slower.
            var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["discover:first"] = 0
            };

            Assert.Equal(Week, SuggestionReleaseCheckProcessor.RecheckWindow(
                null, SuggestionReleaseStatus.NotFound, order, Week));
            Assert.Equal(Week, SuggestionReleaseCheckProcessor.RecheckWindow(
                "authors", SuggestionReleaseStatus.NotFound, order, Week));
        }

        [Fact]
        public void RankNeverStretchesAWindowPastTheConfiguredOne()
        {
            // A list ranked twentieth would otherwise earn ten days against a seven-day
            // setting, which would be the order making things slower than asked for.
            var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["abook:last"] = 19
            };

            Assert.Equal(Week, SuggestionReleaseCheckProcessor.RecheckWindow(
                "abook:last", SuggestionReleaseStatus.NotFound, order, Week));
        }

        [Fact]
        public void RankDoesNotTouchAFoundOrUnknownAnswer()
        {
            // Neither is a question of priority: a found release is confirmed on its own
            // schedule, and an answer that learned nothing is retried quickly regardless.
            var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["discover:first"] = 0
            };

            Assert.Equal(
                SuggestionReleaseCheckProcessor.FoundRecheck,
                SuggestionReleaseCheckProcessor.RecheckWindow(
                    "discover:first", SuggestionReleaseStatus.Found, order, Week));
            Assert.Equal(
                SuggestionReleaseCheckProcessor.UnknownRecheck,
                SuggestionReleaseCheckProcessor.RecheckWindow(
                    "discover:first", SuggestionReleaseStatus.Unknown, order, Week));
        }

        [Fact]
        public void EveryOverdueBookCannotBeCheckedAtOnce()
        {
            // Ninety books reading "due now" claims a throughput nothing has. The
            // projection spreads them at the rate actually measured.
            var books = Enumerable.Range(0, 10)
                .Select(i => new UpcomingBook($"A{i}", $"Book {i}", "discover:first", Now.AddDays(-1), DateTime.MinValue))
                .ToList();
            var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["discover:first"] = 0 };

            var projected = SuggestionReleaseCheckProcessor.WithEta(books, order, Now, checksPerHour: 60);

            Assert.Equal(Now, projected[0].EtaAt);
            // One a minute at sixty an hour, so the tenth is nine minutes out, not now.
            Assert.Equal(Now.AddMinutes(9), projected[9].EtaAt);
            Assert.True(projected.Zip(projected.Skip(1)).All(pair => pair.First.EtaAt <= pair.Second.EtaAt));
        }

        [Fact]
        public void NothingIsProjectedBeforeItIsDue()
        {
            // Capacity going spare does not make a book eligible sooner.
            var books = new List<UpcomingBook>
            {
                new("SOON", "Soon", "discover:first", Now.AddHours(5), DateTime.MinValue),
                new("NOW", "Now", "discover:first", Now.AddMinutes(-1), DateTime.MinValue)
            };
            var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["discover:first"] = 0 };

            var projected = SuggestionReleaseCheckProcessor.WithEta(books, order, Now, checksPerHour: 60);

            Assert.Equal("NOW", projected[0].Asin);
            Assert.Equal(Now, projected[0].EtaAt);
            Assert.Equal("SOON", projected[1].Asin);
            Assert.Equal(Now.AddHours(5), projected[1].EtaAt);
        }

        [Fact]
        public void AmongBooksDueTogetherTheGrabOrderGoesFirst()
        {
            var books = new List<UpcomingBook>
            {
                new("B", "Second list", "discover:second", Now.AddDays(-1), DateTime.MinValue),
                new("A", "First list", "discover:first", Now.AddDays(-1), DateTime.MinValue)
            };
            var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["discover:first"] = 0,
                ["discover:second"] = 1
            };

            var projected = SuggestionReleaseCheckProcessor.WithEta(books, order, Now, checksPerHour: 60);

            Assert.Equal("A", projected[0].Asin);
            Assert.Equal("B", projected[1].Asin);
        }

        [Fact]
        public void AHighlyRankedListIsNotHeldBehindEveryBookAnotherListHasAlreadyFound()
        {
            // The ordering that mattered in practice. "Found but not yet resolved" was
            // true of 24,340 books here and "never checked" of the 697 newly posted ones,
            // so sendability alone put the whole of the first group ahead of the second -
            // about fifty days of it, at nineteen checks an hour - no matter that newly
            // posted was ranked first and series fourteenth.
            var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["abook:9"] = 0,
                ["series"] = 14,
            };
            var checks = Checks(
                Check("FOUND_SERIES", SuggestionReleaseStatus.Found, Now, ReleasePreparationState.NotPrepared));

            var targets = SuggestionReleaseCheckProcessor.InGrabOrder(
                [],
                SuggestionReleaseCheckProcessor
                    .DueInDiscover([(Book("FOUND_SERIES"), "series")], checks, Now, order, Week)
                    .Concat(SuggestionReleaseCheckProcessor
                        .DueInDiscover([(Book("NEVER_CHECKED"), "abook:9")], Checks(), Now, order, Week)),
                order,
                checks);

            Assert.Equal("NEVER_CHECKED", targets[0].Asin);
        }

        [Fact]
        public void AResolvedReleaseIsStillSentBeforeAnyRankedWork()
        {
            // The one tier that outranks the operator's ordering, because it costs no
            // request at all: the answer is already in hand and sending takes seconds.
            var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["abook:9"] = 0,
                ["series"] = 14,
            };
            var checks = Checks(
                Check("READY_SERIES", SuggestionReleaseStatus.Found, Now, ReleasePreparationState.Ready));

            var targets = SuggestionReleaseCheckProcessor.InGrabOrder(
                [],
                SuggestionReleaseCheckProcessor
                    .DueInDiscover([(Book("READY_SERIES"), "series")], checks, Now, order, Week)
                    .Concat(SuggestionReleaseCheckProcessor
                        .DueInDiscover([(Book("NEVER_CHECKED"), "abook:9")], Checks(), Now, order, Week)),
                order,
                checks);

            Assert.Equal("READY_SERIES", targets[0].Asin);
        }

        /// <summary>No list is ranked, so every one keeps the full recheck window.</summary>
        private static readonly IReadOnlyDictionary<string, int> NoOrder =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        private static SuggestedBook Book(string asin, SuggestedRelease? release = null) => new(
            asin, asin, null, ["Author"], [], null, null, "english", null, [], null, null, null, null, null, null,
            null, null, null, null, release);

        private static SuggestionSnapshot Snapshot(IReadOnlyList<SuggestedBook> authorBooks, IReadOnlyList<SuggestedBook> seriesBooks) => new(
            [new AuthorSuggestionGroup("Author", null, null, 3, false, authorBooks)],
            [new SeriesSuggestionGroup("Series", null, 1, false, seriesBooks)],
            [],
            new SuggestionCoverage(1, 1, 1, 1),
            []);

        private static IReadOnlyDictionary<string, SuggestionRelease> Checks(params SuggestionRelease[] checks) =>
            checks.ToDictionary(check => check.Asin, StringComparer.OrdinalIgnoreCase);

        private static SuggestionRelease Check(
            string asin,
            SuggestionReleaseStatus status,
            DateTime checkedAt,
            ReleasePreparationState preparation = ReleasePreparationState.Ready) =>
            new() { Asin = asin, Status = status, CheckedAt = checkedAt, Preparation = preparation };

        [Fact]
        public void SeriesGapsComeBeforeAuthorCatalogsAndEachBookOnlyOnce()
        {
            var due = SuggestionReleaseCheckProcessor.Due(Snapshot([Book("A1"), Book("A2")], [Book("A2"), Book("S1")]), Checks(), Now, NoOrder, Week);

            Assert.Equal(["A2", "S1", "A1"], due.Select(book => book.Asin));
        }

        [Fact]
        public void ABookNobodyHoldsWaitsUntilItsAnswerIsStale()
        {
            var due = SuggestionReleaseCheckProcessor.Due(
                Snapshot([Book("fresh-miss"), Book("stale-miss"), Book("fresh-hit"), Book("stale-hit")], []),
                Checks(
                    Check("fresh-miss", SuggestionReleaseStatus.NotFound, Now.AddDays(-6)),
                    Check("stale-miss", SuggestionReleaseStatus.NotFound, Now.AddDays(-8)),
                    Check("fresh-hit", SuggestionReleaseStatus.Found, Now.AddDays(-29)),
                    Check("stale-hit", SuggestionReleaseStatus.Found, Now.AddDays(-31))),
                Now,
                NoOrder,
                Week);

            // A fresh miss is left alone. Both hits are queued, stale or not: a found
            // release still being offered has not been grabbed, and grabbing it is the
            // second half of the job.
            Assert.Equal(["stale-miss", "fresh-hit", "stale-hit"], due.Select(book => book.Asin));
        }

        [Fact]
        public void OnlyABookNoIndexHoldsAtAllIsKeptOutOfTheQueue()
        {
            var due = SuggestionReleaseCheckProcessor.Due(
                Snapshot([Book("metered"), Book("unresolvable"), Book("ready")], []),
                Checks(
                    Check("metered", SuggestionReleaseStatus.Found, Now.AddDays(-1),
                        ReleasePreparationState.NeedsMeteredIndex),
                    Check("unresolvable", SuggestionReleaseStatus.Found, Now.AddDays(-1),
                        ReleasePreparationState.Unresolvable),
                    Check("ready", SuggestionReleaseStatus.Found, Now.AddDays(-1),
                        ReleasePreparationState.Ready)),
                Now,
                NoOrder,
                Week);

            // With the metered index off, asking again is not work this queue can do:
            // the runner would re-resolve, be told "not asked" and put the book back.
            Assert.Equal(["ready"], due.Select(book => book.Asin));
        }

        [Fact]
        public void ABookWaitingOnTheMeteredIndexIsQueuedOnceItMayBeAsked()
        {
            var due = SuggestionReleaseCheckProcessor.Due(
                Snapshot([Book("metered"), Book("unresolvable")], []),
                Checks(
                    Check("metered", SuggestionReleaseStatus.Found, Now.AddDays(-1),
                        ReleasePreparationState.NeedsMeteredIndex),
                    Check("unresolvable", SuggestionReleaseStatus.Found, Now.AddDays(-1),
                        ReleasePreparationState.Unresolvable)),
                Now,
                NoOrder,
                Week,
                mayUseMeteredIndex: true);

            // NeedsMeteredIndex means nobody looked, not that nothing holds it: Talus was
            // marked this way and was on NZBKing the whole time with every part present.
            // Unresolvable is the other thing, and no setting changes it.
            Assert.Equal(["metered"], due.Select(book => book.Asin));
        }

        [Fact]
        public void AFoundBookIsQueuedToBeGrabbedWithoutBeingAskedAboutAgain()
        {
            var due = SuggestionReleaseCheckProcessor.Due(
                Snapshot([Book("fresh-hit"), Book("stale-hit")], []),
                Checks(
                    Check("fresh-hit", SuggestionReleaseStatus.Found, Now.AddDays(-29)),
                    Check("stale-hit", SuggestionReleaseStatus.Found, Now.AddDays(-31))),
                Now,
                NoOrder,
                Week).ToList();

            // The verdict stands, so the indexers are not asked again - that would spend
            // six queries to learn what is already written down. The stale one is asked,
            // because thirty days on a post is long enough for it to have been pulled.
            Assert.False(due.Single(book => book.Asin == "fresh-hit").NeedsCheck);
            Assert.True(due.Single(book => book.Asin == "stale-hit").NeedsCheck);
        }

        /// <summary>
        /// An indexer outage is not evidence that nobody holds the book, so the answer is
        /// worth asking again in hours rather than the week a real miss waits.
        /// </summary>
        [Fact]
        public void ACheckThatLearnedNothingIsTriedAgainInHoursNotDays()
        {
            var due = SuggestionReleaseCheckProcessor.Due(
                Snapshot([Book("fresh-unknown"), Book("stale-unknown"), Book("fresh-miss")], []),
                Checks(
                    Check("fresh-unknown", SuggestionReleaseStatus.Unknown, Now.AddHours(-5)),
                    Check("stale-unknown", SuggestionReleaseStatus.Unknown, Now.AddHours(-7)),
                    Check("fresh-miss", SuggestionReleaseStatus.NotFound, Now.AddHours(-7))),
                Now,
                NoOrder,
                Week);

            Assert.Equal(["stale-unknown"], due.Select(book => book.Asin));
        }

        [Fact]
        public void ABookNothingIsStoredForIsCheckedAtOnce()
        {
            Assert.True(SuggestionReleaseCheckProcessor.IsDue("never-seen", null, Checks(), Now, NoOrder, Week));
        }

        /// <summary>
        /// The library's own missing books are checked too: their answer is what decides
        /// whether they stand in the Wanted list or in the collapsed group beneath it.
        /// </summary>
        [Fact]
        public void TheLibrarysMissingBooksAreCheckedAlongsideTheSuggestions()
        {
            var due = SuggestionReleaseCheckProcessor.DueInLibrary(
                [LibraryBook("wanted"), LibraryBook("hidden", wanted: false, unobtainable: true), LibraryBook("held", wanted: false)],
                Checks(),
                Now,
                NoOrder,
                Week);

            // The book that already has a file is not missing, so it is not asked about.
            Assert.Equal(["wanted", "hidden"], due.Select(target => target.Asin));
        }

        [Fact]
        public void ALibraryBookWithNoAsinCannotBeAskedAboutAndIsSkipped()
        {
            var nameless = LibraryBook("x");
            nameless.Asin = null;

            var due = SuggestionReleaseCheckProcessor.DueInLibrary([nameless], Checks(), Now, NoOrder, Week);

            Assert.Empty(due);
        }

        /// <summary>A book already hidden is asked about again on the configured cadence.</summary>
        [Fact]
        public void TheConfiguredCadenceDecidesWhenAHiddenBookIsTriedAgain()
        {
            var checks = Checks(Check("hidden", SuggestionReleaseStatus.NotFound, Now.AddDays(-10)));

            Assert.Empty(SuggestionReleaseCheckProcessor.DueInLibrary(
                [LibraryBook("hidden", wanted: false, unobtainable: true)], checks, Now, NoOrder, TimeSpan.FromDays(14)));
            Assert.Single(SuggestionReleaseCheckProcessor.DueInLibrary(
                [LibraryBook("hidden", wanted: false, unobtainable: true)], checks, Now, NoOrder, TimeSpan.FromDays(7)));
        }

        [Fact]
        public void AnAbsentOrAbsurdCadenceFallsBackToSomethingSane()
        {
            Assert.Equal(TimeSpan.FromDays(7), SuggestionReleaseCheckProcessor.NotFoundRecheckFrom(0));
            Assert.Equal(TimeSpan.FromDays(7), SuggestionReleaseCheckProcessor.NotFoundRecheckFrom(-3));
            Assert.Equal(TimeSpan.FromDays(14), SuggestionReleaseCheckProcessor.NotFoundRecheckFrom(14));
        }
    }
}
