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
    /// What the acquisition queue reports.
    ///
    /// <para>
    /// The page it serves exists because two facts were invisible: which book is being
    /// checked right now, and which budget is holding the rest back. Both were in memory
    /// or in a ledger and neither was anywhere a person could look.
    /// </para>
    /// </summary>
    [Trait("Name", "AcquisitionQueueEndpointTests")]
    [Trait("Category", "Api")]
    public sealed class AcquisitionQueueEndpointTests(ListenarrWebApplicationFactory factory)
        : BaseTests, IClassFixture<ListenarrWebApplicationFactory>
    {
        [Fact]
        public async Task ItReportsTheQueueTheBudgetsAndTheOrder()
        {
            using var client = factory.CreateClient();
            var response = await client.GetAsync("/api/v1/autograb/queue");

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            using var stream = await response.Content.ReadAsStreamAsync();
            using var document = await JsonDocument.ParseAsync(stream);
            var root = document.RootElement;

            // In flight is empty with the loops disabled, but the shape must be there -
            // an absent field reads as "nothing is being checked", which is a claim.
            Assert.Equal(JsonValueKind.Array, root.GetProperty("inFlight").ValueKind);
            // The queue is what will be grabbed, so its depth is what is ready to send.
            Assert.True(root.GetProperty("available").GetInt32() >= 0);
            Assert.Equal(JsonValueKind.Array, root.GetProperty("sections").ValueKind);

            var budgets = root.GetProperty("budgets");

            // The thank allowance: the usual reason the queue pauses.
            var thanks = budgets.GetProperty("abookThanks");
            Assert.True(thanks.GetProperty("perHour").GetInt32() > 0);
            Assert.Equal(JsonValueKind.True, thanks.GetProperty("allowed").ValueKind);

            // NZBKing: one token per key per hour is the sustained rate, so the key count
            // is the rate. Zero keys configured in the test host is a valid answer.
            var nzbKing = budgets.GetProperty("nzbKing");
            Assert.True(nzbKing.GetProperty("keys").GetInt32() >= 0);
            Assert.Equal(
                nzbKing.GetProperty("keys").GetInt32(),
                nzbKing.GetProperty("perHour").GetInt32());

            // The lanes, so a reader can see what is full rather than guess.
            Assert.NotEmpty(budgets.GetProperty("lanes").EnumerateArray());

            Assert.True(root.GetProperty("rates").GetProperty("checkedLastHour").GetInt32() >= 0);
            Assert.Equal(JsonValueKind.Array, root.GetProperty("sections").ValueKind);
        }

        [Fact]
        public async Task TheSectionsComeInTheOrderTheyAreChecked()
        {
            // The page and the grab-order modal have to agree, now that the modal's order
            // governs the checking queue as well as auto-grab's pass.
            using var client = factory.CreateClient();
            var response = await client.GetAsync("/api/v1/autograb/queue");
            using var stream = await response.Content.ReadAsStreamAsync();
            using var document = await JsonDocument.ParseAsync(stream);

            var positions = document.RootElement.GetProperty("sections").EnumerateArray()
                .Select(section => section.GetProperty("position").GetInt32())
                .ToList();

            Assert.Equal(Enumerable.Range(1, positions.Count), positions);
        }
    }
}
