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

using Listenarr.Application.Search.Contracts;
using Listenarr.Infrastructure.Persistence;
using Listenarr.Infrastructure.Search.AbookLink;
using Listenarr.Tests.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Listenarr.Tests.Features.Infrastructure.Search.AbookLink
{
    /// <summary>
    /// That the hourly ceiling on a public, irreversible action actually holds.
    ///
    /// <para>
    /// Asking and acting were two steps with a gap between them: the resolver called
    /// CheckAsync, pressed thank, then recorded it. Nothing occupied the place in
    /// between, so every caller that asked before any of them recorded got the same
    /// "yes". Preparation resolved one book at a time and so could never race itself;
    /// resolving several at once makes the gap reachable.
    /// </para>
    /// </summary>
    [Trait("Name", "AbookThankReservationTests")]
    [Trait("Category", "AbookLink")]
    public sealed class AbookThankReservationTests : BaseTests
    {
        [Fact]
        public async Task TheCeilingHoldsWithoutWaitingForAnyoneToRecordAPress()
        {
            // The defect, in its simplest form. Three places, four callers, and not one of
            // them reconciling - which is exactly the state the resolver is in while its
            // HTTP request to the forum is outstanding. Against CheckAsync all four were
            // told yes and all four would have pressed.
            await WithBudgetAsync(3, async budget =>
            {
                var granted = new List<bool>();
                for (var i = 0; i < 4; i++)
                {
                    granted.Add((await budget.TryReserveAsync(100 + i)).Granted);
                }

                Assert.Equal([true, true, true, false], granted);
            });
        }

        [Fact]
        public async Task ARefusalSaysWhyAndWhenThereIsRoomAgain()
        {
            await WithBudgetAsync(1, async budget =>
            {
                await budget.TryReserveAsync(1);
                var refused = await budget.TryReserveAsync(2);

                Assert.False(refused.Granted);
                Assert.Null(refused.ReservationId);
                Assert.Contains("limit", refused.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
                Assert.NotNull(refused.NextAllowedAt);
            });
        }

        [Fact]
        public async Task AReservationIsHeldAsASuccessUntilThePressSaysOtherwise()
        {
            // Optimistic on purpose. Held as a failure it would be indistinguishable from
            // a refusal to the breaker that shuts the lane after three failures running -
            // and three is fewer than the four checks that run concurrently by default, so
            // reservations in flight alone could have closed it on nothing at all.
            await WithBudgetAsync(10, async (budget, createContext) =>
            {
                var reserved = await budget.TryReserveAsync(42);
                Assert.True(reserved.Granted);

                await using (var mid = createContext())
                {
                    var row = await mid.AbookThanks.AsNoTracking().SingleAsync();
                    Assert.True(row.Succeeded);
                }

                await budget.ReconcileAsync(reserved.ReservationId!.Value, false, "The forum refused it.");

                await using var after = createContext();
                var reconciled = await after.AbookThanks.AsNoTracking().SingleAsync();
                Assert.False(reconciled.Succeeded);
                Assert.Equal("The forum refused it.", reconciled.Detail);
                // One row, not two: the reservation is the record, filled in rather than
                // joined by a second one.
                Assert.Equal(1, await after.AbookThanks.CountAsync());
            });
        }

        [Fact]
        public async Task ReconcilingAPlaceThatIsNotThereChangesNothing()
        {
            // A reservation whose row has been pruned, or a stale id after a restart.
            // Doing nothing is right; throwing would fail the grab that did succeed.
            await WithBudgetAsync(10, async budget =>
            {
                await budget.ReconcileAsync(4242, true, "Nothing to fill in.");
            });
        }

        [Fact]
        public async Task ConcurrentCallersCannotTakeMorePlacesThanThereAre()
        {
            // Caveat, recorded as the NZBKing ledger records its own: this does not prove
            // atomicity under a genuine interleaving. SQLite serialises these writers, so
            // the callers may never actually overlap, and the test would stay green with
            // the transaction removed. What it does prove is that the reservation is taken
            // before the press - which is the half that was missing.
            await WithBudgetAsync(5, async (_, createContext) =>
            {
                var attempts = await Task.WhenAll(Enumerable.Range(0, 12).Select(async i =>
                {
                    var budget = BudgetFor(createContext(), 5);
                    return (await budget.TryReserveAsync(200 + i)).Granted;
                }));

                Assert.Equal(5, attempts.Count(granted => granted));
            });
        }

        private Task WithBudgetAsync(int perHour, Func<IAbookThankBudget, Task> body) =>
            WithBudgetAsync(perHour, (budget, _) => body(budget));

        private async Task WithBudgetAsync(
            int perHour,
            Func<IAbookThankBudget, Func<ListenArrDbContext>, Task> body)
        {
            // Real SQLite rather than the in-memory provider: the guard is a transaction,
            // and the in-memory provider silently has none.
            var databasePath = Path.Combine(Path.GetTempPath(), $"listenarr-thanks-{Guid.NewGuid():N}.db");
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Cache = SqliteCacheMode.Shared,
                DefaultTimeout = 30
            }.ToString();

            var options = new DbContextOptionsBuilder<ListenArrDbContext>().UseSqlite(connectionString).Options;

            try
            {
                await using (var setup = new ListenArrDbContext(options))
                {
                    await setup.Database.EnsureCreatedAsync();
                }

                ListenArrDbContext CreateContext() => new(options);

                await body(BudgetFor(CreateContext(), perHour), CreateContext);
            }
            finally
            {
                SqliteConnection.ClearAllPools();
                File.Delete(databasePath);
            }
        }

        private static IAbookThankBudget BudgetFor(ListenArrDbContext db, int perHour)
        {
            var configuration = new Mock<IConfigurationService>();
            configuration.Setup(c => c.GetApplicationSettingsAsync())
                .ReturnsAsync(new ApplicationSettings { AbookThanksPerHour = perHour });

            return new AbookThankBudget(db, configuration.Object, TimeProvider.System);
        }
    }
}
