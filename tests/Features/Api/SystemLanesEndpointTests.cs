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
        public async Task EveryTaskSaysWhatItQueuesBehind()
        {
            using var client = factory.CreateClient();
            var response = await client.GetAsync("/api/v1/system/tasks");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            using var stream = await response.Content.ReadAsStreamAsync();
            using var document = await JsonDocument.ParseAsync(stream);

            Assert.All(
                document.RootElement.EnumerateArray(),
                task => Assert.Equal(JsonValueKind.Array, task.GetProperty("lanes").ValueKind));
        }
    }
}
