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
using Listenarr.Infrastructure.HostedServices;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Infrastructure.HostedServices
{
    /// <summary>
    /// The lanes the background work contends for.
    ///
    /// <para>
    /// Two things have to hold. An enforced lane must actually refuse - the whole point
    /// is that a sweep of two thousand books does not go out as fast as the loop asks -
    /// and an observed lane must never refuse, because its limit belongs to somebody
    /// else and a second opinion here would stop work nothing else was stopping.
    /// </para>
    /// </summary>
    [Trait("Name", "LaneRegistryTests")]
    [Trait("Category", "Infrastructure")]
    public sealed class LaneRegistryTests : BaseTests
    {
        private static readonly TimeSpan NoWait = TimeSpan.Zero;

        [Fact]
        public async Task AnEnforcedLaneAdmitsItsLimitAndRefusesTheNext()
        {
            var lanes = new LaneRegistry();

            using var first = await lanes.TryAcquireAsync("abook:read", NoWait);
            using var second = await lanes.TryAcquireAsync("abook:read", NoWait);
            var third = await lanes.TryAcquireAsync("abook:read", NoWait);

            Assert.NotNull(first);
            Assert.NotNull(second);
            Assert.Null(third);
        }

        [Fact]
        public async Task ReleasingAPlaceLetsTheNextOneIn()
        {
            var lanes = new LaneRegistry();
            var first = await lanes.TryAcquireAsync("abook:read", NoWait);
            using var second = await lanes.TryAcquireAsync("abook:read", NoWait);

            Assert.Null(await lanes.TryAcquireAsync("abook:read", NoWait));

            first!.Dispose();

            using var third = await lanes.TryAcquireAsync("abook:read", NoWait);
            Assert.NotNull(third);
        }

        [Fact]
        public async Task DisposingTwiceDoesNotHandBackAPlaceTwice()
        {
            var lanes = new LaneRegistry();
            var lease = await lanes.TryAcquireAsync("abook:read", NoWait);
            using var other = await lanes.TryAcquireAsync("abook:read", NoWait);

            lease!.Dispose();
            lease.Dispose();

            using var next = await lanes.TryAcquireAsync("abook:read", NoWait);
            Assert.NotNull(next);

            // Only one place was handed back, so the lane is full again.
            Assert.Null(await lanes.TryAcquireAsync("abook:read", NoWait));
        }

        [Fact]
        public async Task AnObservedLaneNeverRefuses()
        {
            var lanes = new LaneRegistry();

            var leases = new List<ILaneLease?>();
            for (var i = 0; i < 20; i++)
            {
                leases.Add(await lanes.TryAcquireAsync("gpu", NoWait));
            }

            Assert.All(leases, Assert.NotNull);
        }

        [Fact]
        public async Task AnUnknownLaneNeverRefuses()
        {
            var lanes = new LaneRegistry();

            using var lease = await lanes.TryAcquireAsync("nothing-by-this-name", NoWait);

            Assert.NotNull(lease);
        }

        [Fact]
        public async Task AnEnforcedLaneReportsWhatIsInIt()
        {
            var lanes = new LaneRegistry();
            using var taken = await lanes.TryAcquireAsync("prowlarr", NoWait);

            var state = (await lanes.SnapshotAsync()).Single(lane => lane.Definition.Key == "prowlarr");

            Assert.Equal(1, state.Running);
            Assert.Equal(0, state.Waiting);
        }

        [Fact]
        public async Task AnObservedLaneReportsWhatItsProbeSays()
        {
            var lanes = new LaneRegistry();
            lanes.Observe("gpu", _ => Task.FromResult(new LaneOccupancy(3, 7, "Two cards free.")));

            var state = (await lanes.SnapshotAsync()).Single(lane => lane.Definition.Key == "gpu");

            Assert.Equal(3, state.Running);
            Assert.Equal(7, state.Waiting);
            Assert.Equal("Two cards free.", state.Note);
        }

        [Fact]
        public async Task AProbeThatThrowsDoesNotTakeThePageDown()
        {
            var lanes = new LaneRegistry();
            lanes.Observe("gpu", _ => throw new InvalidOperationException("the broker is gone"));

            var states = await lanes.SnapshotAsync();

            Assert.Equal(LaneRegistry.Defaults.Length, states.Count);
            var gpu = states.Single(lane => lane.Definition.Key == "gpu");
            Assert.Equal(0, gpu.Running);
            Assert.Equal("Could not be read.", gpu.Note);
        }

        [Fact]
        public async Task SomethingWaitingForAPlaceIsCounted()
        {
            var lanes = new LaneRegistry();
            using var first = await lanes.TryAcquireAsync("abook:read", NoWait);
            using var second = await lanes.TryAcquireAsync("abook:read", NoWait);

            var waiting = lanes.TryAcquireAsync("abook:read", TimeSpan.FromSeconds(5));

            // The wait is registered before the semaphore is asked, so the count is
            // visible to a page loaded while something is blocked.
            LaneState state;
            do
            {
                state = (await lanes.SnapshotAsync()).Single(lane => lane.Definition.Key == "abook:read");
            }
            while (state.Waiting == 0 && !waiting.IsCompleted);

            Assert.Equal(1, state.Waiting);

            first.Dispose();
            Assert.NotNull(await waiting);
        }

        [Fact]
        public async Task AFreedPlaceGoesToFinishingWorkAheadOfExploringWorkThatAskedFirst()
        {
            var lanes = new LaneRegistry();
            var held = await lanes.TryAcquireAsync("prowlarr", NoWait);
            var fill = new List<ILaneLease?>();
            for (var i = 1; i < 4; i++)
            {
                fill.Add(await lanes.TryAcquireAsync("prowlarr", NoWait));
            }

            // An availability sweep asks first and asks often; the book that needs another
            // source turns up behind it.
            Task<ILaneLease?> exploring;
            using (LaneWork.Exploring())
            {
                exploring = lanes.TryAcquireAsync("prowlarr", TimeSpan.FromSeconds(10));
            }

            await WaitUntilBlocked(lanes, "prowlarr", 1);

            var finishing = lanes.TryAcquireAsync("prowlarr", TimeSpan.FromSeconds(10));
            await WaitUntilBlocked(lanes, "prowlarr", 2);

            held!.Dispose();

            var served = await Task.WhenAny(finishing, exploring);
            Assert.Same(finishing, served);
            Assert.NotNull(await finishing);
            Assert.False(exploring.IsCompleted);

            (await finishing)!.Dispose();
            Assert.NotNull(await exploring);
            foreach (var lease in fill)
            {
                lease?.Dispose();
            }
        }

        [Fact]
        public async Task TheLaneSaysWhenTheWrongWorkIsInFrontOfTheRight()
        {
            // The number worth seeing: not how many are waiting, but how many of them
            // outrank what is already in the lane. A sweep holding both places while a
            // person's grab waits is the case this exists to make visible.
            var lanes = new LaneRegistry();
            ILaneLease? first;
            ILaneLease? second;
            using (LaneWork.At(90))
            {
                first = await lanes.TryAcquireAsync("abook:read", NoWait);
                second = await lanes.TryAcquireAsync("abook:read", NoWait);
            }

            Task<ILaneLease?> alsoExploring;
            using (LaneWork.At(95))
            {
                alsoExploring = lanes.TryAcquireAsync("abook:read", TimeSpan.FromSeconds(10));
            }

            Task<ILaneLease?> outranking;
            using (LaneWork.At(10))
            {
                outranking = lanes.TryAcquireAsync("abook:read", TimeSpan.FromSeconds(10));
            }

            await WaitUntilBlocked(lanes, "abook:read", 2);

            var state = (await lanes.SnapshotAsync())
                .Single(lane => lane.Definition.Key == "abook:read");

            Assert.Equal(2, state.Waiting);
            Assert.Equal(1, state.WaitingToFinish);

            first!.Dispose();
            second!.Dispose();
            (await outranking)?.Dispose();
            (await alsoExploring)?.Dispose();
        }

        [Fact]
        public async Task WorkThatGivesUpStopsBeingCountedAsWaiting()
        {
            var lanes = new LaneRegistry();
            using var first = await lanes.TryAcquireAsync("abook:read", NoWait);
            using var second = await lanes.TryAcquireAsync("abook:read", NoWait);

            Assert.Null(await lanes.TryAcquireAsync("abook:read", TimeSpan.FromMilliseconds(50)));

            var state = (await lanes.SnapshotAsync())
                .Single(lane => lane.Definition.Key == "abook:read");

            Assert.Equal(0, state.Waiting);
        }

        [Fact]
        public async Task APlaceIsNotLostWhenTheWaiterItWouldHaveGoneToHasGivenUp()
        {
            var lanes = new LaneRegistry();
            var held = await lanes.TryAcquireAsync("abook:read", NoWait);
            using var other = await lanes.TryAcquireAsync("abook:read", NoWait);

            Assert.Null(await lanes.TryAcquireAsync("abook:read", TimeSpan.FromMilliseconds(50)));

            held!.Dispose();

            // The place came back even though the only waiter had already walked away.
            using var next = await lanes.TryAcquireAsync("abook:read", NoWait);
            Assert.NotNull(next);
        }

        [Fact]
        public void WorkNobodyHasRankedGoesAheadOfWorkThatRankedItselfLow()
        {
            // An unmarked caller is a person clicking something; it must never be the one
            // that waits behind a sweep that declared itself unimportant.
            Assert.Equal(LaneWork.Foremost, LaneWork.Rank);

            using (LaneWork.Exploring())
            {
                Assert.True(LaneWork.Rank > LaneWork.Foremost);
            }

            Assert.Equal(LaneWork.Foremost, LaneWork.Rank);
        }

        [Fact]
        public void ARankScopeRestoresWhateverItReplaced()
        {
            using (LaneWork.At(5))
            {
                Assert.Equal(5, LaneWork.Rank);
                using (LaneWork.At(9))
                {
                    Assert.Equal(9, LaneWork.Rank);
                }

                Assert.Equal(5, LaneWork.Rank);
            }

            Assert.Equal(LaneWork.Foremost, LaneWork.Rank);
        }

        [Fact]
        public async Task TheLowestRankedWaiterIsServedFirstWhateverOrderTheyAsked()
        {
            var lanes = new LaneRegistry();
            var held = await lanes.TryAcquireAsync("prowlarr", NoWait);
            var fill = new List<ILaneLease?>();
            for (var i = 1; i < 4; i++)
            {
                fill.Add(await lanes.TryAcquireAsync("prowlarr", NoWait));
            }

            Task<ILaneLease?> last;
            using (LaneWork.At(90))
            {
                last = lanes.TryAcquireAsync("prowlarr", TimeSpan.FromSeconds(10));
            }

            await WaitUntilBlocked(lanes, "prowlarr", 1);

            Task<ILaneLease?> middle;
            using (LaneWork.At(50))
            {
                middle = lanes.TryAcquireAsync("prowlarr", TimeSpan.FromSeconds(10));
            }

            await WaitUntilBlocked(lanes, "prowlarr", 2);

            Task<ILaneLease?> first;
            using (LaneWork.At(10))
            {
                first = lanes.TryAcquireAsync("prowlarr", TimeSpan.FromSeconds(10));
            }

            await WaitUntilBlocked(lanes, "prowlarr", 3);

            held!.Dispose();
            Assert.Same(first, await Task.WhenAny(first, middle, last));

            (await first)!.Dispose();
            Assert.Same(middle, await Task.WhenAny(middle, last));

            (await middle)!.Dispose();
            Assert.NotNull(await last);
            foreach (var lease in fill)
            {
                lease?.Dispose();
            }
        }

        private static async Task WaitUntilBlocked(ILaneRegistry lanes, string key, int waiters)
        {
            for (var attempt = 0; attempt < 200; attempt++)
            {
                var state = (await lanes.SnapshotAsync()).Single(lane => lane.Definition.Key == key);
                if (state.Waiting >= waiters)
                {
                    return;
                }

                await Task.Delay(10);
            }

            Assert.Fail($"{waiters} waiter(s) never queued on {key}");
        }

        [Fact]
        public void TheLanesTheRepairWaitsForIncludeTheCard()
        {
            // The table of lanes was agreed without a GPU key, which is the one the repair
            // actually blocks on; it is here so a later tidy cannot drop it again.
            var repair = WorkerTaskCatalogue.Describe("repair").LaneKeys;

            Assert.Contains("gpu", repair);
            Assert.Contains("book", repair);
        }

        [Fact]
        public async Task EveryLaneATaskClaimsToQueueBehindExists()
        {
            var lanes = new LaneRegistry();
            var known = (await lanes.SnapshotAsync())
                .Select(lane => lane.Definition.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            // The annotations are written by hand next to each worker's description, so a
            // typo there would show a lane on the page that nothing ever enters.
            var claimed = WorkerTaskCatalogue.EveryLaneNamed();

            Assert.NotEmpty(claimed);
            Assert.All(claimed, key => Assert.Contains(key, known));
        }
    }
}
