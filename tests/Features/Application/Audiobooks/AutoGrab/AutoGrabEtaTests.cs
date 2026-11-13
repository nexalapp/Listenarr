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

namespace Listenarr.Tests.Features.Application.Audiobooks.AutoGrab
{
    /// <summary>
    /// A position says what order books are sent in; it does not say when. These pin the
    /// projection that turns one into the other, against the only two things that pace a
    /// run - when the next one starts, and what is left of the thank allowance.
    /// </summary>
    [Trait("Name", "AutoGrabEtaTests")]
    [Trait("Category", "Application")]
    public sealed class AutoGrabEtaTests : BaseTests
    {
        private static readonly DateTime Now = new(2026, 11, 12, 21, 0, 0, DateTimeKind.Utc);
        private static readonly DateTime NextRun = new(2026, 11, 12, 22, 0, 0, DateTimeKind.Utc);

        private static IReadOnlyList<DateTime?> Project(
            IReadOnlyList<AutoGrabCandidate> candidates,
            DateTime? runningSince = null,
            DateTime? nextRunAt = null,
            int? grabsPerHour = 60,
            int thanksLeftThisHour = 1000,
            int thanksPerHour = 120) =>
            AutoGrabEta.Project(
                candidates, runningSince, nextRunAt ?? NextRun, Now,
                grabsPerHour, thanksLeftThisHour, thanksPerHour);

        [Fact]
        public void Project_SpacesBooksAtTheRateTheQueueIsActuallyGoing()
        {
            // Sixty an hour is one a minute. Nothing caps a run, which is exactly why an
            // earlier version put all three in the coming run and was wrong by weeks.
            var etas = Project([Free("A"), Free("B"), Free("C")], grabsPerHour: 60);

            Assert.Equal(NextRun, etas[0]);
            Assert.Equal(NextRun.AddMinutes(1), etas[1]);
            Assert.Equal(NextRun.AddMinutes(2), etas[2]);
        }

        [Fact]
        public void Project_StartsFromNowWhenARunIsAlreadyWalkingTheList()
        {
            // The run going now is the one that will reach them; pointing at the next
            // run puts every book a whole interval away while that run is mid-list.
            var etas = Project([Free("A"), Free("B")], runningSince: Now.AddMinutes(-10), grabsPerHour: 60);

            Assert.Equal(Now, etas[0]);
            Assert.Equal(Now.AddMinutes(1), etas[1]);
        }

        [Fact]
        public void Project_FallsBackToASlowPaceBeforeAnythingHasBeenSeenToLeave()
        {
            var etas = Project([Free("A"), Free("B")], grabsPerHour: null);

            var step = TimeSpan.FromHours(1) / AutoGrabEta.FallbackGrabsPerHour;
            Assert.Equal(NextRun, etas[0]);
            Assert.Equal(NextRun + step, etas[1]);
        }

        [Fact]
        public void Project_SpreadsThanksOverTheHoursTheAllowanceTakesToComeBack()
        {
            var candidates = Enumerable.Range(0, 5).Select(i => Thanked($"T{i}")).ToList();

            // A fast pace, so the allowance is the only thing holding them.
            var etas = Project(candidates, grabsPerHour: 3600, thanksLeftThisHour: 2, thanksPerHour: 2);

            Assert.Equal(NextRun, etas[0]);
            Assert.Equal(NextRun.AddSeconds(1), etas[1]);
            Assert.Equal(NextRun.AddHours(1), etas[2]);
            Assert.Equal(NextRun.AddHours(1), etas[3]);
            Assert.Equal(NextRun.AddHours(2), etas[4]);
        }

        [Fact]
        public void Project_MakesAThankedBookWaitOnWhicheverIsSlower()
        {
            // The allowance says the next hour; the pace says four hours from now, there
            // being four hundred books ahead of it at a hundred an hour. The pace wins.
            var candidates = Enumerable.Range(0, 400).Select(i => Free($"F{i}")).ToList();
            candidates.Add(Thanked("T0"));

            var etas = Project(candidates, grabsPerHour: 100, thanksLeftThisHour: 0, thanksPerHour: 120);

            Assert.Equal(NextRun.AddHours(4), etas[400]);
        }

        [Fact]
        public void Project_PromisesNothingWhenNoRunIsComing()
        {
            var etas = AutoGrabEta.Project(
                [Free("A"), Thanked("T0")], null, null, Now, 60, 10, 120);

            Assert.All(etas, Assert.Null);
        }

        [Fact]
        public void Project_PromisesNothingForAThankWhenTheAllowanceIsZero()
        {
            var etas = Project([Free("A"), Thanked("T0")], thanksLeftThisHour: 0, thanksPerHour: 0);

            // That queue is not moving at all; "in 4h" would say it was.
            Assert.Equal(NextRun, etas[0]);
            Assert.Null(etas[1]);
        }

        private static AutoGrabCandidate Free(string asin) =>
            Candidate(asin, "NZBgeek");

        private static AutoGrabCandidate Thanked(string asin) =>
            Candidate(asin, AutoGrabCandidate.AbookLinkIndexerName);

        private static AutoGrabCandidate Candidate(string asin, string indexer) =>
            new(asin,
                new SuggestedBook(
                    asin, asin, null, [], [], null, null, null, null, [],
                    null, null, null, null, null, null, null, null, null, null),
                AutoGrabSources.Authors,
                "From your authors",
                $"{asin}.m4b",
                indexer,
                1024);
    }
}
