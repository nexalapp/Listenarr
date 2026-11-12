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
        private static readonly DateTime NextRun = new(2026, 11, 11, 22, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void Project_SendsEveryFreeReleaseInTheComingRun()
        {
            var etas = AutoGrabEta.Project([Free("A"), Free("B"), Free("C")], NextRun, 0, 120);

            // Nothing rations a Newznab grab, so a staircase here would be invented.
            Assert.All(etas, eta => Assert.Equal(NextRun, eta));
        }

        [Fact]
        public void Project_SpreadsThanksOverTheHoursTheAllowanceTakesToComeBack()
        {
            var candidates = Enumerable.Range(0, 5).Select(i => Thanked($"T{i}")).ToList();

            var etas = AutoGrabEta.Project(candidates, NextRun, thanksLeftThisHour: 2, thanksPerHour: 2);

            Assert.Equal(NextRun, etas[0]);
            Assert.Equal(NextRun, etas[1]);
            Assert.Equal(NextRun.AddHours(1), etas[2]);
            Assert.Equal(NextRun.AddHours(1), etas[3]);
            Assert.Equal(NextRun.AddHours(2), etas[4]);
        }

        [Fact]
        public void Project_DoesNotLetAThankedBookJumpAFreeOne()
        {
            // The plan puts free releases first, so a thank-needing book behind a spent
            // allowance waits however many free ones are ahead of it.
            var etas = AutoGrabEta.Project(
                [Free("A"), Thanked("T0"), Thanked("T1")], NextRun, thanksLeftThisHour: 1, thanksPerHour: 1);

            Assert.Equal(NextRun, etas[0]);
            Assert.Equal(NextRun, etas[1]);
            Assert.Equal(NextRun.AddHours(1), etas[2]);
        }

        [Fact]
        public void Project_PromisesNothingWhenNoRunIsComing()
        {
            var etas = AutoGrabEta.Project([Free("A"), Thanked("T0")], nextRunAt: null, 10, 120);

            Assert.All(etas, Assert.Null);
        }

        [Fact]
        public void Project_PromisesNothingForAThankWhenTheAllowanceIsZero()
        {
            var etas = AutoGrabEta.Project([Free("A"), Thanked("T0")], NextRun, 0, thanksPerHour: 0);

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
