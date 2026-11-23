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

namespace Listenarr.Infrastructure.Search.NzbKing
{
    /// <summary>
    /// Reading the pool: what each key is estimated to hold, and which of them may be
    /// asked right now.
    ///
    /// <para>
    /// Its own file because the main one is at the size the architecture test allows, and
    /// because this is a separable idea: spending a token and reporting how one ended are
    /// one concern, and answering "what is in the pool" is another.
    /// </para>
    /// </summary>
    public partial class NzbKingTokenBudget
    {
        public async Task<NzbKingKeyStatus?> GetStatusAsync(string apiKey, CancellationToken ct = default)
        {
            var fingerprint = NzbKingKeyFingerprint.Compute(apiKey);
            if (fingerprint == null)
            {
                return null;
            }

            var state = await _ledger.GetByFingerprintAsync(fingerprint, ct);
            if (state == null)
            {
                return null;
            }

            return StatusOf(state);
        }


        public async Task<IReadOnlyList<NzbKingKeyStatus>> GetConfiguredPoolStatusAsync(
            CancellationToken ct = default)
        {
            var keys = await NzbKingConfiguredKeys.CollectAsync(_indexers, ct);
            return keys.Count == 0 ? [] : await GetPoolStatusAsync(keys, ct);
        }

        public async Task<IReadOnlyList<NzbKingKeyStatus>> GetPoolStatusAsync(
            IReadOnlyList<string> apiKeys,
            CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(apiKeys);

            var keysByFingerprint = FingerprintPool(apiKeys);
            if (keysByFingerprint.Count == 0)
            {
                return [];
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var statuses = new Dictionary<string, NzbKingKeyStatus>(StringComparer.Ordinal);
            var members = new List<NzbKingPoolMember>();

            foreach (var fingerprint in keysByFingerprint.Keys)
            {
                ct.ThrowIfCancellationRequested();

                var state = await _ledger.GetByFingerprintAsync(fingerprint, ct);

                // A configured key the ledger has never seen is full: NZBKing issued it
                // with its whole allowance and nothing here has spent any of it. Reporting
                // it as absent would understate the pool by an entire key.
                var status = state == null
                    ? new NzbKingKeyStatus(
                        fingerprint,
                        NzbKingTokenPolicy.MaxTokens,
                        NzbKingTokenPolicy.NextRefillAt(now),
                        null,
                        false)
                    : StatusOf(state);

                statuses[fingerprint] = status;
                members.Add(new NzbKingPoolMember(fingerprint, status.EstimatedBalance, status.KeyDeleted));
            }

            return NzbKingKeyPool.SpendOrder(members)
                .Select(member => statuses[member.Fingerprint])
                .ToList();
        }

        private NzbKingKeyStatus StatusOf(NzbKingKeyState state)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var accrued = NzbKingTokenPolicy.Accrue(
                state.EstimatedBalance, state.LastRefillAt, now,
                refusedSinceLastSuccess: state.ConsecutiveRefusals > 0);

            return new NzbKingKeyStatus(
                state.KeyFingerprint,
                accrued.Balance,
                NzbKingTokenPolicy.NextRefillAt(accrued.RefillAnchor),
                state.LastSuccessfulUseAt,
                state.KeyDeletedAt.HasValue,
                state.ConsecutiveRefusals,
                state.RetryAfter,
                NzbKingTokenPolicy.NeedsAttention(
                    state.ConsecutiveRefusals,
                    everUsed: !NzbKingTokenPolicy.NeverUsed(state.LastSuccessfulUseAt)),
                NzbKingTokenPolicy.IsRetired(state.ConsecutiveRefusals, state.RefusingSince, now));
        }

        /// <summary>
        /// Fingerprint to key for a pool, which is also what collapses duplicates: two
        /// indexers configured with one key are one allowance, and offering it twice would
        /// have the pool believe otherwise.
        /// </summary>
        private static Dictionary<string, string> FingerprintPool(IReadOnlyList<string> apiKeys)
        {
            var keysByFingerprint = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var apiKey in apiKeys)
            {
                if (NzbKingKeyFingerprint.Compute(apiKey) is { Length: > 0 } fingerprint)
                {
                    keysByFingerprint.TryAdd(fingerprint, apiKey.Trim());
                }
            }

            return keysByFingerprint;
        }

        /// <summary>
        /// Current standing of every key, refills accrued, for the spend order to rank.
        /// </summary>
        private async Task<IReadOnlyList<NzbKingPoolMember>> LoadMembersAsync(
            IEnumerable<string> fingerprints,
            CancellationToken ct)
        {
            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var members = new List<NzbKingPoolMember>();

            foreach (var fingerprint in fingerprints)
            {
                ct.ThrowIfCancellationRequested();

                var state = await _ledger.GetByFingerprintAsync(fingerprint, ct);
                if (state == null)
                {
                    // A key the ledger has never seen is full, so it ranks first and the
                    // next grab charges it. That is worth having: the keepalive can only
                    // touch keys the ledger knows about, so a key that is never spent is
                    // also a key that is never kept alive, and NZBKing deletes it after a
                    // month. Ranking it first means a configured key earns its row at the
                    // first opportunity rather than quietly lapsing.
                    members.Add(new NzbKingPoolMember(fingerprint, NzbKingTokenPolicy.MaxTokens, false));
                    continue;
                }

                var accrued = NzbKingTokenPolicy.Accrue(
                state.EstimatedBalance, state.LastRefillAt, now,
                refusedSinceLastSuccess: state.ConsecutiveRefusals > 0);
                members.Add(new NzbKingPoolMember(
                    fingerprint,
                    accrued.Balance,
                    state.KeyDeletedAt.HasValue,
                    NzbKingTokenPolicy.IsResting(state.RetryAfter, now),
                    NzbKingTokenPolicy.IsRetired(state.ConsecutiveRefusals, state.RefusingSince, now)));
            }

            return members;
        }
    }
}
