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
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Listenarr.Infrastructure.Persistence.Repositories
{
    public class EfNzbKingLedgerRepository : INzbKingLedgerRepository
    {
        private readonly ListenArrDbContext _db;

        public EfNzbKingLedgerRepository(ListenArrDbContext db)
        {
            _db = db ?? throw new ArgumentNullException(nameof(db));
        }

        public async Task<NzbKingKeyState?> GetByFingerprintAsync(string fingerprint, CancellationToken ct = default)
        {
            return await _db.NzbKingKeyStates
                .AsNoTracking()
                .FirstOrDefaultAsync(state => state.KeyFingerprint == fingerprint, ct);
        }

        public async Task<NzbKingSpendResult> TrySpendAsync(
            string fingerprint,
            NzbKingAccessPurpose purpose,
            string? query,
            DateTime now,
            CancellationToken ct = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fingerprint);

            // Accrue, decide and deduct inside one transaction. Two grabs racing here would
            // otherwise both read the pre-deduction balance, both consider themselves within
            // the reserve, and together spend past it — which is exactly how the key gets
            // deleted. SQLite serialises writers, so the transaction is sufficient.
            //
            // The in-memory provider used by parts of the test harness supports neither
            // transactions nor concurrent writers, so there is nothing to guard there.
            //
            // Note this is defence in depth rather than a proven guarantee: EF opens a
            // deferred transaction, so a read-then-write interleaving could in principle
            // still lose an update. The consequence is bounded — the estimate drifts one
            // token high, which NzbKingTokenPolicy.ReserveFloor exists to absorb. Making
            // it airtight would mean a compare-and-swap update, which the in-memory
            // provider cannot express.
            await using var transaction = _db.Database.IsRelational()
                ? await _db.Database.BeginTransactionAsync(ct)
                : null;

            var state = await _db.NzbKingKeyStates
                .FirstOrDefaultAsync(s => s.KeyFingerprint == fingerprint, ct);

            if (state == null)
            {
                // First sighting of this key. NZBKing issues 100 tokens with a new key, so
                // that is the only defensible starting estimate — a key that was not freshly
                // issued will read high until a 429 corrects us.
                state = new NzbKingKeyState
                {
                    KeyFingerprint = fingerprint,
                    EstimatedBalance = NzbKingTokenPolicy.MaxTokens,
                    LastRefillAt = now,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                _db.NzbKingKeyStates.Add(state);
            }

            if (state.KeyDeletedAt.HasValue)
            {
                var refusal = await LogAsync(
                    fingerprint, purpose, query, NzbKingAccessOutcome.KeyDeleted, null, 0, now, ct);
                await CommitIfPresentAsync(transaction, ct);
                return new NzbKingSpendResult(false, 0, state.LastRefillAt, refusal, KeyDeleted: true);
            }

            var accrued = NzbKingTokenPolicy.Accrue(state.EstimatedBalance, state.LastRefillAt, now);
            state.EstimatedBalance = accrued.Balance;
            state.LastRefillAt = accrued.RefillAnchor;

            if (!NzbKingTokenPolicy.CanSpend(accrued.Balance))
            {
                state.UpdatedAt = now;
                var denialId = await LogAsync(
                    fingerprint, purpose, query, NzbKingAccessOutcome.DeniedByBudget, null, accrued.Balance, now, ct);
                await CommitIfPresentAsync(transaction, ct);
                return new NzbKingSpendResult(false, accrued.Balance, accrued.RefillAnchor, denialId, KeyDeleted: false);
            }

            state.EstimatedBalance = accrued.Balance - 1;
            state.UpdatedAt = now;

            var accessId = await LogAsync(
                fingerprint, purpose, query, NzbKingAccessOutcome.Spent, null, state.EstimatedBalance, now, ct);
            await CommitIfPresentAsync(transaction, ct);

            return new NzbKingSpendResult(true, state.EstimatedBalance, accrued.RefillAnchor, accessId, KeyDeleted: false);
        }

        public async Task<int> RecordOutcomeAsync(
            int accessId,
            string fingerprint,
            NzbKingAccessOutcome outcome,
            int httpStatus,
            DateTime now,
            CancellationToken ct = default)
        {
            var access = await _db.NzbKingApiAccesses.FindAsync(new object[] { accessId }, ct);
            if (access != null)
            {
                access.Outcome = outcome;
                access.HttpStatus = httpStatus;
            }

            var state = await _db.NzbKingKeyStates
                .FirstOrDefaultAsync(s => s.KeyFingerprint == fingerprint, ct);

            if (state != null)
            {
                if (outcome == NzbKingAccessOutcome.Exhausted)
                {
                    // NZBKing refused, so the real count is zero however high the estimate
                    // read - every refusal measured here arrived with twenty to forty
                    // tokens still on the books. The anchor moves to now with it: left
                    // where it was, accrual would hand back every hour since as though the
                    // refusal had never happened, and the next request would spend a token
                    // NZBKing does not have.
                    state.EstimatedBalance = 0;
                    state.LastRefillAt = now;

                    // And rest the key for longer with each refusal in a row. A flat wait
                    // asks again on the same schedule and is refused the same way: measured
                    // 2026-11-19, a hundred drained keys produced about sixteen refusals an
                    // hour, every hour, with 813,515 requests turned away in between.
                    state.ConsecutiveRefusals += 1;
                    state.RetryAfter = now + NzbKingTokenPolicy.BackoffFor(state.ConsecutiveRefusals);

                    // Stamped once, at the start of the run, so the span is how long the
                    // key has really been refusing rather than how recently it was asked.
                    state.RefusingSince ??= now;
                }
                else if (outcome == NzbKingAccessOutcome.Spent)
                {
                    state.LastSuccessfulUseAt = now;

                    // One accepted query says the key is answering again, so the rest ends
                    // and the next refusal starts counting from one rather than from where
                    // the last run of them left off.
                    state.ConsecutiveRefusals = 0;
                    state.RetryAfter = null;
                    state.RefusingSince = null;

                    // A key that answers is not a key that is gone. This is the way back
                    // for a pool retired by the old reading of a 429, and it needs no
                    // operator to notice: one accepted query is proof enough.
                    state.KeyDeletedAt = null;
                }
                else if (outcome == NzbKingAccessOutcome.KeyDeleted)
                {
                    // Nothing reports this any more. Honoured for a row written by a build
                    // that did, so replaying one cannot be worse than it was.
                    state.KeyDeletedAt = now;
                    state.EstimatedBalance = 0;
                }

                state.UpdatedAt = now;
            }

            await _db.SaveChangesAsync(ct);
            return state?.ConsecutiveRefusals ?? 0;
        }

        public async Task<bool> EnsureKeyAsync(string fingerprint, DateTime now, CancellationToken ct = default)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fingerprint);

            // Same transaction as a spend, for the same reason: nothing stops a grab
            // recording this key at the moment the keepalive registers it, and two rows for
            // one key would have the pool believe it had two allowances. There is no unique
            // index to fall back on.
            await using var transaction = _db.Database.IsRelational()
                ? await _db.Database.BeginTransactionAsync(ct)
                : null;

            if (await _db.NzbKingKeyStates.AnyAsync(state => state.KeyFingerprint == fingerprint, ct))
            {
                await CommitIfPresentAsync(transaction, ct);
                return false;
            }

            // A full allowance is the only defensible estimate, exactly as on a first
            // spend: NZBKing issues 100 tokens with a key, and a key that was not freshly
            // issued reads high until a 429 corrects us.
            _db.NzbKingKeyStates.Add(new NzbKingKeyState
            {
                KeyFingerprint = fingerprint,
                EstimatedBalance = NzbKingTokenPolicy.MaxTokens,
                LastRefillAt = now,
                CreatedAt = now,
                UpdatedAt = now
            });

            await _db.SaveChangesAsync(ct);
            await CommitIfPresentAsync(transaction, ct);
            return true;
        }

        public async Task<List<NzbKingKeyState>> GetKeysDueForKeepaliveAsync(DateTime now, CancellationToken ct = default)
        {
            var cutoff = now - NzbKingTokenPolicy.KeepaliveAfter;

            return await _db.NzbKingKeyStates
                .AsNoTracking()
                .Where(state => state.KeyDeletedAt == null
                    && (state.LastSuccessfulUseAt ?? state.CreatedAt) <= cutoff)
                .ToListAsync(ct);
        }

        public async Task<List<NzbKingApiAccess>> GetRecentAccessAsync(
            string fingerprint,
            int limit,
            CancellationToken ct = default)
        {
            if (limit <= 0)
            {
                return [];
            }

            return await _db.NzbKingApiAccesses
                .AsNoTracking()
                .Where(access => access.KeyFingerprint == fingerprint)
                .OrderByDescending(access => access.AttemptedAt)
                .ThenByDescending(access => access.Id)
                .Take(limit)
                .ToListAsync(ct);
        }

        private async Task<int> LogAsync(
            string fingerprint,
            NzbKingAccessPurpose purpose,
            string? query,
            NzbKingAccessOutcome outcome,
            int? httpStatus,
            int balanceAfter,
            DateTime now,
            CancellationToken ct)
        {
            var access = new NzbKingApiAccess
            {
                KeyFingerprint = fingerprint,
                AttemptedAt = now,
                Purpose = purpose,
                Outcome = outcome,
                Query = Truncate(query),
                HttpStatus = httpStatus,
                BalanceAfter = balanceAfter
            };

            _db.NzbKingApiAccesses.Add(access);
            await _db.SaveChangesAsync(ct);
            return access.Id;
        }

        private static async Task CommitIfPresentAsync(IDbContextTransaction? transaction, CancellationToken ct)
        {
            if (transaction != null)
            {
                await transaction.CommitAsync(ct);
            }
        }

        private static string? Truncate(string? query)
            => query != null && query.Length > 512 ? query[..512] : query;
    }
}
