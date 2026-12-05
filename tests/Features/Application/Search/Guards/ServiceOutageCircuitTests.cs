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
using Listenarr.Application.Search.Guards;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Application.Search.Guards
{
    /// <summary>
    /// That a service which has stopped answering is left alone.
    ///
    /// <para>
    /// The case behind it: NZBKing was taken offline by its owner on 2026-11-30 and
    /// answered everything with a 503 page. Nothing here was counting, and 24,303
    /// requests followed over five days.
    /// </para>
    /// </summary>
    [Trait("Name", "ServiceOutageCircuitTests")]
    [Trait("Category", "Application")]
    public sealed class ServiceOutageCircuitTests : BaseTests
    {
        private static readonly DateTime Start = new(2026, 11, 30, 15, 11, 0, DateTimeKind.Utc);

        private static ServiceOutageCircuit Circuit() => new(
            "NZBKing",
            failuresBeforeResting: 3,
            firstRest: TimeSpan.FromMinutes(15),
            longestRest: TimeSpan.FromHours(24),
            probeWindow: TimeSpan.FromMinutes(2));

        [Fact]
        public void OneFailureDoesNotStopTheAsking()
        {
            var circuit = Circuit();

            Assert.Equal(OutageTransition.None, circuit.RecordFailure(Start, "HTTP 503"));
            Assert.Equal(OutageTransition.None, circuit.RecordFailure(Start, "HTTP 503"));

            Assert.True(circuit.Check(Start).MayAsk);
        }

        [Fact]
        public void ThreeInARowRestIt_AndTheReasonSaysWhatHappenedAndWhenItIsTriedAgain()
        {
            var circuit = Circuit();
            circuit.RecordFailure(Start, "HTTP 503");
            circuit.RecordFailure(Start, "HTTP 503");

            Assert.Equal(OutageTransition.Opened, circuit.RecordFailure(Start, "HTTP 503"));

            var verdict = circuit.Check(Start.AddMinutes(5));
            Assert.False(verdict.MayAsk);
            Assert.Equal(Start.AddMinutes(15), verdict.RestingUntil);
            Assert.Contains("HTTP 503", verdict.Reason);
            Assert.Contains("30 Nov 15:11", verdict.Reason);
            Assert.True(circuit.IsResting(Start.AddMinutes(5)));
        }

        [Fact]
        public void AnAnswerBetweenFailuresStartsTheCountAgain()
        {
            // Three failures spread over a week of answers are not an outage.
            var circuit = Circuit();
            circuit.RecordFailure(Start, "HTTP 503");
            circuit.RecordFailure(Start, "HTTP 503");
            circuit.RecordAnswer();

            Assert.Equal(OutageTransition.None, circuit.RecordFailure(Start, "HTTP 503"));
            Assert.True(circuit.Check(Start).MayAsk);
        }

        [Fact]
        public void AfterTheRestExactlyOneCallerIsLetThrough()
        {
            // Four runners arrive together. One look is enough to learn whether it is
            // back, and four would be four requests at a site that may still be down.
            var circuit = Rested(out var after);

            Assert.True(circuit.Check(after).MayAsk);
            Assert.False(circuit.Check(after).MayAsk);
            Assert.False(circuit.Check(after.AddSeconds(30)).MayAsk);
        }

        [Fact]
        public void AProbeThatNeverReportsDoesNotShutItForGood()
        {
            // The caller let through may be cancelled before it has an answer. Another is
            // let through once its window has passed.
            var circuit = Rested(out var after);
            Assert.True(circuit.Check(after).MayAsk);

            Assert.True(circuit.Check(after.AddMinutes(3)).MayAsk);
        }

        [Fact]
        public void AFailedProbeDoublesTheRest_UpToADay()
        {
            var circuit = Rested(out var at);
            var rests = new List<TimeSpan>();

            for (var probe = 0; probe < 9; probe++)
            {
                Assert.True(circuit.Check(at).MayAsk);
                Assert.Equal(OutageTransition.StillOut, circuit.RecordFailure(at, "HTTP 503"));
                var until = circuit.Check(at).RestingUntil!.Value;
                rests.Add(until - at);
                at = until;
            }

            Assert.Equal(TimeSpan.FromMinutes(30), rests[0]);
            Assert.Equal(TimeSpan.FromHours(1), rests[1]);
            Assert.Equal(TimeSpan.FromHours(24), rests[^1]);
            Assert.All(rests, rest => Assert.True(rest <= TimeSpan.FromHours(24)));
        }

        [Fact]
        public void RequestsAlreadyOnTheirWayWhenTheRestBeganDoNotLengthenIt()
        {
            // Three runners were mid-request when the fourth's failure began the rest.
            // Their failures say nothing new, and counting them would have turned a
            // quarter of an hour into two hours before anything had been tried again.
            var circuit = Circuit();
            circuit.RecordFailure(Start, "HTTP 503");
            circuit.RecordFailure(Start, "HTTP 503");
            circuit.RecordFailure(Start, "HTTP 503");

            Assert.Equal(OutageTransition.None, circuit.RecordFailure(Start.AddSeconds(2), "HTTP 503"));
            Assert.Equal(OutageTransition.None, circuit.RecordFailure(Start.AddSeconds(3), "HTTP 503"));

            Assert.Equal(Start.AddMinutes(15), circuit.Check(Start.AddMinutes(1)).RestingUntil);
        }

        [Fact]
        public void AnAnswerEndsTheOutage_AndSaysSoOnce()
        {
            var circuit = Rested(out var after);
            Assert.True(circuit.Check(after).MayAsk);

            Assert.True(circuit.RecordAnswer());
            Assert.False(circuit.RecordAnswer());

            Assert.True(circuit.Check(after).MayAsk);
            Assert.True(circuit.Check(after).MayAsk);
            Assert.False(circuit.IsResting(after));
        }

        [Fact]
        public void NzbKingRestsAfterThreeAndForAQuarterOfAnHour()
        {
            var outage = new NzbKingOutage();
            outage.RecordFailure(Start, "HTTP 503");
            outage.RecordFailure(Start, "HTTP 503");
            outage.RecordFailure(Start, "HTTP 503");

            Assert.Equal(Start.AddMinutes(15), outage.Check(Start).RestingUntil);
        }

        /// <summary>A circuit whose first rest has just run out.</summary>
        private static ServiceOutageCircuit Rested(out DateTime after)
        {
            var circuit = Circuit();
            circuit.RecordFailure(Start, "HTTP 503");
            circuit.RecordFailure(Start, "HTTP 503");
            circuit.RecordFailure(Start, "HTTP 503");
            after = Start.AddMinutes(15);
            return circuit;
        }
    }
}
