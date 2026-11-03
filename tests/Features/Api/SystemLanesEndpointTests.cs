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
using System.Net;
using System.Text.Json;
using Listenarr.Tests.Common;
using Listenarr.Tests.Mocks;

namespace Listenarr.Tests.Features.Api
{
    /// <summary>
    /// The lanes endpoint, read through the real host.
    ///
    /// <para>
    /// Its value is as much in booting as in answering: the enforced lanes are taken by
    /// injecting <c>ILaneRegistry</c> into the abook client, the indexer provider and two
    /// metadata clients, and a registry registered in the wrong module would break every
    /// one of those at the first request rather than at build time.
    /// </para>
    /// </summary>
    [Trait("Name", "SystemLanesEndpointTests")]
    [Trait("Category", "Api")]
    public sealed class SystemLanesEndpointTests(ListenarrWebApplicationFactory factory)
        : BaseTests, IClassFixture<ListenarrWebApplicationFactory>
    {
        [Fact]
        public async Task EveryLaneIsReportedWithItsLimitAndWhoHoldsIt()
        {
            using var client = factory.CreateClient();
            var response = await client.GetAsync("/api/v1/system/tasks/lanes");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            using var stream = await response.Content.ReadAsStreamAsync();
            using var document = await JsonDocument.ParseAsync(stream);
            var lanes = document.RootElement.EnumerateArray().ToList();

            Assert.NotEmpty(lanes);

            var abook = lanes.Single(lane => lane.GetProperty("key").GetString() == "abook:read");
            Assert.Equal("enforced", abook.GetProperty("control").GetString());
            Assert.Equal(2, abook.GetProperty("limit").GetInt32());
            Assert.Equal(0, abook.GetProperty("running").GetInt32());
            Assert.False(string.IsNullOrWhiteSpace(abook.GetProperty("detail").GetString()));

            // The GPU is the lane the repair waits for, and the one that prompted this.
            // Its occupancy comes from the enhancer broker through a probe the observers
            // install at startup, so with the background loops off it reports nothing -
            // what matters here is that the lane is listed and says who limits it.
            var gpu = lanes.Single(lane => lane.GetProperty("key").GetString() == "gpu");
            Assert.Equal("observed", gpu.GetProperty("control").GetString());

            // Every lane carries the scheduled tasks that queue behind it. The list is
            // empty with the loops off, because nothing has registered a schedule.
            Assert.All(
                lanes,
                lane => Assert.Equal(JsonValueKind.Array, lane.GetProperty("tasks").ValueKind));
        }

        [Fact]
        public async Task EveryJobTheBuildOrdersSaysWhatItQueuesBehind()
        {
            // Asserted against the order endpoint rather than the task list, because the
            // task list is built from workers that have registered and the test host runs
            // with the loops disabled - it is empty here. An Assert.All over it passed
            // whatever the API returned, including no lanes field at all, which is the
            // same unfalsifiable shape as a Times.Never with too narrow an argument list.
            using var client = factory.CreateClient();
            var response = await client.GetAsync("/api/v1/system/tasks/order");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            using var stream = await response.Content.ReadAsStreamAsync();
            using var document = await JsonDocument.ParseAsync(stream);
            var jobs = document.RootElement.GetProperty("jobs").EnumerateArray().ToList();

            // The order is the build's own, so this has content whatever has registered.
            Assert.NotEmpty(jobs);
            Assert.All(jobs, job =>
            {
                Assert.False(string.IsNullOrWhiteSpace(job.GetProperty("label").GetString()));
                Assert.Equal(JsonValueKind.Array, job.GetProperty("lanes").ValueKind);
                Assert.True(job.GetProperty("position").GetInt32() > 0);
            });

            // And the positions are a dense run from one, which is what the page numbers.
            Assert.Equal(
                Enumerable.Range(1, jobs.Count),
                jobs.Select(job => job.GetProperty("position").GetInt32()));

            // At least one of them contends for something, or the lanes array being
            // present would say nothing about its being populated.
            Assert.Contains(jobs, job => job.GetProperty("lanes").GetArrayLength() > 0);
        }

        [Fact]
        public async Task TheTaskListIsServedEvenWithEveryLoopDisabled()
        {
            // All this host can honestly claim about the task list: the endpoint answers
            // and answers with an array. Nothing has registered, so there is nothing to
            // say about the rows - and a universal claim over no rows is not a test.
            using var client = factory.CreateClient();
            var response = await client.GetAsync("/api/v1/system/tasks");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            using var stream = await response.Content.ReadAsStreamAsync();
            using var document = await JsonDocument.ParseAsync(stream);

            Assert.Equal(JsonValueKind.Array, document.RootElement.ValueKind);
        }
    }
}
