using Listenarr.Application.Search.NzbKing;
using Listenarr.Infrastructure.Persistence.Repositories;
using Listenarr.Infrastructure.Search.NzbKing;
using Listenarr.Tests.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Listenarr.Tests.Features.Infrastructure.Search.NzbKing;

[Trait("Name", "NzbKingTokenBudgetTests")]
[Trait("Category", "NzbKingTokenBudget")]
public sealed class NzbKingTokenBudgetTests : BaseTests
{
    private const string ApiKey = "CM2YWCp5ZK8";

    // Real SQLite rather than the in-memory provider: the budget's protection against
    // overspending is a transaction, and the in-memory provider silently has none.
    private static async Task WithBudgetAsync(
        Func<Func<ListenArrDbContext>, INzbKingTokenBudget, Task> body,
        DateTimeOffset? now = null)
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"listenarr-nzbking-{Guid.NewGuid():N}.db");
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

            var time = new FixedTimeProvider(now ?? new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            var budget = CreateBudget(CreateContext(), time);

            await body(CreateContext, budget);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(databasePath);
        }
    }

    private static INzbKingTokenBudget CreateBudget(
        ListenArrDbContext db,
        TimeProvider time,
        IToastService? toasts = null) =>
        new NzbKingTokenBudget(
            new EfNzbKingLedgerRepository(db),
            Mock.Of<IIndexerRepository>(),
            Mock.Of<IAppMetricsService>(),
            toasts ?? Mock.Of<IToastService>(),
            time,
            Mock.Of<ILogger<NzbKingTokenBudget>>());

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task TryAcquireAsync_FirstUseOfAKeySpendsFromAFullAllowance()
    {
        await WithBudgetAsync(async (_, budget) =>
        {
            var lease = await budget.TryAcquireAsync(ApiKey, NzbKingAccessPurpose.Grab, "a book");

            Assert.True(lease.Granted);
            Assert.Equal(NzbKingTokenPolicy.MaxTokens - 1, lease.BalanceAfter);
            Assert.Equal(NzbKingKeyFingerprint.Compute(ApiKey), lease.KeyFingerprint);
        });
    }

    [Fact]
    public async Task TryAcquireAsync_StoresOnlyTheFingerprintNeverTheKey()
    {
        await WithBudgetAsync(async (createContext, budget) =>
        {
            await budget.TryAcquireAsync(ApiKey, NzbKingAccessPurpose.Grab, "a book");

            await using var db = createContext();
            var states = await db.NzbKingKeyStates.AsNoTracking().ToListAsync();
            var accesses = await db.NzbKingApiAccesses.AsNoTracking().ToListAsync();

            Assert.NotEmpty(states);
            Assert.All(states, state => Assert.DoesNotContain(ApiKey, state.KeyFingerprint, StringComparison.Ordinal));
            Assert.All(accesses, access => Assert.DoesNotContain(ApiKey, access.KeyFingerprint, StringComparison.Ordinal));
        });
    }

    [Fact]
    public async Task TryAcquireAsync_WithoutAKeyIsRefusedAndSpendsNothing()
    {
        await WithBudgetAsync(async (_, budget) =>
        {
            var lease = await budget.TryAcquireAsync(string.Empty, NzbKingAccessPurpose.Grab);

            Assert.False(lease.Granted);
            Assert.Null(lease.AccessId);
            Assert.NotNull(lease.Reason);
        });
    }

    [Fact]
    public async Task TryAcquireAsync_RefusesAtTheReserveAndARefusalCostsNothing()
    {
        await WithBudgetAsync(async (_, budget) =>
        {
            var spendable = NzbKingTokenPolicy.MaxTokens - NzbKingTokenPolicy.ReserveFloor;
            for (var i = 0; i < spendable; i++)
            {
                Assert.True((await budget.TryAcquireAsync(ApiKey, NzbKingAccessPurpose.Grab, $"book {i}")).Granted);
            }

            var refused = await budget.TryAcquireAsync(ApiKey, NzbKingAccessPurpose.Grab, "one too many");

            Assert.False(refused.Granted);
            Assert.Equal(NzbKingTokenPolicy.ReserveFloor, refused.BalanceAfter);
            Assert.Contains("exhausted", refused.Reason, StringComparison.OrdinalIgnoreCase);

            // Repeated denials must not drain the reserve they exist to protect.
            var again = await budget.TryAcquireAsync(ApiKey, NzbKingAccessPurpose.Grab, "still too many");
            Assert.Equal(NzbKingTokenPolicy.ReserveFloor, again.BalanceAfter);
        });
    }

    [Fact]
    public async Task TryAcquireAsync_LogsEveryAttemptIncludingRefusals()
    {
        await WithBudgetAsync(async (createContext, budget) =>
        {
            var spendable = NzbKingTokenPolicy.MaxTokens - NzbKingTokenPolicy.ReserveFloor;
            for (var i = 0; i < spendable; i++)
            {
                await budget.TryAcquireAsync(ApiKey, NzbKingAccessPurpose.Grab, $"book {i}");
            }

            await budget.TryAcquireAsync(ApiKey, NzbKingAccessPurpose.Grab, "one too many");

            await using var db = createContext();
            var accesses = await db.NzbKingApiAccesses.AsNoTracking().ToListAsync();

            Assert.Equal(spendable, accesses.Count(a => a.Outcome == NzbKingAccessOutcome.Spent));
            Assert.Equal(1, accesses.Count(a => a.Outcome == NzbKingAccessOutcome.DeniedByBudget));
        });
    }

    [Fact]
    public async Task ReportOutcomeAsync_TreatsA429AsAnEmptyAllowanceRatherThanALostKey()
    {
        // This is the bug that cost five days. A 429 was read as NZBKing destroying the
        // key, so the first refusal retired it for good - and NZBKing answers 429 for a
        // key with nothing left exactly as it does for one it has never heard of, with the
        // same empty body. Twenty-six keys were retired here over nine hours on
        // 2026-11-05, every one of them answered a search normally five days later, and
        // nothing metered could be resolved in between.
        //
        // What the status does establish is the balance: NZBKing refused, so the real
        // count is zero whatever the estimate read. Correct the estimate; keep the key.
        await WithBudgetAsync(async (createContext, budget) =>
        {
            var lease = await budget.TryAcquireAsync(ApiKey, NzbKingAccessPurpose.Grab, "a book");
            Assert.True(lease.Granted);

            await budget.ReportOutcomeAsync(lease, 429);

            var status = await budget.GetStatusAsync(ApiKey);
            Assert.NotNull(status);
            Assert.False(status!.KeyDeleted);
            Assert.Equal(0, status.EstimatedBalance);

            var refused = await budget.TryAcquireAsync(ApiKey, NzbKingAccessPurpose.Grab, "another");
            Assert.False(refused.Granted);
            Assert.DoesNotContain("deleted", refused.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);

            await using var db = createContext();
            var recorded = await db.NzbKingApiAccesses.AsNoTracking().ToListAsync();
            Assert.Contains(recorded, access => access.Outcome == NzbKingAccessOutcome.Exhausted);
            Assert.DoesNotContain(recorded, access => access.Outcome == NzbKingAccessOutcome.KeyDeleted);
        });
    }

    [Fact]
    public async Task ReportOutcomeAsync_AKeyRefusedOnceSpendsAgainOnceItsTokensHaveReturned()
    {
        // The other half of the same bug, and the half that makes the pool self-pacing:
        // a refusal costs the key its estimate, not its life, so the hours that follow
        // earn it back. Without this a single refusal is indistinguishable from a deletion
        // in effect, whatever the flag says.
        await WithBudgetAsync(async (createContext, _) =>
        {
            var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var time = new FixedTimeProvider(start);
            var budget = CreateBudget(createContext(), time);

            var lease = await budget.TryAcquireAsync(ApiKey, NzbKingAccessPurpose.Grab, "a book");
            await budget.ReportOutcomeAsync(lease, 429);

            // One hour is not enough: the reserve is below the balance an hour buys, and
            // refusing until the key is clear of its floor is the point of the reserve.
            time.Now = start.AddHours(1);
            Assert.False((await budget.TryAcquireAsync(ApiKey, NzbKingAccessPurpose.Grab, "too soon")).Granted);

            // Clear of the reserve, so the key pays again. The accrual runs from the
            // refusal rather than from the stale anchor, which is what stops the hours
            // before it being handed back as though it had not happened.
            time.Now = start.AddHours(NzbKingTokenPolicy.ReserveFloor + 2);
            var recovered = await budget.TryAcquireAsync(ApiKey, NzbKingAccessPurpose.Grab, "later");

            Assert.True(recovered.Granted);
        });
    }

    [Fact]
    public async Task ReportOutcomeAsync_AnAcceptedQueryReturnsAKeyAnOlderBuildRetired()
    {
        // The way back for an installation upgraded with its whole pool already written
        // off. The startup repair clears the flag without waiting, but a key that answers
        // is proof on its own, and proof that needs nobody to notice.
        await WithBudgetAsync(async (createContext, budget) =>
        {
            var lease = await budget.TryAcquireAsync(ApiKey, NzbKingAccessPurpose.Grab, "a book");

            await using (var seed = createContext())
            {
                var state = await seed.NzbKingKeyStates.SingleAsync();
                state.KeyDeletedAt = new DateTime(2026, 11, 5, 7, 15, 0, DateTimeKind.Utc);
                await seed.SaveChangesAsync();
            }

            // Read back through a budget that has not already tracked the row, exactly as
            // the next request's scope would. Reporting through the context that spent the
            // token would clear a flag its identity map never saw.
            var upgraded = CreateBudget(
                createContext(),
                new FixedTimeProvider(new DateTimeOffset(2026, 11, 10, 0, 0, 0, TimeSpan.Zero)));

            Assert.True((await upgraded.GetStatusAsync(ApiKey))!.KeyDeleted);

            await upgraded.ReportOutcomeAsync(lease, 200);

            var status = await upgraded.GetStatusAsync(ApiKey);
            Assert.NotNull(status);
            Assert.False(status!.KeyDeleted);
        });
    }

    [Fact]
    public async Task ReportOutcomeAsync_RecordsSuccessSoTheKeepaliveClockRestarts()
    {
        await WithBudgetAsync(async (_, budget) =>
        {
            var lease = await budget.TryAcquireAsync(ApiKey, NzbKingAccessPurpose.Keepalive, "audiobook");

            await budget.ReportOutcomeAsync(lease, 200);

            var status = await budget.GetStatusAsync(ApiKey);
            Assert.NotNull(status);
            Assert.NotNull(status!.LastSuccessfulUseAt);
            Assert.False(status.KeyDeleted);
        });
    }

    [Fact]
    public async Task GetStatusAsync_ReturnsNullForAKeyNeverUsed()
    {
        await WithBudgetAsync(async (_, budget) =>
        {
            Assert.Null(await budget.GetStatusAsync("a-key-that-was-never-spent"));
        });
    }

    [Fact]
    public async Task ARefusalInterruptsButAnOrdinarySpendDoesNot()
    {
        // A refusal blocked something that was asked for. A spend is already visible in
        // the grab that caused it, and a toast per spend is how toasts get ignored.
        await WithBudgetAsync(async (createContext, _) =>
        {
            var toasts = new Mock<IToastService>();
            var time = new FixedTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            var budget = CreateBudget(createContext(), time, toasts.Object);

            await budget.TryAcquireAsync(ApiKey, NzbKingAccessPurpose.Grab, "a book");

            toasts.Verify(t => t.PublishToastAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int?>()),
                Times.Never);

            var spendable = NzbKingTokenPolicy.MaxTokens - NzbKingTokenPolicy.ReserveFloor;
            for (var i = 1; i < spendable; i++)
            {
                await budget.TryAcquireAsync(ApiKey, NzbKingAccessPurpose.Grab, $"book {i}");
            }

            await budget.TryAcquireAsync(ApiKey, NzbKingAccessPurpose.Grab, "one too many");

            toasts.Verify(t => t.PublishToastAsync(
                "warning", It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int?>()),
                Times.AtLeastOnce);
        });
    }

    [Fact]
    public async Task TheLowBalanceNoticeIsRaisedOnCrossingNotOnEverySpendBelowIt()
    {
        // Repeating it on every spend below the line turns a useful warning into wallpaper.
        await WithBudgetAsync(async (createContext, _) =>
        {
            var toasts = new Mock<IToastService>();
            var time = new FixedTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            var budget = CreateBudget(createContext(), time, toasts.Object);

            // Spend well past the threshold so several spends happen below it.
            for (var i = 0; i < 85; i++)
            {
                await budget.TryAcquireAsync(ApiKey, NzbKingAccessPurpose.Grab, $"book {i}");
            }

            toasts.Verify(t => t.PublishNotificationAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>()),
                Times.Once);
        });
    }

    [Fact]
    public async Task ABrokenToastServiceDoesNotBreakTheGrab()
    {
        // Reporting on a thing must not be able to take that thing down.
        await WithBudgetAsync(async (createContext, _) =>
        {
            var toasts = new Mock<IToastService>();
            toasts.Setup(t => t.PublishToastAsync(
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int?>()))
                .ThrowsAsync(new InvalidOperationException("hub is down"));
            toasts.Setup(t => t.PublishNotificationAsync(
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>()))
                .ThrowsAsync(new InvalidOperationException("hub is down"));

            var time = new FixedTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            var budget = CreateBudget(createContext(), time, toasts.Object);

            var spendable = NzbKingTokenPolicy.MaxTokens - NzbKingTokenPolicy.ReserveFloor;
            for (var i = 0; i < spendable; i++)
            {
                await budget.TryAcquireAsync(ApiKey, NzbKingAccessPurpose.Grab, $"book {i}");
            }

            var refused = await budget.TryAcquireAsync(ApiKey, NzbKingAccessPurpose.Grab, "one too many");

            Assert.False(refused.Granted);
            Assert.Contains("exhausted", refused.Reason, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public async Task TryAcquireFromPoolAsync_ChargesTheFullestKey()
    {
        await WithBudgetAsync(async (_, budget) =>
        {
            // Spend one key down so the keys are not equal, then let the pool choose.
            await budget.TryAcquireAsync("key-a", NzbKingAccessPurpose.Grab, "warm up");

            var pool = await budget.TryAcquireFromPoolAsync(
                ["key-a", "key-b"], NzbKingAccessPurpose.Grab, "a book");

            Assert.True(pool.Lease.Granted);
            Assert.Equal("key-b", pool.ApiKey);
            Assert.Equal(NzbKingKeyFingerprint.Compute("key-b"), pool.Lease.KeyFingerprint);
        });
    }

    [Fact]
    public async Task TryAcquireFromPoolAsync_KeepsThePoolLevelSoEveryKeyGoesOnEarning()
    {
        // The point of the pool. A refill is forfeit at the cap, so the pool regenerates
        // one token an hour per key *below* its cap; draining one key and parking the rest
        // at 100 would buy a burst and no throughput.
        await WithBudgetAsync(async (_, budget) =>
        {
            for (var spend = 0; spend < 9; spend++)
            {
                var pool = await budget.TryAcquireFromPoolAsync(
                    ["key-a", "key-b", "key-c"], NzbKingAccessPurpose.Grab, $"book {spend}");

                Assert.True(pool.Lease.Granted);
            }

            var statuses = await budget.GetPoolStatusAsync(["key-a", "key-b", "key-c"]);

            Assert.All(statuses, status => Assert.Equal(NzbKingTokenPolicy.MaxTokens - 3, status.EstimatedBalance));
        });
    }

    [Fact]
    public async Task TryAcquireFromPoolAsync_OneExhaustedKeyDoesNotRefuseWhatAnotherCanPay()
    {
        await WithBudgetAsync(async (_, budget) =>
        {
            var spendable = NzbKingTokenPolicy.MaxTokens - NzbKingTokenPolicy.ReserveFloor;
            for (var i = 0; i < spendable; i++)
            {
                await budget.TryAcquireAsync("spent", NzbKingAccessPurpose.Grab, $"book {i}");
            }

            Assert.False((await budget.TryAcquireAsync("spent", NzbKingAccessPurpose.Grab)).Granted);

            var pool = await budget.TryAcquireFromPoolAsync(
                ["spent", "fresh"], NzbKingAccessPurpose.Grab, "a book");

            Assert.True(pool.Lease.Granted);
            Assert.Equal("fresh", pool.ApiKey);
        });
    }

    [Fact]
    public async Task TryAcquireFromPoolAsync_SkipsAKeyNzbKingJustRefusedAndSpendsAnother()
    {
        await WithBudgetAsync(async (_, budget) =>
        {
            var lease = await budget.TryAcquireAsync("refused", NzbKingAccessPurpose.Grab, "a book");
            await budget.ReportOutcomeAsync(lease, 429);

            var pool = await budget.TryAcquireFromPoolAsync(
                ["refused", "live"], NzbKingAccessPurpose.Grab, "another");

            Assert.True(pool.Lease.Granted);
            Assert.Equal("live", pool.ApiKey);
        });
    }

    [Fact]
    public async Task TryAcquireFromPoolAsync_RefusesOnlyWhenNoKeyCanPay()
    {
        await WithBudgetAsync(async (_, budget) =>
        {
            var spendable = NzbKingTokenPolicy.MaxTokens - NzbKingTokenPolicy.ReserveFloor;
            foreach (var key in new[] { "key-a", "key-b" })
            {
                for (var i = 0; i < spendable; i++)
                {
                    await budget.TryAcquireAsync(key, NzbKingAccessPurpose.Grab, $"book {i}");
                }
            }

            var pool = await budget.TryAcquireFromPoolAsync(
                ["key-a", "key-b"], NzbKingAccessPurpose.Grab, "one too many");

            Assert.False(pool.Lease.Granted);
            Assert.Null(pool.ApiKey);
            Assert.Contains("exhausted", pool.Lease.Reason, StringComparison.OrdinalIgnoreCase);
            // The resolver reads this word to tell an exhausted budget from an index that
            // simply did not answer.
            Assert.Contains("budget", pool.Lease.Reason, StringComparison.OrdinalIgnoreCase);
            // A refusal is still a recorded attempt: something was asked for and declined.
            Assert.NotNull(pool.Lease.AccessId);
        });
    }

    [Fact]
    public async Task TryAcquireFromPoolAsync_CallsAPoolNzbKingRefusedEverywhereExhausted()
    {
        // Not deleted. Every key in the pool having nothing left is a wait, and saying so
        // is the difference between an operator waiting an hour and an operator going off
        // to request twenty-six new keys and solve twenty-six CAPTCHAs for nothing.
        await WithBudgetAsync(async (_, budget) =>
        {
            foreach (var key in new[] { "key-a", "key-b" })
            {
                var lease = await budget.TryAcquireAsync(key, NzbKingAccessPurpose.Grab, "a book");
                await budget.ReportOutcomeAsync(lease, 429);
            }

            var pool = await budget.TryAcquireFromPoolAsync(
                ["key-a", "key-b"], NzbKingAccessPurpose.Grab, "another");

            Assert.False(pool.Lease.Granted);
            Assert.Contains("exhausted", pool.Lease.Reason, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("deleted", pool.Lease.Reason ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public async Task TryAcquireFromPoolAsync_RecordsOneRefusalForADryPoolRatherThanOnePerKey()
    {
        // Measured on the installation: with the pool unable to pay, every request walked
        // all twenty-six keys and wrote a ledger row for each - 2,340 rows an hour, which
        // buried the spends either side of them and wrote a transaction per key for a
        // verdict already known. A key below the reserve cannot be helped by being asked,
        // because nothing raises a balance between the snapshot and the attempt.
        await WithBudgetAsync(async (createContext, budget) =>
        {
            var keys = Enumerable.Range(0, 6).Select(i => $"key-{i}").ToList();
            var spendable = NzbKingTokenPolicy.MaxTokens - NzbKingTokenPolicy.ReserveFloor;

            foreach (var key in keys)
            {
                for (var i = 0; i < spendable; i++)
                {
                    await budget.TryAcquireAsync(key, NzbKingAccessPurpose.Grab, $"book {i}");
                }
            }

            int RefusalCount(List<NzbKingApiAccess> rows) =>
                rows.Count(access => access.Outcome == NzbKingAccessOutcome.DeniedByBudget);

            await using var db = createContext();
            var before = RefusalCount(await db.NzbKingApiAccesses.AsNoTracking().ToListAsync());

            var pool = await budget.TryAcquireFromPoolAsync(keys, NzbKingAccessPurpose.Grab, "one too many");

            Assert.False(pool.Lease.Granted);

            await using var after = createContext();
            var added = RefusalCount(await after.NzbKingApiAccesses.AsNoTracking().ToListAsync()) - before;

            // One, not one per key - and still one rather than none, so the refusal keeps
            // the ledger row that says something was asked for and declined.
            Assert.Equal(1, added);
            Assert.NotNull(pool.Lease.AccessId);
        });
    }

    [Fact]
    public async Task TryAcquireFromPoolAsync_DoesNotInterruptUntilThePoolItselfCannotPay()
    {
        // Trying a spent key before a full one is the pool working. A toast for each of
        // those would report the pool doing its job as a failure to act on.
        await WithBudgetAsync(async (createContext, _) =>
        {
            var toasts = new Mock<IToastService>();
            var time = new FixedTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            var budget = CreateBudget(createContext(), time, toasts.Object);

            var spendable = NzbKingTokenPolicy.MaxTokens - NzbKingTokenPolicy.ReserveFloor;
            for (var i = 0; i < spendable; i++)
            {
                await budget.TryAcquireAsync("spent", NzbKingAccessPurpose.Grab, $"book {i}");
            }

            toasts.Invocations.Clear();

            var pool = await budget.TryAcquireFromPoolAsync(
                ["spent", "fresh"], NzbKingAccessPurpose.Grab, "a book");

            Assert.True(pool.Lease.Granted);
            toasts.Verify(t => t.PublishToastAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int?>()),
                Times.Never);
        });
    }

    [Fact]
    public async Task TryAcquireFromPoolAsync_TreatsOneKeyTwiceAsOneAllowance()
    {
        // Two indexers configured with the same key are one allowance. Offering it twice
        // would have the pool believe it had two.
        await WithBudgetAsync(async (_, budget) =>
        {
            var pool = await budget.TryAcquireFromPoolAsync(
                ["same", "same"], NzbKingAccessPurpose.Grab, "a book");

            Assert.True(pool.Lease.Granted);

            var statuses = await budget.GetPoolStatusAsync(["same", "same"]);

            Assert.Single(statuses);
            Assert.Equal(NzbKingTokenPolicy.MaxTokens - 1, statuses[0].EstimatedBalance);
        });
    }

    /// <summary>
    /// A ledger that reports a live key when asked, and a deleted one when spending.
    ///
    /// Stands in for the gap the pool genuinely has: the spend order reads the ledger a
    /// moment before the spend does, and nothing stops the key dying in between.
    /// </summary>
    private sealed class LedgerDeletedOnlyWhenSpending : INzbKingLedgerRepository
    {
        public Task<NzbKingKeyState?> GetByFingerprintAsync(string fingerprint, CancellationToken ct = default)
            => Task.FromResult<NzbKingKeyState?>(new NzbKingKeyState
            {
                KeyFingerprint = fingerprint,
                EstimatedBalance = NzbKingTokenPolicy.MaxTokens,
                LastRefillAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                CreatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            });

        public Task<NzbKingSpendResult> TrySpendAsync(
            string fingerprint,
            NzbKingAccessPurpose purpose,
            string? query,
            DateTime now,
            CancellationToken ct = default)
            => Task.FromResult(new NzbKingSpendResult(false, 0, now, 1, true));

        public Task<int> RecordOutcomeAsync(
            int accessId,
            string fingerprint,
            NzbKingAccessOutcome outcome,
            int httpStatus,
            DateTime now,
            CancellationToken ct = default) => Task.FromResult(0);

        public Task<bool> EnsureKeyAsync(string fingerprint, DateTime now, CancellationToken ct = default)
            => Task.FromResult(false);

        public Task<List<NzbKingKeyState>> GetKeysDueForKeepaliveAsync(DateTime now, CancellationToken ct = default)
            => Task.FromResult(new List<NzbKingKeyState>());

        public Task<List<NzbKingApiAccess>> GetRecentAccessAsync(
            string fingerprint,
            int limit,
            CancellationToken ct = default) => Task.FromResult(new List<NzbKingApiAccess>());
    }

    [Fact]
    public async Task TryAcquireFromPoolAsync_AKeyFoundRetiredWhileSpendingSaysSo()
    {
        // The snapshot said the key could pay and the spend found it retired. The
        // attempt's own verdict is what gets reported: the ranking read the ledger a
        // moment earlier, and this is the path by which a pool retired by an older build
        // is described as retired rather than as waiting for a refill.
        var toasts = new Mock<IToastService>();
        var budget = new NzbKingTokenBudget(
            new LedgerDeletedOnlyWhenSpending(),
            Mock.Of<IIndexerRepository>(),
            Mock.Of<IAppMetricsService>(),
            toasts.Object,
            new FixedTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)),
            Mock.Of<ILogger<NzbKingTokenBudget>>());

        var pool = await budget.TryAcquireFromPoolAsync(["key"], NzbKingAccessPurpose.Grab, "a book");

        Assert.False(pool.Lease.Granted);
        Assert.Contains("retired", pool.Lease.Reason, StringComparison.OrdinalIgnoreCase);
        toasts.Verify(t => t.PublishToastAsync(
            "warning", It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int?>()),
            Times.Once);
    }

    [Fact]
    public async Task TryAcquireFromPoolAsync_WithoutAnyKeyIsRefusedAndSpendsNothing()
    {
        await WithBudgetAsync(async (_, budget) =>
        {
            var pool = await budget.TryAcquireFromPoolAsync(
                ["", "   "], NzbKingAccessPurpose.Grab, "a book");

            Assert.False(pool.Lease.Granted);
            Assert.Null(pool.ApiKey);
            Assert.Null(pool.Lease.AccessId);
        });
    }

    [Fact]
    public async Task GetPoolStatusAsync_ReportsAConfiguredKeyTheLedgerHasNeverSeenAsFull()
    {
        // NZBKing issued it with its whole allowance and nothing has spent any of it.
        // Omitting it would understate the pool by an entire key.
        await WithBudgetAsync(async (_, budget) =>
        {
            await budget.TryAcquireAsync("used", NzbKingAccessPurpose.Grab, "a book");

            var statuses = await budget.GetPoolStatusAsync(["used", "never-used"]);

            Assert.Equal(2, statuses.Count);
            // Spend order: the untouched key is the fullest, so it comes first.
            Assert.Equal(NzbKingTokenPolicy.MaxTokens, statuses[0].EstimatedBalance);
            Assert.Equal(NzbKingTokenPolicy.MaxTokens - 1, statuses[1].EstimatedBalance);
        });
    }

    [Fact]
    public async Task TryAcquireAsync_ManyCallersEachReceiveTheirOwnToken()
    {
        // Each caller must come away with a distinct post-spend balance, and the ledger
        // must agree with how many were granted.
        //
        // Caveat, deliberately recorded: this does NOT prove the spend is atomic under a
        // genuine interleaving. Removing the transaction from TrySpendAsync leaves this
        // test green, because SQLite serialises these writers and the callers never
        // actually overlap. A real lost update would drift the estimate one token high,
        // which is part of why ReserveFloor exists.
        await WithBudgetAsync(async (createContext, _) =>
        {
            const int callers = 8;
            var time = new FixedTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

            var leases = await Task.WhenAll(Enumerable.Range(0, callers).Select(async i =>
            {
                var budget = CreateBudget(createContext(), time);
                return await budget.TryAcquireAsync(ApiKey, NzbKingAccessPurpose.Grab, $"book {i}");
            }));

            var granted = leases.Where(lease => lease.Granted).ToList();
            var balances = granted.Select(lease => lease.BalanceAfter).ToList();

            // Two callers reporting the same post-spend balance would mean a token was
            // handed out twice.
            Assert.Equal(balances.Count, balances.Distinct().Count());

            await using var db = createContext();
            var state = await db.NzbKingKeyStates.AsNoTracking().SingleAsync();
            Assert.Equal(NzbKingTokenPolicy.MaxTokens - granted.Count, state.EstimatedBalance);
        });
    }
}
