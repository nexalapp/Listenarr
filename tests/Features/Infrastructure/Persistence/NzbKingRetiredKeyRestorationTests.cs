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
using Listenarr.Application.Search.NzbKing;
using Listenarr.Infrastructure.Persistence;
using Listenarr.Tests.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Listenarr.Tests.Features.Infrastructure.Persistence;

/// <summary>
/// The startup repair that undoes a retirement no evidence supported.
/// </summary>
[Trait("Name", "NzbKingRetiredKeyRestorationTests")]
[Trait("Category", "Persistence")]
public sealed class NzbKingRetiredKeyRestorationTests : BaseTests
{
    [Fact]
    public async Task EveryKeyRetiredOnARefusalIsReturnedToThePool()
    {
        // The state this installation woke up in: all twenty-six keys retired within nine
        // hours of each other, every balance refilled to the cap by the hours since, and
        // not one of them spendable. Nothing metered was resolvable for five days.
        await WithContextAsync(async createContext =>
        {
            await using (var seed = createContext())
            {
                for (var i = 0; i < 26; i++)
                {
                    seed.NzbKingKeyStates.Add(new NzbKingKeyState
                    {
                        KeyFingerprint = $"fingerprint-{i:00}",
                        EstimatedBalance = NzbKingTokenPolicy.MaxTokens,
                        LastRefillAt = new DateTime(2026, 11, 10, 17, 30, 0, DateTimeKind.Utc),
                        LastSuccessfulUseAt = new DateTime(2026, 11, 5, 7, 15, 0, DateTimeKind.Utc),
                        KeyDeletedAt = new DateTime(2026, 11, 5, 7, 15, 0, DateTimeKind.Utc)
                    });
                }

                await seed.SaveChangesAsync();
            }

            await using (var repair = createContext())
            {
                Assert.Equal(26, ListenarrDatabaseMigrationPreflight.RestoreRetiredNzbKingKeys(repair));
            }

            await using var after = createContext();
            var states = await after.NzbKingKeyStates.AsNoTracking().ToListAsync();

            Assert.Equal(26, states.Count);
            Assert.All(states, state => Assert.Null(state.KeyDeletedAt));

            // The balances are evidence of nothing and are left alone. A key that really is
            // spent says so at the next request, and that refusal corrects it to zero.
            Assert.All(states, state => Assert.Equal(NzbKingTokenPolicy.MaxTokens, state.EstimatedBalance));
        });
    }

    [Fact]
    public async Task AKeyThatWasNeverRetiredIsLeftExactlyAsItStands()
    {
        await WithContextAsync(async createContext =>
        {
            var lastUse = new DateTime(2026, 11, 9, 12, 0, 0, DateTimeKind.Utc);

            await using (var seed = createContext())
            {
                seed.NzbKingKeyStates.Add(new NzbKingKeyState
                {
                    KeyFingerprint = "healthy",
                    EstimatedBalance = 42,
                    LastRefillAt = lastUse,
                    LastSuccessfulUseAt = lastUse
                });
                await seed.SaveChangesAsync();
            }

            await using (var repair = createContext())
            {
                Assert.Equal(0, ListenarrDatabaseMigrationPreflight.RestoreRetiredNzbKingKeys(repair));
            }

            await using var after = createContext();
            var state = await after.NzbKingKeyStates.AsNoTracking().SingleAsync();

            Assert.Equal(42, state.EstimatedBalance);
            Assert.Equal(lastUse, state.LastSuccessfulUseAt);
        });
    }

    [Fact]
    public async Task RunningTheRepairAgainFindsNothingLeftToRestore()
    {
        await WithContextAsync(async createContext =>
        {
            await using (var seed = createContext())
            {
                seed.NzbKingKeyStates.Add(new NzbKingKeyState
                {
                    KeyFingerprint = "retired",
                    EstimatedBalance = NzbKingTokenPolicy.MaxTokens,
                    KeyDeletedAt = new DateTime(2026, 11, 5, 7, 15, 0, DateTimeKind.Utc)
                });
                await seed.SaveChangesAsync();
            }

            await using (var first = createContext())
            {
                Assert.Equal(1, ListenarrDatabaseMigrationPreflight.RestoreRetiredNzbKingKeys(first));
            }

            await using var second = createContext();
            Assert.Equal(0, ListenarrDatabaseMigrationPreflight.RestoreRetiredNzbKingKeys(second));
        });
    }

    private static async Task WithContextAsync(Func<Func<ListenArrDbContext>, Task> body)
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"listenarr-nzbking-repair-{Guid.NewGuid():N}.db");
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

            await body(() => new ListenArrDbContext(options));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(databasePath);
        }
    }
}
