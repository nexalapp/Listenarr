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

        private static IReadOnlyList<DateTime?> Project(
            IReadOnlyList<AutoGrabCandidate> candidates,
            int? servedPerHour = 60,
            int thanksLeftThisHour = 1000,
            int thanksPerHour = 120) =>
            AutoGrabEta.Project(candidates, Now, servedPerHour, thanksLeftThisHour, thanksPerHour);

        [Fact]
        public void Project_SpacesBooksAtTheRateTheQueueIsActuallyGoing()
        {
            // Sixty an hour is one a minute, and the front of the queue waits one book's
            // worth for a runner to come free. Nothing caps the work, which is why an
            // earlier version put the whole free half of the queue in the coming hour
            // and was wrong by weeks.
            var etas = Project([Free("A"), Free("B"), Free("C")], servedPerHour: 60);

            Assert.Equal(Now.AddMinutes(1), etas[0]);
            Assert.Equal(Now.AddMinutes(2), etas[1]);
            Assert.Equal(Now.AddMinutes(3), etas[2]);
        }

        [Fact]
        public void Project_CountsTheRunnersOnlyOnce()
        {
            // The measured pace is books finished per hour, which already includes
            // however many runners there are. Dividing by them again would halve every
            // ETA on the page.
            var etas = Project([Free("A")], servedPerHour: 120);

            Assert.Equal(Now.AddSeconds(30), etas[0]);
        }

        [Fact]
        public void Project_FallsBackToASlowPaceBeforeAnythingHasBeenSeenToFinish()
        {
            var etas = Project([Free("A"), Free("B")], servedPerHour: null);

            var step = TimeSpan.FromHours(1) / AutoGrabEta.FallbackServedPerHour;
            Assert.Equal(Now + step, etas[0]);
            Assert.Equal(Now + step + step, etas[1]);
        }

        [Fact]
        public void Project_SpreadsThanksOverTheHoursTheAllowanceTakesToComeBack()
        {
            var candidates = Enumerable.Range(0, 5).Select(i => Thanked($"T{i}")).ToList();

            // A fast pace, so the allowance is the only thing holding them.
            var etas = Project(candidates, servedPerHour: 3600, thanksLeftThisHour: 2, thanksPerHour: 2);

            Assert.Equal(Now.AddSeconds(1), etas[0]);
            Assert.Equal(Now.AddSeconds(2), etas[1]);
            Assert.Equal(Now.AddHours(1), etas[2]);
            Assert.Equal(Now.AddHours(1), etas[3]);
            Assert.Equal(Now.AddHours(2), etas[4]);
        }

        [Fact]
        public void Project_MakesAThankedBookWaitOnWhicheverIsSlower()
        {
            // The allowance says the next hour; the pace says four hours, there being
            // four hundred books ahead of it at a hundred an hour. The pace wins.
            var candidates = Enumerable.Range(0, 400).Select(i => Free($"F{i}")).ToList();
            candidates.Add(Thanked("T0"));

            var etas = Project(candidates, servedPerHour: 100, thanksLeftThisHour: 0, thanksPerHour: 120);

            Assert.Equal(Now.AddHours(4).AddMinutes(0.6), etas[400]);
        }

        [Fact]
        public void Project_PromisesNothingForAThankWhenTheAllowanceIsZero()
        {
            var etas = Project([Free("A"), Thanked("T0")], thanksLeftThisHour: 0, thanksPerHour: 0);

            // That queue is not moving at all; "in 4h" would say it was.
            Assert.NotNull(etas[0]);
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
