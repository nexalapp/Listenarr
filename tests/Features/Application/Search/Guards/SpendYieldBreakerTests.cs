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
    /// That a spend which has stopped buying anything is paused.
    ///
    /// <para>
    /// The case behind it: 23,257 NZBKing tokens bought 527 books while a filter threw
    /// away every correct answer, and every one of those spends was inside its
    /// allowance. A budget says how fast; this says whether it is working.
    /// </para>
    /// </summary>
    [Trait("Name", "SpendYieldBreakerTests")]
    [Trait("Category", "Application")]
    public sealed class SpendYieldBreakerTests : BaseTests
    {
        private static readonly DateTime Start = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

        private static SpendYieldBreaker Breaker() => new(
            "Test tokens",
            new SpendYieldPolicy(
                Window: 40,
                MinimumSpends: 40,
                Floor: 0.25,
                ProbeSpends: 10,
                FirstRest: TimeSpan.FromHours(1),
                LongestRest: TimeSpan.FromHours(6)));

        [Fact]
        public void NothingIsConcludedFromAFewSpends()
        {
            // Thirty-nine misses in a row is still short of the evidence asked for. The
            // point of a window is that an unlucky dozen does not stop the queue.
            var breaker = Breaker();

            for (var spend = 0; spend < 39; spend++)
            {
                Assert.Null(breaker.Record(false, Start));
            }

            Assert.True(breaker.Check(Start).MaySpend);
        }

        [Fact]
        public void AHealthyRunIsNeverPaused()
        {
            // Six in ten, which is what this library actually measures.
            var breaker = Breaker();

            for (var spend = 0; spend < 400; spend++)
            {
                Assert.Null(breaker.Record(spend % 10 < 6, Start));
            }

            Assert.True(breaker.Check(Start).MaySpend);
        }

        [Fact]
        public void TheBrokenMatcherWouldHaveBeenStoppedAtFortyTokens()
        {
            // 2.3% is what the site-prefix bug yielded. It went on for 23,257 spends.
            var breaker = Breaker();
            SpendYieldTrip? trip = null;
            var spent = 0;

            while (trip is null && spent < 1000)
            {
                trip = breaker.Record(spent == 17, Start);
                spent++;
            }

            Assert.NotNull(trip);
            Assert.Equal(40, spent);
            Assert.Equal(1, trip.Bought);
            Assert.Equal(40, trip.Spent);
            Assert.Equal(Start.AddHours(1), trip.RestingUntil);

            var verdict = breaker.Check(Start.AddMinutes(10));
            Assert.False(verdict.MaySpend);
            Assert.Contains("only 1 of the last 40", verdict.Reason);
        }

        [Fact]
        public void AFallAfterAGoodStretchIsNoticedWithinAWindow()
        {
            // The window forgets. A thousand good spends last week do not buy a bad run
            // today the benefit of the doubt.
            var breaker = Breaker();
            for (var spend = 0; spend < 1000; spend++)
            {
                breaker.Record(true, Start);
            }

            var misses = 0;
            while (breaker.Record(false, Start) is null)
            {
                misses++;
            }

            // Thirty-one misses leave nine of forty, which is under a quarter.
            Assert.Equal(30, misses);
        }

        [Fact]
        public void AfterTheRestAFewAreTried_AndItCarriesOnIfTheyWork()
        {
            var breaker = Tripped(out var after);

            Assert.True(breaker.Check(after).MaySpend);
            Assert.Null(breaker.Record(true, after));
            Assert.Null(breaker.Record(false, after));
            Assert.Null(breaker.Record(true, after));
            Assert.Null(breaker.Record(true, after));

            // Three of the ten is the floor; with it met the pause is over and the
            // window starts again, so one more miss decides nothing.
            Assert.Null(breaker.Record(false, after));
            Assert.True(breaker.Check(after).MaySpend);
        }

        [Fact]
        public void AProbeThatCannotReachTheFloorStopsEarly_AndTheRestDoubles()
        {
            var breaker = Tripped(out var after);

            SpendYieldTrip? trip = null;
            var spent = 0;
            while (trip is null)
            {
                trip = breaker.Record(false, after);
                spent++;
            }

            // Eight misses leave two to come, and three were needed. The last two are
            // not spent confirming what is already settled.
            Assert.Equal(8, spent);
            Assert.Equal(after.AddHours(2), trip.RestingUntil);
            Assert.False(breaker.Check(after.AddMinutes(90)).MaySpend);
        }

        [Fact]
        public void TheRestStopsGrowingAtItsCeiling()
        {
            var breaker = Tripped(out var at);
            var rests = new List<TimeSpan>();

            for (var round = 0; round < 6; round++)
            {
                SpendYieldTrip? trip = null;
                while (trip is null)
                {
                    trip = breaker.Record(false, at);
                }

                rests.Add(trip.RestingUntil - at);
                at = trip.RestingUntil;
            }

            Assert.Equal(TimeSpan.FromHours(2), rests[0]);
            Assert.Equal(TimeSpan.FromHours(4), rests[1]);
            Assert.All(rests.Skip(2), rest => Assert.Equal(TimeSpan.FromHours(6), rest));
        }

        [Fact]
        public void SpendsAlreadyOnTheirWayWhenItPausedAreNotCounted()
        {
            var breaker = Tripped(out _);

            // Reported a moment after the pause began, by runners that were mid-request.
            Assert.Null(breaker.Record(false, Start.AddSeconds(2)));
            Assert.Null(breaker.Record(true, Start.AddSeconds(3)));

            Assert.Equal(Start.AddHours(1), breaker.Check(Start.AddSeconds(4)).RestingUntil);
        }

        [Fact]
        public void ResetForgetsThePause()
        {
            // For when a person has looked and switched it back on: it should not then
            // sit out a rest nobody can see.
            var breaker = Tripped(out _);

            breaker.Reset();

            Assert.True(breaker.Check(Start.AddMinutes(1)).MaySpend);
            for (var spend = 0; spend < 39; spend++)
            {
                Assert.Null(breaker.Record(false, Start.AddMinutes(1)));
            }
        }

        [Fact]
        public void TheTwoThatAreUsedAskForFortySpendsAndAQuarter()
        {
            Assert.Equal(40, new MeteredIndexYield().Policy.MinimumSpends);
            Assert.Equal(0.25, new MeteredIndexYield().Policy.Floor);
            Assert.Equal(40, new AbookThankYield().Policy.MinimumSpends);
            Assert.Equal(0.25, new AbookThankYield().Policy.Floor);
        }

        /// <summary>A breaker paused by forty misses, and the moment its rest runs out.</summary>
        private static SpendYieldBreaker Tripped(out DateTime after)
        {
            var breaker = Breaker();
            for (var spend = 0; spend < 40; spend++)
            {
                breaker.Record(false, Start);
            }

            after = Start.AddHours(1);
            return breaker;
        }
    }
}
