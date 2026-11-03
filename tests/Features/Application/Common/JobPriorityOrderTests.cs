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
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Application.Common
{
    /// <summary>
    /// The order a contended place is offered in, once it is a setting rather than two
    /// buckets fixed in the build.
    ///
    /// <para>
    /// The property that matters is that a stored order is advice about the jobs it
    /// names, not a complete list: a job renamed, added or removed between builds must
    /// not make the stored order wrong, or every release would need a data repair.
    /// </para>
    /// </summary>
    [Trait("Name", "JobPriorityOrderTests")]
    [Trait("Category", "Application")]
    public sealed class JobPriorityOrderTests : BaseTests
    {
        [Fact]
        public void WithNothingStoredTheBuildsOwnOrderStands()
        {
            var order = JobPriorityOrder.Resolve(null);

            Assert.Equal(JobPriorityOrder.Default, order);
            Assert.True(
                JobPriorityOrder.RankOf("AutoGrabBackgroundService", null)
                < JobPriorityOrder.RankOf("SuggestionReleaseCheckBackgroundService", null),
                "auto-grab ships ahead of the availability sweep");
        }

        [Fact]
        public void AStoredOrderWins()
        {
            var stored = JobPriorityOrder.Write(
                ["SuggestionReleaseCheckBackgroundService", "AutoGrabBackgroundService"]);

            Assert.True(
                JobPriorityOrder.RankOf("SuggestionReleaseCheckBackgroundService", stored)
                < JobPriorityOrder.RankOf("AutoGrabBackgroundService", stored));
        }

        [Fact]
        public void AJobTheStoredOrderDoesNotNameKeepsItsShippedPlaceBehindTheNamedOnes()
        {
            var stored = JobPriorityOrder.Write(["tagging"]);
            var order = JobPriorityOrder.Resolve(stored);

            Assert.Equal("tagging", order[0]);
            // Everything else is still there, in the shipped order.
            Assert.Equal(
                JobPriorityOrder.Default.Where(name => name != "tagging"),
                order.Skip(1));
        }

        [Fact]
        public void AJobThisBuildNoLongerHasIsIgnoredRatherThanBreakingTheOrder()
        {
            var stored = JobPriorityOrder.Write(["a-job-that-was-renamed", "tagging"]);
            var order = JobPriorityOrder.Resolve(stored);

            // The stale name is carried, harmlessly - nothing ever asks for its rank -
            // and the live job it was stored with still comes before the rest.
            Assert.Equal("tagging", order.First(name => JobPriorityOrder.Default.Contains(name)));
            Assert.All(JobPriorityOrder.Default, name => Assert.Contains(name, order));
        }

        [Fact]
        public void ANameStoredTwiceIsPlacedOnce()
        {
            var order = JobPriorityOrder.Resolve(
                JobPriorityOrder.Write(["tagging", "tagging", "conversion"]));

            Assert.Single(order, name => name == "tagging");
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("not json at all")]
        [InlineData("{\"jobs\":[]}")]
        public void NonsenseIsNoOrderRatherThanAnError(string? json)
        {
            Assert.Empty(JobPriorityOrder.Read(json));
            Assert.Equal(JobPriorityOrder.Default, JobPriorityOrder.Resolve(json));
        }

        [Fact]
        public void AJobNobodyHasHeardOfSortsAfterTheOnesThatAreKnown()
        {
            // Adding a worker must never silently hand it the run of the machine.
            var last = JobPriorityOrder.Default.Length - 1;

            Assert.True(JobPriorityOrder.RankOf("SomeNewWorker", null) > last);
            Assert.True(JobPriorityOrder.RankOf(null, null) > last);
        }

        [Fact]
        public void EveryJobTheBuildOrdersIsOneTheCatalogueCanName()
        {
            // A typo here would put a row on the page that no job ever matches.
            Assert.All(
                JobPriorityOrder.Default,
                name => Assert.False(
                    string.IsNullOrWhiteSpace(WorkerTaskCatalogue.Describe(name).Label),
                    $"{name} has no label"));
        }

        [Fact]
        public void TheWholeOrderRoundTrips()
        {
            var order = JobPriorityOrder.Resolve(JobPriorityOrder.Write(JobPriorityOrder.Default));

            Assert.Equal(JobPriorityOrder.Default, order);
        }
    }
}
