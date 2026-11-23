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
namespace Listenarr.Application.Search.Contracts
{
    /// <summary>
    /// Permission to make exactly one NZBKing request.
    ///
    /// A granted lease means a token has already been deducted and the attempt logged,
    /// so the request may proceed. A refused lease means nothing was spent and no request
    /// should be made.
    /// </summary>
    /// <param name="Granted">Whether the caller may issue its request.</param>
    /// <param name="KeyFingerprint">Ledger identity of the key this lease draws on.</param>
    /// <param name="BalanceAfter">Estimated balance once this lease is accounted for.</param>
    /// <param name="NextRefillAt">When the next token is expected to land.</param>
    /// <param name="AccessId">Ledger row to reconcile once the request finishes.</param>
    /// <param name="Reason">Operator-facing explanation, populated when refused.</param>
    public sealed record NzbKingTokenLease(
        bool Granted,
        string KeyFingerprint,
        int BalanceAfter,
        DateTime NextRefillAt,
        int? AccessId,
        string? Reason);

    /// <summary>
    /// Ledger state for one key, for reporting to an operator.
    /// </summary>
    /// <remarks>
    /// ConsecutiveRefusals counts refusals in a row and is cleared by any accepted query.
    /// RetryAfter, while it is in the future, means the key is resting and will not be
    /// asked - a wait, not a verdict, because nothing here retires a key. NeedsAttention
    /// means it has been refused across a span no ordinary allowance covers, so it is
    /// likelier revoked than empty and worth replacing; the pool keeps trying it anyway.
    /// Retired means it has been refused for days across a backoff at its cap, so it is no
    /// longer offered at all - dropped from selection, never deleted, and still held by
    /// the operator to put back.
    /// </remarks>
    public sealed record NzbKingKeyStatus(
        string KeyFingerprint,
        int EstimatedBalance,
        DateTime NextRefillAt,
        DateTime? LastSuccessfulUseAt,
        bool KeyDeleted,
        int ConsecutiveRefusals = 0,
        DateTime? RetryAfter = null,
        bool NeedsAttention = false,
        bool Retired = false);

    /// <summary>
    /// A lease drawn from a pool of keys, together with the key it was charged to.
    ///
    /// The key comes back because only the caller knows how to use it and the pool chose
    /// it: asking for the status of every key again to work out which one was picked
    /// would be a guess. It is deliberately not a field on
    /// <see cref="NzbKingTokenLease"/>, which is logged and reported on - a lease carries
    /// a fingerprint precisely so it can be written down safely.
    /// </summary>
    /// <param name="Lease">The lease, granted or refused.</param>
    /// <param name="ApiKey">The key to use, or null when nothing was granted.</param>
    public sealed record NzbKingPoolLease(NzbKingTokenLease Lease, string? ApiKey);

    /// <summary>
    /// Meters access to NZBKing's API so its token allowance is never exhausted.
    ///
    /// NZBKing deletes a key whose balance reaches zero, and only a human solving a
    /// CAPTCHA can replace it. Every call to NZBKing must therefore acquire a lease
    /// first; refused means the request does not happen.
    /// </summary>
    public interface INzbKingTokenBudget
    {
        /// <summary>
        /// Attempts to reserve one token, recording the attempt either way.
        /// Never throws for an exhausted budget — inspect <see cref="NzbKingTokenLease.Granted"/>.
        /// </summary>
        Task<NzbKingTokenLease> TryAcquireAsync(
            string apiKey,
            NzbKingAccessPurpose purpose,
            string? query = null,
            CancellationToken ct = default);

        /// <summary>
        /// Attempts to reserve one token from whichever of <paramref name="apiKeys"/> can
        /// best afford it, recording the attempt either way.
        ///
        /// Each key NZBKing issues has its own allowance, so a pool is several allowances
        /// and one of them has to be chosen; see <see cref="NzbKing.NzbKingKeyPool"/> for
        /// which and why. Refused only when no key in the pool could pay, so a single
        /// exhausted or retired key does not refuse a request the others can serve.
        /// </summary>
        Task<NzbKingPoolLease> TryAcquireFromPoolAsync(
            IReadOnlyList<string> apiKeys,
            NzbKingAccessPurpose purpose,
            string? query = null,
            CancellationToken ct = default);

        /// <summary>
        /// Reconciles a granted lease with what NZBKing actually returned. A 429 means the
        /// key's allowance is spent, which corrects the local estimate to zero rather than
        /// writing the key off: the same status answers an unknown key and a spent one, so
        /// it cannot be read as the key being gone.
        /// </summary>
        Task ReportOutcomeAsync(
            NzbKingTokenLease lease,
            int httpStatus,
            CancellationToken ct = default);

        /// <summary>
        /// Current estimated state for a key, or null if it has never been used.
        /// </summary>
        Task<NzbKingKeyStatus?> GetStatusAsync(string apiKey, CancellationToken ct = default);

        /// <summary>
        /// Current estimated state for every key in a pool, in the order they would be
        /// spent, so a report reads as the pool rather than as one arbitrary key.
        ///
        /// A key the ledger has never seen is reported at its full allowance rather than
        /// omitted: it is configured and spendable, which is the thing being reported.
        /// </summary>
        Task<IReadOnlyList<NzbKingKeyStatus>> GetPoolStatusAsync(
            IReadOnlyList<string> apiKeys,
            CancellationToken ct = default);

        /// <summary>
        /// The same, for every key the installation has configured, without the caller
        /// having to know where keys are kept. A page reporting the budget should not
        /// have to assemble the pool first - that is how the key-collecting belongs to
        /// one place and stays there.
        /// </summary>
        Task<IReadOnlyList<NzbKingKeyStatus>> GetConfiguredPoolStatusAsync(
            CancellationToken ct = default);
    }
}
