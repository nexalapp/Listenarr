/*
 * Listenarr - Audiobook Management System
 * Copyright (C) 2024-2025 Robbie Davis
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
using Listenarr.Application.Search.Nzb;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Application.Audiobooks.Suggestions
{
    /// <summary>
    /// What an attempt is turned into, and what a new row may replace. The record is
    /// only worth keeping if "never asked" and "asked, and it has nothing" cannot be
    /// mistaken for each other.
    /// </summary>
    [Trait("Name", "ReleaseIndexLedgerTests")]
    [Trait("Category", "Application")]
    public sealed class ReleaseIndexLedgerTests : BaseTests
    {
        private static readonly DateTime Now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void EachIndexTheChainReached_GetsWhatItSaid()
        {
            var rows = ReleaseIndexLedger.FromResolution("B1", "fp", [
                NzbResolverResult.Failed("NZBIndex", NzbResolutionFailure.NotIndexed, "No articles match this search string."),
                NzbResolverResult.Failed("Binsearch", NzbResolutionFailure.OnlyIncomplete, "Found 2 match(es), all missing parts."),
                NzbResolverResult.Failed("Elsewhere", NzbResolutionFailure.Unavailable, "HTTP 503."),
                NzbResolverResult.Found("NZBKing", "https://king/x.nzb", [])
            ], Now);

            Assert.Equal(
                [
                    ("NZBIndex", ReleaseIndexAnswers.NotHeld, 1),
                    ("Binsearch", ReleaseIndexAnswers.Incomplete, 1),
                    ("Elsewhere", ReleaseIndexAnswers.Unreachable, 1),
                    ("NZBKing", ReleaseIndexAnswers.Held, 1)
                ],
                rows.Select(row => (row.IndexName, row.Answer, row.Asks)));
            Assert.All(rows, row =>
            {
                Assert.Equal(ReleaseIndexAskKinds.Resolve, row.Kind);
                Assert.Equal("fp", row.Subject);
                Assert.Equal(Now, row.RecordedAt);
            });
        }

        [Fact]
        public void AnIndexRuledOutByItsRetention_IsNotRecordedAsHavingBeenAsked()
        {
            // Both report "not indexed". Only one of them was a request.
            var rows = ReleaseIndexLedger.FromResolution("B1", "fp", [
                NzbResolverResult.Failed("Binsearch", NzbResolutionFailure.NotIndexed,
                    "Not asked: this was put up 900 days ago, and Binsearch keeps 700.") with { Asked = false },
                NzbResolverResult.Failed("NZBIndex", NzbResolutionFailure.NotIndexed, "No articles match this search string.")
            ], Now);

            Assert.Equal(ReleaseIndexAnswers.PastRetention, rows[0].Answer);
            Assert.Equal(0, rows[0].Asks);
            Assert.Equal(ReleaseIndexAnswers.NotHeld, rows[1].Answer);
            Assert.Equal(1, rows[1].Asks);
        }

        [Theory]
        [InlineData(NzbResolutionFailure.NotAsked)]
        [InlineData(NzbResolutionFailure.BudgetExhausted)]
        public void AMeteredIndexThatWasPassedOver_IsNotAsked(NzbResolutionFailure failure)
        {
            var rows = ReleaseIndexLedger.FromResolution("B1", "fp", [
                NzbResolverResult.Failed("NZBKing", failure, "Not asked: this index is metered.") with { Asked = false }
            ], Now);

            var row = Assert.Single(rows);
            Assert.Equal(ReleaseIndexAnswers.NotAsked, row.Answer);
            Assert.False(ReleaseIndexAnswers.IsAnswer(row.Answer));
            Assert.Equal(0, row.Asks);
        }

        [Fact]
        public void APostWithNothingToAskAbout_NamesNoIndex()
        {
            var rows = ReleaseIndexLedger.FromResolution("B1", null, [
                NzbResolverResult.Failed("(none)", NzbResolutionFailure.NothingToResolve, "The post did not yield a search string.")
            ], Now);

            Assert.Empty(rows);
        }

        [Fact]
        public void AReleaseGivenUpOn_SaysSomethingOfEveryIndex()
        {
            var reached = ReleaseIndexLedger.FromResolution("B1", "fp", [
                NzbResolverResult.Failed("NZBIndex", NzbResolutionFailure.NotIndexed, "Nothing.")
            ], Now);

            var filled = ReleaseIndexLedger.Unasked(
                "B1", "fp", ["NZBIndex", "Binsearch", "NZBKing"], reached, "The post would not open.", Now);

            Assert.Equal(["Binsearch", "NZBKing"], filled.Select(row => row.IndexName));
            Assert.All(filled, row =>
            {
                Assert.Equal(ReleaseIndexAnswers.NotAsked, row.Answer);
                Assert.Equal("The post would not open.", row.Detail);
                Assert.Equal(0, row.Asks);
            });
        }

        [Fact]
        public void ACheck_RecordsWhoHadItWhoDidNotAndWhoFailed()
        {
            // Asked in order; the second had it, so the fourth was never reached.
            var rows = ReleaseIndexLedger.FromSearch(
                "B1",
                asked: ["Abook.link", "NZBgeek (Prowlarr)", "NzbPlanet (Prowlarr)"],
                answered: ["Abook.link", "NZBgeek (Prowlarr)"],
                heldBy: "NZBgeek (Prowlarr)",
                query: "Drive James S. A. Corey",
                Now);

            Assert.Equal(
                [
                    ("Abook.link", ReleaseIndexAnswers.NotHeld),
                    ("NZBgeek (Prowlarr)", ReleaseIndexAnswers.Held),
                    ("NzbPlanet (Prowlarr)", ReleaseIndexAnswers.Unreachable)
                ],
                rows.Select(row => (row.IndexName, row.Answer)));
            Assert.All(rows, row => Assert.Equal(ReleaseIndexAskKinds.Search, row.Kind));
            Assert.Contains("Drive James S. A. Corey", rows[0].Detail);
        }

        [Fact]
        public void AnAnswer_IsNotErasedByAPassThatWasNotAllowedToAsk()
        {
            // The token that bought "NZBKing does not hold this" was spent. The next
            // automatic pass may not ask NZBKing at all, and must not unlearn it.
            var held = Row(ReleaseIndexAnswers.NotHeld, "fp", asks: 1);

            var changed = ReleaseIndexLedger.Merge(held, Row(ReleaseIndexAnswers.NotAsked, "fp", asks: 0));

            Assert.False(changed);
            Assert.Equal(ReleaseIndexAnswers.NotHeld, held.Answer);
            Assert.Equal(1, held.Asks);
        }

        [Fact]
        public void AnAnswer_GivesWayWhenThePostIsPutUpAgain()
        {
            var held = Row(ReleaseIndexAnswers.NotHeld, "old-payload", asks: 1);

            ReleaseIndexLedger.Merge(held, Row(ReleaseIndexAnswers.NotAsked, "new-payload", asks: 0));

            Assert.Equal(ReleaseIndexAnswers.NotAsked, held.Answer);
            Assert.Equal("new-payload", held.Subject);
        }

        [Fact]
        public void AnIndexThatDidNotAnswerThisTime_KeepsWhatItSaidBefore_AndTheRequestIsCounted()
        {
            var held = Row(ReleaseIndexAnswers.Held, "fp", asks: 1);

            ReleaseIndexLedger.Merge(held, Row(ReleaseIndexAnswers.Unreachable, "fp", asks: 1));

            Assert.Equal(ReleaseIndexAnswers.Held, held.Answer);
            Assert.Equal(2, held.Asks);
        }

        [Fact]
        public void SomethingLearned_ReplacesWhatWasThere()
        {
            var held = Row(ReleaseIndexAnswers.NotAsked, "fp", asks: 0);
            var later = Row(ReleaseIndexAnswers.Held, "fp", asks: 1);
            later.RecordedAt = Now.AddHours(1);

            ReleaseIndexLedger.Merge(held, later);

            Assert.Equal(ReleaseIndexAnswers.Held, held.Answer);
            Assert.Equal(1, held.Asks);
            Assert.Equal(Now.AddHours(1), held.RecordedAt);
        }

        [Fact]
        public void WhenItWasLastAsked_IsKeptApartFromWhenItLastAnswered()
        {
            // Held at noon. Asked again an hour later and no answer came: what it said
            // stands with its own time, and the hour of the request that failed is kept too.
            var held = Row(ReleaseIndexAnswers.Held, "fp", asks: 1);
            held.LastAskedAt = Now;
            var failed = Row(ReleaseIndexAnswers.Unreachable, "fp", asks: 1);
            failed.RecordedAt = Now.AddHours(1);

            ReleaseIndexLedger.Merge(held, failed);

            Assert.Equal(Now, held.RecordedAt);
            Assert.Equal(Now.AddHours(1), held.LastAskedAt);

            // A pass that was not allowed to ask changes neither.
            var passedOver = Row(ReleaseIndexAnswers.NotAsked, "fp", asks: 0);
            passedOver.RecordedAt = Now.AddHours(2);
            ReleaseIndexLedger.Merge(held, passedOver);
            Assert.Equal(Now.AddHours(1), held.LastAskedAt);

            // And a fresh answer moves both.
            var answered = Row(ReleaseIndexAnswers.NotHeld, "fp", asks: 1);
            answered.RecordedAt = Now.AddHours(3);
            ReleaseIndexLedger.Merge(held, answered);
            Assert.Equal(Now.AddHours(3), held.RecordedAt);
            Assert.Equal(Now.AddHours(3), held.LastAskedAt);
            Assert.Equal(3, held.Asks);
        }

        [Fact]
        public void AnIndexThatWasNeverSentARequest_HasNoTimeOfAsking()
        {
            var rows = ReleaseIndexLedger.FromResolution(
                "B1",
                "fp",
                [
                    NzbResolverResult.Failed("NZBIndex", NzbResolutionFailure.NotIndexed, "Nothing."),
                    NzbResolverResult.Failed("Binsearch", NzbResolutionFailure.NotIndexed, "Not asked: too old.") with { Asked = false },
                    NzbResolverResult.Failed("NZBKing", NzbResolutionFailure.NotAsked, "Switched off.") with { Asked = false }
                ],
                Now);

            Assert.Equal(
                [("NZBIndex", (DateTime?)Now), ("Binsearch", null), ("NZBKing", null)],
                rows.Select(row => (row.IndexName, row.LastAskedAt)));
        }

        private static ReleaseIndexAsk Row(string answer, string? subject, int asks) => new()
        {
            ReleaseKey = "B1",
            Kind = ReleaseIndexAskKinds.Resolve,
            IndexName = "NZBKing",
            Answer = answer,
            Subject = subject,
            RecordedAt = Now,
            Asks = asks
        };
    }
}
