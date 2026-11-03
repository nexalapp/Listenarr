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
using Listenarr.Infrastructure.Persistence.Repositories;
using Listenarr.Tests.Common;
using Microsoft.EntityFrameworkCore;

namespace Listenarr.Tests.Features.Infrastructure.Persistence
{
    /// <summary>
    /// That saving a check keeps all of it.
    ///
    /// <para>
    /// The repository updates an existing row field by field, and six fields were left
    /// off the list: everything release preparation decides. So it did the one thing
    /// worse than failing - it reported success and dropped the answer. The preparation
    /// worker resolved an NZB every forty-five seconds, handed the result here and had
    /// it thrown away, which is why all 7,875 rows read NotPrepared with a null
    /// PreparedAt and every grab resolved the forum again from scratch.
    /// </para>
    /// <para>
    /// A field added to the entity and not to that list is invisible in exactly the same
    /// way, and nothing would say so: there was no test here at all, only mocks of the
    /// interface. This asserts the whole round trip rather than the six that were
    /// missing, so the next field is covered before anyone thinks to cover it.
    /// </para>
    /// </summary>
    [Trait("Name", "SuggestionReleaseRepositoryRoundTripTests")]
    [Trait("Category", "Infrastructure")]
    public sealed class SuggestionReleaseRepositoryRoundTripTests : BaseTests
    {
        [Fact]
        public async Task SavingOverAnExistingRowKeepsEveryFieldOfIt()
        {
            using var db = CreateDb();
            var repository = new EfSuggestionReleaseRepository(db);

            await repository.SaveAsync(new SuggestionRelease
            {
                Asin = "B007BF3IZ6",
                Status = SuggestionReleaseStatus.NotFound,
                CheckedAt = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc)
            });

            var prepared = new SuggestionRelease
            {
                Asin = "B007BF3IZ6",
                Status = SuggestionReleaseStatus.Found,
                IndexerName = "Abook.link",
                ReleaseTitle = "Eric Flint - Ring of Fire - 1632 (2012)",
                SizeBytes = 695_000_000,
                ProtectedResult = "protected-payload",
                Detail = "Matched on the post's parsed fields.",
                CheckedAt = new DateTime(2026, 11, 3, 17, 0, 0, DateTimeKind.Utc),
                Preparation = ReleasePreparationState.Ready,
                PreparationDetail = "Resolved through NzbIndex.",
                ProtectedNzbUrl = "protected-nzb-url",
                ResolvedVia = "NzbIndex",
                PayloadFingerprint = "0123456789ABCDEF0123456789ABCDEF",
                PreparedAt = new DateTime(2026, 11, 3, 17, 5, 0, DateTimeKind.Utc)
            };

            await repository.SaveAsync(prepared);

            var stored = await repository.GetAsync("B007BF3IZ6");

            Assert.NotNull(stored);
            Assert.Equal(SuggestionReleaseStatus.Found, stored.Status);
            Assert.Equal("Abook.link", stored.IndexerName);
            Assert.Equal(prepared.ReleaseTitle, stored.ReleaseTitle);
            Assert.Equal(695_000_000, stored.SizeBytes);
            Assert.Equal("protected-payload", stored.ProtectedResult);
            Assert.Equal(prepared.Detail, stored.Detail);
            Assert.Equal(prepared.CheckedAt, stored.CheckedAt);

            // The six that were being dropped.
            Assert.Equal(ReleasePreparationState.Ready, stored.Preparation);
            Assert.Equal("Resolved through NzbIndex.", stored.PreparationDetail);
            Assert.Equal("protected-nzb-url", stored.ProtectedNzbUrl);
            Assert.Equal("NzbIndex", stored.ResolvedVia);
            Assert.Equal("0123456789ABCDEF0123456789ABCDEF", stored.PayloadFingerprint);
            Assert.Equal(prepared.PreparedAt, stored.PreparedAt);
        }

        [Fact]
        public async Task EveryWritableFieldOfTheEntityIsCopiedOnAnUpdate()
        {
            // The guard the comment in the repository points at. Reflection rather than a
            // list, so a field added to the entity fails here rather than going quietly
            // missing for weeks.
            using var db = CreateDb();
            var repository = new EfSuggestionReleaseRepository(db);

            await repository.SaveAsync(new SuggestionRelease { Asin = "B000000001" });

            var updated = new SuggestionRelease { Asin = "B000000001" };
            var writable = typeof(SuggestionRelease)
                .GetProperties()
                .Where(property => property.CanWrite
                    && property.Name is not (nameof(SuggestionRelease.Id) or nameof(SuggestionRelease.Asin)))
                .ToList();

            Assert.NotEmpty(writable);
            foreach (var property in writable)
            {
                property.SetValue(updated, Distinctive(property.PropertyType));
            }

            await repository.SaveAsync(updated);
            var stored = await repository.GetAsync("B000000001");

            Assert.NotNull(stored);
            var dropped = writable
                .Where(property =>
                    !Equals(property.GetValue(stored), property.GetValue(updated)))
                .Select(property => property.Name)
                .ToList();

            Assert.Empty(dropped);
        }

        /// <summary>A value no freshly constructed entity would already have.</summary>
        private static object? Distinctive(Type type)
        {
            var underlying = Nullable.GetUnderlyingType(type) ?? type;

            if (underlying == typeof(string)) return "set-by-the-test";
            if (underlying == typeof(long)) return 4_242_424_242L;
            if (underlying == typeof(int)) return 4242;
            if (underlying == typeof(bool)) return true;
            if (underlying == typeof(DateTime)) return new DateTime(2026, 7, 4, 1, 2, 3, DateTimeKind.Utc);
            if (underlying.IsEnum)
            {
                // The last member, so it differs from the zero-valued default.
                return Enum.GetValues(underlying).GetValue(Enum.GetValues(underlying).Length - 1);
            }

            throw new NotSupportedException(
                $"SuggestionRelease has gained a {underlying.Name} field; teach this test a distinctive value for it.");
        }

        private static ListenArrDbContext CreateDb() =>
            new(new DbContextOptionsBuilder<ListenArrDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options);
    }
}
