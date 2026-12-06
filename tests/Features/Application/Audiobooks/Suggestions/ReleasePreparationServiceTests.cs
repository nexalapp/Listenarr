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
using System.Text.Json;
using Listenarr.Application.Audiobooks.Suggestions;
using Listenarr.Application.Search.AbookLink;
using Listenarr.Application.Search.Nzb;
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Application.Audiobooks.Suggestions
{
    /// <summary>
    /// Everything a download needs except the sending, done before anyone asks.
    ///
    /// <para>
    /// Two promises matter. Automatic work does not spend a metered allowance unless it
    /// has been allowed to, and a release it could not finish for that reason is marked
    /// as such rather than as "nothing holds this" — the difference decides whether a
    /// grab by hand is worth trying. And what is stored carries a fingerprint of the
    /// payload it came from, because posters replace releases in place.
    /// </para>
    /// </summary>
    [Trait("Name", "ReleasePreparationServiceTests")]
    [Trait("Category", "Application")]
    public sealed class ReleasePreparationServiceTests : BaseTests
    {
        private static readonly DateTime Now = new(2026, 10, 25, 12, 0, 0, DateTimeKind.Utc);

        private readonly Mock<ISuggestionReleaseRepository> _store = new();

        private readonly Mock<ILibraryListService> _library = new();
        private readonly Mock<IAbookGrabResolver> _grabs = new();
        private readonly Mock<IConfigurationService> _configuration = new();
        private readonly Mock<ISecretProtector> _secrets = new();
        private readonly ApplicationSettings _settings = new();
        private readonly Dictionary<string, SuggestionRelease> _releases = new(StringComparer.OrdinalIgnoreCase);

        private ReleasePreparationService BuildService()
        {
            _configuration.Setup(c => c.GetApplicationSettingsAsync()).ReturnsAsync(_settings);
            _secrets.Setup(s => s.Protect(It.IsAny<string>())).Returns<string>(value => $"enc:{value}");
            _secrets.Setup(s => s.Unprotect(It.IsAny<string>()))
                .Returns<string>(value => value.StartsWith("enc:", StringComparison.Ordinal) ? value[4..] : value);
            _library.Setup(l => l.GetAllAsync()).ReturnsAsync([]);
            _store.Setup(s => s.GetAllAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => _releases);
            _store.Setup(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string asin, CancellationToken _) =>
                    _releases.TryGetValue(asin, out var release) ? release : null);
            _store.Setup(s => s.SaveAsync(It.IsAny<SuggestionRelease>(), It.IsAny<CancellationToken>()))
                .Callback<SuggestionRelease, CancellationToken>((release, _) => _releases[release.Asin] = release)
                .Returns(Task.CompletedTask);

            return new ReleasePreparationService(
                _store.Object,
                _library.Object,
                _grabs.Object,
                _configuration.Object,
                _secrets.Object,
                new FixedClock(Now),
                NullLogger<ReleasePreparationService>.Instance);
        }

        [Fact]
        public async Task PrepareNext_TakesABookTheLibraryIsWaitingOnBeforeANewerCheck()
        {
            // Newest-first alone meant the Discover backlog - thousands of books nobody
            // has asked for - and the ones the library is waiting on were last in a queue
            // that moves at about fifty an hour. Preparation is what tells the backfill
            // which of those can be fetched at all, so until they are prepared it guesses.
            Found("B-discover", new IndexerSearchResult { Title = "Newly charted", NzbUrl = "https://geek/new.nzb", Source = "NZBgeek" });
            Found("B-wanted", new IndexerSearchResult { Title = "Been waiting", NzbUrl = "https://geek/old.nzb", Source = "NZBgeek" });
            _releases["B-discover"].CheckedAt = Now.AddMinutes(-1);
            _releases["B-wanted"].CheckedAt = Now.AddDays(-30);
            // Built first: BuildService registers a catch-all empty library that would
            // otherwise overwrite this.
            var service = BuildService();
            _library.Setup(l => l.GetAllAsync()).ReturnsAsync(
                [new LibraryAudiobookListItem { Id = 1, Asin = "B-wanted", Wanted = true }]);

            var prepared = await service.PrepareNextAsync();

            Assert.Contains("Been waiting", prepared);
            Assert.Equal(ReleasePreparationState.Ready, _releases["B-wanted"].Preparation);
            Assert.Equal(ReleasePreparationState.NotPrepared, _releases["B-discover"].Preparation);
        }

        [Fact]
        public async Task Prepare_OfANewznabHit_IsReadyWithoutOpeningAnything()
        {
            Found("B1", new IndexerSearchResult { Title = "A release", NzbUrl = "https://geek/x.nzb", Source = "NZBgeek" });

            var state = await BuildService().PrepareAsync("B1");

            Assert.Equal(ReleasePreparationState.Ready, state);
            Assert.Equal(new PreparedNzb("https://geek/x.nzb", null), Stored("B1"));
            // Nothing to thank and nothing to resolve: the indexer handed us the link.
            _grabs.Verify(g => g.ResolveAsync(It.IsAny<AbookTopicRef>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task Prepare_OfAPostThatGivesAPassword_KeepsItWithTheAddress()
        {
            // The send goes from the stored address and never opens the post again, and
            // the post is the only place the password is written. Kept apart from it,
            // 47 of one day's 115 downloads failed at the unpack.
            Found("B1", AbookResult(123463));
            Resolves(123463, "https://nzbindex/x.nzb", "NZBIndex", password: "s3cr&t");

            await BuildService().PrepareAsync("B1");

            Assert.Equal(new PreparedNzb("https://nzbindex/x.nzb", "s3cr&t"), Stored("B1"));
            Assert.True(Stored("B1").PasswordKnown);
        }

        [Fact]
        public async Task Prepare_OfAnAbookPost_ResolvesItAndRemembersThePayloadItCameFrom()
        {
            Found("B1", AbookResult(123463));
            Resolves(123463, "https://nzbking/nzb:abc", "NZBKing", search: "deadbeef");

            var state = await BuildService().PrepareAsync("B1");

            var release = _releases["B1"];
            Assert.Equal(ReleasePreparationState.Ready, state);
            Assert.Equal(new PreparedNzb("https://nzbking/nzb:abc", null), Stored("B1"));
            Assert.Equal("NZBKing", release.ResolvedVia);
            Assert.Equal(Now, release.PreparedAt);
            // The payload is fingerprinted, never stored: it is the gated value.
            Assert.NotNull(release.PayloadFingerprint);
            Assert.DoesNotContain("deadbeef", release.PayloadFingerprint!);
        }

        [Fact]
        public async Task Prepare_AReleaseFoundOnTheNewForumIsResolvedOnTheNewForum()
        {
            // The new forum renumbered every post: its 94704 is the old forum's 107230,
            // and the old forum's 94704 is some other book. The reference says which.
            Found("B1", AbookResult(94704, "new:94704"));
            _grabs
                .Setup(g => g.ResolveAsync(AbookTopicRef.New(94704), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AbookGrabResult(
                    94704, true, "Done", "Resolved via NZBIndex.", false,
                    new AbookPost { SearchString = "payload" }, null, "https://nzbindex/nzb:abc", null));

            var state = await BuildService().PrepareAsync("B1");

            Assert.Equal(ReleasePreparationState.Ready, state);
            _grabs.Verify(
                g => g.ResolveAsync(AbookTopicRef.Old(94704), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Fact]
        public async Task Prepare_PassesTheMeteredChoiceStraightThrough()
        {
            _settings.PrepareReleasesMayUseMeteredIndexes = true;
            Found("B1", AbookResult(1));
            Resolves(1, "https://nzbking/nzb:abc", "NZBKing");

            await BuildService().PrepareAsync("B1");

            _grabs.Verify(g => g.ResolveAsync(AbookTopicRef.Old(1), true, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public async Task Prepare_WithTheMeteredIndexNotAllowed_SaysSoRatherThanCallingItMissing()
        {
            Found("B1", AbookResult(1));
            NotResolved(1, NzbResolutionFailure.NotAsked,
                "Not asked: this index is metered and automatic work is not allowed to spend it.");

            var state = await BuildService().PrepareAsync("B1");

            // The difference decides whether grabbing it by hand is worth a try.
            Assert.Equal(ReleasePreparationState.NeedsMeteredIndex, state);
            _grabs.Verify(g => g.ResolveAsync(AbookTopicRef.Old(1), false, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Theory]
        [InlineData(NzbResolutionFailure.BudgetExhausted)]
        [InlineData(NzbResolutionFailure.Unavailable)]
        public async Task Prepare_WhenTheIndexCouldNotAnswerThisTime_StaysRetryable(
            NzbResolutionFailure failure)
        {
            // Unresolvable is terminal: nothing retries it and a found release is not
            // re-checked for thirty days. Writing it because the token budget was empty
            // for an hour, or the index was down for a minute, would permanently condemn
            // a book that is sitting right there - and with the metered index switched
            // on, an empty budget is the normal state, not a rare one.
            Found("B1", AbookResult(1));
            NotResolved(1, failure, "Not this time.");

            Assert.Equal(ReleasePreparationState.NotPrepared, await BuildService().PrepareAsync("B1"));
        }

        [Fact]
        public async Task Prepare_WhenNoIndexHoldsIt_IsUnresolvable()
        {
            Found("B1", AbookResult(1));
            NotResolved(1, NzbResolutionFailure.NotIndexed, "No index holds this release.");

            Assert.Equal(ReleasePreparationState.Unresolvable, await BuildService().PrepareAsync("B1"));
        }

        [Fact]
        public async Task Prepare_OfAReleaseWithNeitherLinkNorTopic_IsUnresolvable()
        {
            Found("B1", new IndexerSearchResult { Title = "Nothing to go on" });

            Assert.Equal(ReleasePreparationState.Unresolvable, await BuildService().PrepareAsync("B1"));
        }

        [Fact]
        public async Task PrepareNext_DoesNothingWhileTheFeatureIsOff()
        {
            _settings.PrepareReleasesEnabled = false;
            Found("B1", AbookResult(1));

            Assert.Null(await BuildService().PrepareNextAsync());
            _store.Verify(s => s.SaveAsync(It.IsAny<SuggestionRelease>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Fact]
        public async Task PrepareNext_TakesTheMostRecentlyCheckedOneThatIsWaiting()
        {
            Found("OLD", AbookResult(1), checkedAt: Now.AddDays(-2));
            Found("NEW", AbookResult(2), checkedAt: Now);
            Found("DONE", AbookResult(3), checkedAt: Now, prepared: ReleasePreparationState.Ready);
            Resolves(2, "https://nzbking/nzb:abc", "NZBKing");

            await BuildService().PrepareNextAsync();

            _grabs.Verify(g => g.ResolveAsync(AbookTopicRef.Old(2), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Once);
        }

        [Fact]
        public void Fingerprint_ChangesWhenThePosterReplacesTheRelease()
        {
            var before = ReleasePreparationService.Fingerprint(new AbookPost { SearchString = "aaaa" });
            var after = ReleasePreparationService.Fingerprint(new AbookPost { SearchString = "bbbb" });
            var password = ReleasePreparationService.Fingerprint(
                new AbookPost { SearchString = "aaaa", Password = "hunter2" });

            Assert.NotNull(before);
            Assert.NotEqual(before, after);
            // A changed password means a changed archive, which is a changed release.
            Assert.NotEqual(before, password);
            Assert.Null(ReleasePreparationService.Fingerprint(new AbookPost()));
        }

        private static IndexerSearchResult AbookResult(int topicId, string? reference = null) => new()
        {
            Title = $"Some release {topicId}",
            DownloadReference = reference ?? topicId.ToString(),
            NzbUrl = string.Empty,
            Source = "Abook.link"
        };

        private void Found(
            string asin,
            IndexerSearchResult result,
            DateTime? checkedAt = null,
            ReleasePreparationState prepared = ReleasePreparationState.NotPrepared) =>
            _releases[asin] = new SuggestionRelease
            {
                Asin = asin,
                Status = SuggestionReleaseStatus.Found,
                ReleaseTitle = result.Title,
                ProtectedResult = $"enc:{JsonSerializer.Serialize(result)}",
                CheckedAt = checkedAt ?? Now,
                Preparation = prepared
            };

        [Fact]
        public async Task Prepare_WhenTheMeteredIndexWasNotAsked_SaysSoRatherThanClaimingNobodyHasIt()
        {
            // "No index holds this release" is a claim about the world. "We did not ask"
            // is a claim about us, and only the second one is true here. Verified by hand
            // 2026-11-19: three releases reported the first way were sitting on NZBKing
            // under the very search string we hold.
            Found("B1", AbookResult(1));
            NotResolved(1, NzbResolutionFailure.NotAsked,
                "Not asked: this index is metered and automatic work is not allowed to spend it.");

            var state = await BuildService().PrepareAsync("B1");

            Assert.Equal(ReleasePreparationState.NeedsMeteredIndex, state);
            var saved = _releases["B1"];
            Assert.Contains("not asked", saved.PreparationDetail, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("No index holds this release", saved.PreparationDetail);
        }

        [Fact]
        public async Task Prepare_WhenTheThankAllowanceIsSpent_IsRetryableNotCondemned()
        {
            // The allowance refills on the hour, so a book it turned away has not been
            // asked for - it is emphatically not a book nobody holds. Measured on the live
            // instance 2026-11-17: 91 books in half an hour were written off permanently
            // reading "120 thanks in the last hour, which is the configured limit of 120",
            // and Unresolvable is terminal, so none of them would ever have been retried.
            Found("B1", AbookResult(1));
            _grabs
                .Setup(g => g.ResolveAsync(AbookTopicRef.Old(1), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AbookGrabResult(
                    1, false, AbookGrabStages.SayThanks,
                    "120 thanks in the last hour, which is the configured limit of 120.",
                    false, new AbookPost { SearchString = "payload" }, null, null, null));

            var state = await BuildService().PrepareAsync("B1");

            Assert.Equal(ReleasePreparationState.NotPrepared, state);
        }

        [Theory]
        [InlineData(NzbResolutionFailure.BudgetExhausted)]
        [InlineData(NzbResolutionFailure.Unavailable)]
        public async Task Prepare_WhenOnlyTheMeteredIndexGaveNoAnswer_WaitsOnThatIndex(
            NzbResolutionFailure failure)
        {
            // The free indexes answered and had nothing; the metered one was down or out
            // of allowance. That is a release waiting on one index, and asking the other
            // two again changes nothing. Left as NotPrepared it was offered straight
            // back to the queue: measured 2026-12-01, 1,559 releases resolved 129 times
            // each in a day, every pass reading the post and asking both free indexes.
            Found("B1", AbookResult(1));
            NotResolvedBy(1,
                NzbResolverResult.Failed("NZBIndex", NzbResolutionFailure.NotIndexed, "Nothing."),
                NzbResolverResult.Failed("Binsearch", NzbResolutionFailure.NotIndexed, "Nothing."),
                NzbResolverResult.Failed("NZBKing", failure, "NZBKing returned HTTP 503.") with { Metered = true });

            Assert.Equal(ReleasePreparationState.NeedsMeteredIndex, await BuildService().PrepareAsync("B1"));
        }

        [Fact]
        public async Task Prepare_WhenAFreeIndexGaveNoAnswerEither_IsAskedAgainRatherThanParked()
        {
            // Parked behind the metered index it would wait for that index alone, and the
            // free one that was down may have had the release all along.
            Found("B1", AbookResult(1));
            NotResolvedBy(1,
                NzbResolverResult.Failed("NZBIndex", NzbResolutionFailure.Unavailable, "Timed out."),
                NzbResolverResult.Failed("Binsearch", NzbResolutionFailure.NotIndexed, "Nothing."),
                NzbResolverResult.Failed("NZBKing", NzbResolutionFailure.Unavailable, "HTTP 503.") with { Metered = true });

            Assert.Equal(ReleasePreparationState.NotPrepared, await BuildService().PrepareAsync("B1"));
        }

        [Theory]
        [InlineData(NzbResolutionFailure.NotIndexed, false)]
        [InlineData(NzbResolutionFailure.NotAsked, true)]
        public async Task Prepare_OfAPostTooNewToBeIndexed_IsAskedAgainRatherThanGivenUpOn(
            NzbResolutionFailure metered, bool isMetered)
        {
            // A post is announced when the upload is made and indexed when it has been
            // crawled. Asked minutes after it went up, "nothing has this" is the expected
            // answer and not a verdict - yet it was written as one: Unresolvable when
            // every index answered, and parked behind the metered index when that was
            // not asked. Either way a book posted this morning was never asked about
            // again.
            Found("B1", AbookResult(1));
            NotResolvedBy(1,
                NzbResolverResult.Failed("NZBIndex", NzbResolutionFailure.NotIndexed, "Nothing."),
                NzbResolverResult.Failed("NZBKing", metered, "Nothing.") with { Metered = isMetered });

            var state = await BuildService().PrepareAsync("B1", postedAt: Now.AddHours(-2));

            Assert.Equal(ReleasePreparationState.NotPrepared, state);
            Assert.Contains("Not on an index yet", _releases["B1"].PreparationDetail);
            Assert.Contains("2 hours", _releases["B1"].PreparationDetail);
        }

        [Fact]
        public async Task Prepare_OfAnOldPostNothingHolds_IsStillUnresolvable()
        {
            // The allowance for a new post is for a new post. One that has been up for
            // weeks and is on no index is not on its way to one.
            Found("B1", AbookResult(1));
            NotResolved(1, NzbResolutionFailure.NotIndexed, "No index holds this release.");

            var state = await BuildService().PrepareAsync("B1", postedAt: Now.AddDays(-10));

            Assert.Equal(ReleasePreparationState.Unresolvable, state);
        }

        [Fact]
        public async Task Prepare_OfANewPostHeldBackForAThank_KeepsTheReasonItWasHeld()
        {
            // Being new does not make every failure "not indexed yet": this one never
            // reached an index, and saying it had would hide why it is waiting.
            Found("B1", AbookResult(1));
            _grabs
                .Setup(g => g.ResolveAsync(AbookTopicRef.Old(1), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AbookGrabResult(
                    1, false, AbookGrabStages.SayThanks, "The thank allowance is spent.",
                    false, null, null, null, null));

            var state = await BuildService().PrepareAsync("B1", postedAt: Now.AddHours(-2));

            Assert.Equal(ReleasePreparationState.NotPrepared, state);
            Assert.Equal("The thank allowance is spent.", _releases["B1"].PreparationDetail);
        }

        [Theory]
        [InlineData(AbookGrabStages.ReadTopic, "abook.link returned HTTP 404.")]
        [InlineData(AbookGrabStages.ReadTopic, "abook.link has not been answering since 5 Dec 10:08 UTC (HTTP 404), so it was not asked.")]
        [InlineData(AbookGrabStages.SignIn, "abook.link returned HTTP 404 for the login page.")]
        [InlineData(AbookGrabStages.NotConfigured, "No abook.link account is configured.")]
        public async Task Prepare_WhenThePostCouldNotBeOpened_IsAskedAgainRatherThanWrittenOff(
            string stage, string reason)
        {
            // Unresolvable is terminal and means nobody holds the release. A forum that
            // is down, or gone, or signed out has said nothing of the kind: the day
            // abook.link was replaced, this would have written off every release still
            // waiting its turn, one failed read each.
            Found("B1", AbookResult(1));
            _grabs
                .Setup(g => g.ResolveAsync(AbookTopicRef.Old(1), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AbookGrabResult(1, false, stage, reason, false, null, null, null, null));

            var state = await BuildService().PrepareAsync("B1");

            Assert.Equal(ReleasePreparationState.NotPrepared, state);
            Assert.Equal(reason, _releases["B1"].PreparationDetail);
        }

        [Fact]
        public async Task Prepare_WhenThePostIsOlderThanTheFreeIndexesKeep_WaitsOnTheMeteredIndex()
        {
            // Not thanked and nobody asked, because the free indexes have dropped it and
            // the metered one is not being asked. That is a release waiting on one
            // index: not written off, and not "posted two hours ago, ask again in an
            // hour" either, whatever the board says about when it was last touched.
            Found("B1", AbookResult(1));
            _grabs
                .Setup(g => g.ResolveAsync(AbookTopicRef.Old(1), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AbookGrabResult(
                    1, false, AbookGrabStages.TooOld, "This was put up 1,739 days ago.", false, new AbookPost(),
                    new NzbResolution(false, null, null,
                    [
                        NzbResolverResult.Failed("NZBIndex", NzbResolutionFailure.NotIndexed, "Not asked: keeps 1,000."),
                        NzbResolverResult.Failed("Binsearch", NzbResolutionFailure.NotIndexed, "Not asked: keeps 700."),
                        NzbResolverResult.Failed("NZBKing", NzbResolutionFailure.NotAsked, "Not asked: metered.")
                            with { Metered = true }
                    ]),
                    null, null));

            var state = await BuildService().PrepareAsync("B1", postedAt: Now.AddHours(-2));

            Assert.Equal(ReleasePreparationState.NeedsMeteredIndex, state);
            Assert.Equal("This was put up 1,739 days ago.", _releases["B1"].PreparationDetail);
        }

        [Theory]
        [InlineData("Classify")]
        [InlineData("Read payload")]
        public async Task Prepare_WhenThePostWasOpenedAndHoldsNothingToFetch_IsStillUnresolvable(string stage)
        {
            // The other side of that line: the post was read, and it is the post that
            // has nothing in it. Asking again would read the same page.
            Found("B1", AbookResult(1));
            _grabs
                .Setup(g => g.ResolveAsync(AbookTopicRef.Old(1), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AbookGrabResult(
                    1, false, stage, "Nothing to fetch in this post.", true, new AbookPost(), null, null, null));

            var state = await BuildService().PrepareAsync("B1");

            Assert.Equal(ReleasePreparationState.Unresolvable, state);
        }

        private void NotResolvedBy(int topicId, params NzbResolverResult[] attempts) =>
            _grabs
                .Setup(g => g.ResolveAsync(AbookTopicRef.Old(topicId), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AbookGrabResult(
                    topicId, false, AbookGrabStages.ResolveNzb, "Not resolved.", true,
                    new AbookPost { SearchString = "payload" },
                    new NzbResolution(false, null, null, attempts),
                    null,
                    null));

        private void Resolves(
            int topicId, string nzbUrl, string via, string search = "payload", string? password = null) =>
            _grabs
                .Setup(g => g.ResolveAsync(AbookTopicRef.Old(topicId), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AbookGrabResult(
                    topicId, true, "Done", $"Resolved via {via}.", true,
                    new AbookPost { SearchString = search, Password = password },
                    new NzbResolution(true, nzbUrl, via, []),
                    nzbUrl,
                    password));

        /// <summary>What was left for the send, read back out of its protected form.</summary>
        private PreparedNzb Stored(string key) =>
            PreparedNzb.Unpack(_releases[key].ProtectedNzbUrl!["enc:".Length..]);

        private void NotResolved(int topicId, NzbResolutionFailure failure, string detail) =>
            _grabs
                .Setup(g => g.ResolveAsync(AbookTopicRef.Old(topicId), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AbookGrabResult(
                    topicId, false, "Resolve NZB", detail, true,
                    new AbookPost { SearchString = "payload" },
                    new NzbResolution(false, null, null,
                        [NzbResolverResult.Failed("NZBKing", failure, detail)]),
                    null,
                    null));

        private sealed class FixedClock(DateTime utcNow) : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => new(utcNow, TimeSpan.Zero);
        }
    }
}
