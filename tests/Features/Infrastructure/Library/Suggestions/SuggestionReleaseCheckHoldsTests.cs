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
using Listenarr.Infrastructure.Library.Suggestions.Workers;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Infrastructure.Library.Suggestions
{
    /// <summary>
    /// That a release which cannot be finished right now is left alone until it can.
    ///
    /// <para>
    /// A found release with no NZB used to be due the moment it was put down, whatever
    /// had stopped it. Measured 2026-12-01 on the live instance: 200,784 resolves in a
    /// day over 1,559 releases - 129 passes each, every one reading the forum post and
    /// asking two free indexes before being turned away at the same empty budget. These
    /// hold the three things that now keep a book out of the list: it was tried too
    /// recently, the index it waits on is not usable, or it needs a thank nobody may
    /// press.
    /// </para>
    /// </summary>
    [Trait("Name", "SuggestionReleaseCheckHoldsTests")]
    [Trait("Category", "Suggestions")]
    public sealed class SuggestionReleaseCheckHoldsTests : BaseTests
    {
        private static readonly DateTime Now = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void AReleaseNeverTriedIsTakenStraightAway()
        {
            Assert.True(NeedsGrab(Unresolved(triedAt: null)));
        }

        [Theory]
        [InlineData(1, false)]
        [InlineData(5, false)]
        [InlineData(6, true)]
        [InlineData(30, true)]
        public void AReleaseThatCouldNotBeResolvedWaitsBeforeItIsOfferedAgain(int hoursSinceTried, bool offered)
        {
            Assert.Equal(offered, NeedsGrab(Unresolved(triedAt: Now.AddHours(-hoursSinceTried))));
        }

        [Theory]
        [InlineData(30, false)]
        [InlineData(61, true)]
        public void APostThatOnlyJustWentUpIsAskedAboutAgainWithinTheHour(int minutesSinceTried, bool offered)
        {
            // The likeliest reason nothing holds a post made this morning is that the
            // indexes have not crawled it yet, which is over in hours.
            var check = Unresolved(triedAt: Now.AddMinutes(-minutesSinceTried));

            Assert.Equal(offered, NeedsGrab(check, postedAt: Now.AddHours(-5)));
        }

        [Fact]
        public void AnOldPostDoesNotGetTheShortWait()
        {
            var check = Unresolved(triedAt: Now.AddMinutes(-61));

            Assert.False(NeedsGrab(check, postedAt: Now.AddDays(-40)));
        }

        [Fact]
        public void AResolvedReleaseIsNeverHeld()
        {
            // Sending it costs seconds and no request, whenever it was resolved and
            // whatever else is shut.
            var check = Unresolved(triedAt: Now.AddMinutes(-1));
            check.Preparation = ReleasePreparationState.Ready;

            Assert.True(NeedsGrab(check, mayUseMeteredIndex: false, thanksOpen: false));
        }

        [Theory]
        [InlineData("NZBKing", false, false)]
        [InlineData("NZBKing", true, true)]
        [InlineData("NZBIndex", false, true)]
        [InlineData("NZBgeek (Prowlarr)", false, true)]
        [InlineData(null, false, true)]
        public void AReleaseTheMeteredIndexResolvedIsOnlySentWhileThatIndexIsUsable(
            string? resolvedVia, bool meteredUsable, bool offered)
        {
            // Its NZB is fetched from NZBKing, so sending it is a request to NZBKing.
            // With the site offline 3,459 of these went on being tried, and each try of
            // one from Discover added the book to the library first and left it there
            // with no file. Releases resolved anywhere else are untouched by any of it.
            var check = Unresolved(triedAt: Now.AddDays(-9));
            check.Preparation = ReleasePreparationState.Ready;
            check.ResolvedVia = resolvedVia;

            Assert.Equal(offered, NeedsGrab(check, mayUseMeteredIndex: meteredUsable));
        }

        [Theory]
        [InlineData(false, 30, false)]
        [InlineData(true, 1, false)]
        [InlineData(true, 7, true)]
        public void AReleaseWaitingOnTheMeteredIndexWaitsForItToBeUsableAndRested(
            bool meteredUsable, int hoursSinceTried, bool offered)
        {
            // Usable means switched on and answering. During an outage these stay out of
            // the list altogether, where before they were taken, turned away and put back.
            var check = Unresolved(triedAt: Now.AddHours(-hoursSinceTried));
            check.Preparation = ReleasePreparationState.NeedsMeteredIndex;

            Assert.Equal(offered, NeedsGrab(check, mayUseMeteredIndex: meteredUsable));
        }

        [Fact]
        public void AForumPostNeverReadIsHeldWhileNoThankCanBePressed()
        {
            var unread = Unresolved(triedAt: null);
            unread.IndexerName = AutoGrabCandidate.AbookLinkIndexerName;

            Assert.False(NeedsGrab(unread, thanksOpen: false));
            Assert.True(NeedsGrab(unread, thanksOpen: true));
        }

        [Fact]
        public void AForumPostAlreadyReadIsNotHeldForAThank()
        {
            // Its payload was revealed the first time, so resolving it again presses
            // nothing. Holding it would strand exactly the books that cost least.
            var read = Unresolved(triedAt: null);
            read.IndexerName = AutoGrabCandidate.AbookLinkIndexerName;
            read.PayloadFingerprint = "513ECF90A4B5D37A4C135AD19CD20E87";

            Assert.True(NeedsGrab(read, thanksOpen: false));
        }

        [Fact]
        public void AReleaseFromAnIndexerThatNeedsNoThankIsNotHeldForOne()
        {
            var newznab = Unresolved(triedAt: null);
            newznab.IndexerName = "NZBgeek (Prowlarr)";

            Assert.True(NeedsGrab(newznab, thanksOpen: false));
        }

        [Fact]
        public void AReleaseNothingHoldsIsNeverOffered()
        {
            var check = Unresolved(triedAt: Now.AddDays(-90));
            check.Preparation = ReleasePreparationState.Unresolvable;

            Assert.False(NeedsGrab(check, mayUseMeteredIndex: true));
        }

        private static bool NeedsGrab(
            SuggestionRelease check,
            bool mayUseMeteredIndex = true,
            bool thanksOpen = true,
            DateTime? postedAt = null) =>
            SuggestionReleaseCheckProcessor.NeedsGrab(
                check.Asin,
                new Dictionary<string, SuggestionRelease>(StringComparer.OrdinalIgnoreCase) { [check.Asin] = check },
                mayUseMeteredIndex,
                Now,
                thanksOpen,
                postedAt);

        private static SuggestionRelease Unresolved(DateTime? triedAt) => new()
        {
            Asin = "B0HELD",
            Status = SuggestionReleaseStatus.Found,
            CheckedAt = Now.AddDays(-1),
            Preparation = ReleasePreparationState.NotPrepared,
            PreparedAt = triedAt
        };
    }
}
