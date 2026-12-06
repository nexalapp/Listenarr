/*
 * Listenarr - Audiobook Management System
 * Copyright (C) 2024-2025 Robbie Davis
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

using Listenarr.Application.Audiobooks.Suggestions;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Infrastructure.Persistence
{
    /// <summary>One row per release per index, and the counts the coverage page is made of.</summary>
    [Trait("Name", "EfReleaseIndexAskRepositoryTests")]
    [Trait("Category", "Persistence")]
    public sealed class EfReleaseIndexAskRepositoryTests : BaseTests
    {
        private static readonly DateTime Now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);

        private IReleaseIndexAskRepository Asks => _provider.GetRequiredService<IReleaseIndexAskRepository>();

        [Fact]
        public async Task ASecondAnswerFromTheSameIndex_ReplacesTheFirstRow()
        {
            await Asks.RecordAsync([Row("B1", "NZBIndex", ReleaseIndexAnswers.NotHeld)]);
            await Asks.RecordAsync([Row("B1", "NZBIndex", ReleaseIndexAnswers.Held, at: Now.AddDays(1))]);

            var row = Assert.Single(await Asks.GetForReleaseAsync("B1"));
            Assert.Equal(ReleaseIndexAnswers.Held, row.Answer);
            Assert.Equal(2, row.Asks);
            Assert.Equal(Now.AddDays(1), row.RecordedAt);
        }

        [Fact]
        public async Task TheSameIndexTwiceInOnePass_IsStillOneRow()
        {
            await Asks.RecordAsync([
                Row("B1", "NZBIndex", ReleaseIndexAnswers.NotHeld),
                Row("B1", "nzbindex", ReleaseIndexAnswers.NotAsked)
            ]);

            Assert.Equal(ReleaseIndexAnswers.NotHeld, Assert.Single(await Asks.GetForReleaseAsync("B1")).Answer);
        }

        [Fact]
        public async Task TheTwoQuestions_AreKeptApartForOneIndexName()
        {
            await Asks.RecordAsync([
                Row("B1", "Abook.link", ReleaseIndexAnswers.Held, ReleaseIndexAskKinds.Search),
                Row("B1", "Abook.link", ReleaseIndexAnswers.NotHeld, ReleaseIndexAskKinds.Resolve)
            ]);

            Assert.Equal(2, (await Asks.GetForReleaseAsync("B1")).Count);
        }

        [Fact]
        public async Task AReleaseShortOfARowForSomeIndex_IsCountedShort()
        {
            await Asks.RecordAsync([
                Row("B-all", "NZBIndex", ReleaseIndexAnswers.NotHeld),
                Row("B-all", "Binsearch", ReleaseIndexAnswers.NotHeld),
                Row("B-all", "NZBKing", ReleaseIndexAnswers.NotAsked),
                Row("B-two", "NZBIndex", ReleaseIndexAnswers.NotHeld),
                Row("B-two", "Binsearch", ReleaseIndexAnswers.PastRetention),
                // A row for another question is not a row for this one.
                Row("B-two", "NZBKing", ReleaseIndexAnswers.NotHeld, ReleaseIndexAskKinds.Search)
            ]);

            var recorded = await Asks.CountRecordedAsync(ReleaseIndexAskKinds.Resolve, ["NZBIndex", "Binsearch", "NZBKing"]);

            Assert.Equal(3, recorded["B-all"]);
            Assert.Equal(2, recorded["b-two"]);
            Assert.False(recorded.ContainsKey("B-none"));
        }

        [Fact]
        public async Task TheCounts_AreByQuestionIndexAndAnswer()
        {
            await Asks.RecordAsync([
                Row("B1", "NZBIndex", ReleaseIndexAnswers.Held),
                Row("B2", "NZBIndex", ReleaseIndexAnswers.NotHeld),
                Row("B3", "NZBIndex", ReleaseIndexAnswers.NotHeld, at: Now.AddHours(2)),
                Row("B1", "NZBKing", ReleaseIndexAnswers.NotAsked)
            ]);

            var counts = await Asks.CountAsync();

            var notHeld = Assert.Single(counts, count => count.IndexName == "NZBIndex" && count.Answer == ReleaseIndexAnswers.NotHeld);
            Assert.Equal(2, notHeld.Releases);
            Assert.Equal(Now.AddHours(2), notHeld.Latest);
            Assert.Equal(3, counts.Count);
        }

        [Fact]
        public async Task OneIndexsRows_AreReadByRelease()
        {
            await Asks.RecordAsync([
                Row("B1", "NZBIndex", ReleaseIndexAnswers.Held),
                Row("B2", "NZBIndex", ReleaseIndexAnswers.NotHeld),
                Row("B2", "Binsearch", ReleaseIndexAnswers.Held)
            ]);

            var rows = await Asks.GetForIndexAsync(ReleaseIndexAskKinds.Resolve, "NZBIndex");

            Assert.Equal(2, rows.Count);
            Assert.Equal(ReleaseIndexAnswers.NotHeld, rows["b2"].Answer);
        }

        [Fact]
        public async Task TheRecordStartsWithWhatIsAlreadyCertain_AndOnlyOnce()
        {
            using (var scope = _provider.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ListenArrDbContext>();
                db.SuggestionReleases.AddRange(
                    // A forum post, resolved: the forum listed it and the index holds it.
                    new SuggestionRelease
                    {
                        Asin = "B-ready",
                        Status = SuggestionReleaseStatus.Found,
                        IndexerName = "Abook.link",
                        Preparation = ReleasePreparationState.Ready,
                        ResolvedVia = "NZBIndex",
                        PayloadFingerprint = "fp",
                        CheckedAt = Now,
                        PreparedAt = Now.AddHours(1)
                    },
                    // An indexer's own hit: "resolved via" is the indexer again, not an index asked.
                    new SuggestionRelease
                    {
                        Asin = "B-geek",
                        Status = SuggestionReleaseStatus.Found,
                        IndexerName = "NZBgeek (Prowlarr)",
                        Preparation = ReleasePreparationState.Ready,
                        ResolvedVia = "NZBgeek (Prowlarr)",
                        CheckedAt = Now
                    },
                    // Written off: which indexes that was is exactly what is not known.
                    new SuggestionRelease
                    {
                        Asin = "B-lost",
                        Status = SuggestionReleaseStatus.Found,
                        IndexerName = "Abook.link",
                        Preparation = ReleasePreparationState.Unresolvable,
                        CheckedAt = Now
                    },
                    new SuggestionRelease { Asin = "B-none", Status = SuggestionReleaseStatus.NotFound, CheckedAt = Now });
                await db.SaveChangesAsync();
            }

            Assert.Equal(4, CarryOver());

            Assert.Equal(
                [("NZBIndex", ReleaseIndexAskKinds.Resolve, "fp"), ("Abook.link", ReleaseIndexAskKinds.Search, null)],
                (await Asks.GetForReleaseAsync("B-ready")).Select(row => (row.IndexName, row.Kind, row.Subject)));
            Assert.Equal(ReleaseIndexAskKinds.Search, Assert.Single(await Asks.GetForReleaseAsync("B-geek")).Kind);
            Assert.Equal(ReleaseIndexAskKinds.Search, Assert.Single(await Asks.GetForReleaseAsync("B-lost")).Kind);
            Assert.Empty(await Asks.GetForReleaseAsync("B-none"));

            // Once there is a record, it is the record that is believed.
            Assert.Equal(0, CarryOver());
        }

        private int CarryOver()
        {
            using var scope = _provider.CreateScope();
            return ListenarrDatabaseMigrationPreflight.CarryOverKnownIndexAnswers(
                scope.ServiceProvider.GetRequiredService<ListenArrDbContext>());
        }

        private static ReleaseIndexAsk Row(
            string key, string index, string answer, string kind = ReleaseIndexAskKinds.Resolve, DateTime? at = null) => new()
            {
                ReleaseKey = key,
                Kind = kind,
                IndexName = index,
                Answer = answer,
                Subject = "fp",
                RecordedAt = at ?? Now,
                Asks = ReleaseIndexAnswers.WasAsked(answer) ? 1 : 0
            };
    }
}
