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
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.Search.NzbKing
{
    /// <summary>
    /// Outcome of a metered NZBKing request.
    /// </summary>
    /// <param name="Succeeded">Whether a response body was obtained.</param>
    /// <param name="Body">Response content, when the request was made and succeeded.</param>
    /// <param name="Reason">Why nothing was fetched, for surfacing to an operator.</param>
    /// <param name="Refused">
    /// NZBKing answered 429: this one key has nothing to spend. A property of the key,
    /// not of the pool or of the release, so a caller holding other keys can ask one of
    /// them instead.
    /// </param>
    public sealed record NzbKingApiResult(
        bool Succeeded, string? Body, string? Reason, bool Refused = false);

    /// <summary>
    /// The only route to NZBKing's API.
    ///
    /// Every request costs a token from a small, self-deleting allowance, so nothing here
    /// runs without first acquiring a lease from <see cref="INzbKingTokenBudget"/>. Callers
    /// must not construct their own requests to NZBKing; the budget can only protect the
    /// key if it sees every call.
    /// </summary>
    public class NzbKingApiClient
    {
        private const string SearchFeedPath = "https://nzbking.com/rss/search/";

        private readonly HttpClient _httpClient;
        private readonly INzbKingTokenBudget _budget;
        private readonly ILogger<NzbKingApiClient> _logger;

        public NzbKingApiClient(
            HttpClient httpClient,
            INzbKingTokenBudget budget,
            ILogger<NzbKingApiClient> logger)
        {
            _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
            _budget = budget ?? throw new ArgumentNullException(nameof(budget));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        /// <summary>
        /// Runs one budgeted search charged to one named key.
        /// Returns without contacting NZBKing when the budget refuses.
        ///
        /// For the caller that means a particular key - the keepalive, which exists to
        /// touch one idle key and would do nothing for it by spending another's token.
        /// Everything else has a pool and wants <see cref="SearchFromPoolAsync"/>.
        /// </summary>
        public async Task<NzbKingApiResult> SearchAsync(
            string apiKey,
            string query,
            NzbKingAccessPurpose purpose,
            CancellationToken ct = default)
        {
            var lease = await _budget.TryAcquireAsync(apiKey, purpose, query, ct);
            if (!lease.Granted)
            {
                return new NzbKingApiResult(false, null, lease.Reason);
            }

            return await ExecuteAsync(apiKey, lease, query, ct);
        }

        /// <summary>
        /// Runs one budgeted search against whichever configured key can best afford it.
        ///
        /// A pool is several independent allowances, so one exhausted key is not a reason
        /// to give up on the search; the budget picks and charges exactly one of them.
        /// </summary>
        public async Task<NzbKingApiResult> SearchFromPoolAsync(
            IReadOnlyList<string> apiKeys,
            string query,
            NzbKingAccessPurpose purpose,
            CancellationToken ct = default)
        {
            // A refusal is one key's answer, not the pool's. Until now a single 429 failed
            // the whole search even with ninety-nine other keys in hand - and because the
            // local estimate drifts high, picking a key NZBKing will refuse is the ordinary
            // case rather than the rare one, so a book could be given up on without any key
            // that could have answered ever being asked.
            //
            // Bounded, because the point is to survive an unlucky pick and not to walk the
            // pool: each attempt is a real request, and a search worth two of them is not
            // worth a hundred.
            //
            // Two rather than three. A refusal is the one thing that might retire a key -
            // the same 429 answers a spent key and a key NZBKing has never heard of, which
            // was measured here by asking with a made-up one - so when every key is
            // refusing, a fall-through multiplies exactly the signal that is dangerous.
            // One retry still covers the case this exists for, an estimate that drifted
            // high on a single key.
            const int MaxKeysPerSearch = 2;

            var remaining = apiKeys.ToList();
            NzbKingApiResult? refusal = null;

            for (var attempt = 0; attempt < MaxKeysPerSearch && remaining.Count > 0; attempt++)
            {
                ct.ThrowIfCancellationRequested();

                var pool = await _budget.TryAcquireFromPoolAsync(remaining, purpose, query, ct);
                if (!pool.Lease.Granted || pool.ApiKey is not { Length: > 0 } apiKey)
                {
                    // Nothing left that could pay. The refusal already seen is the more
                    // useful answer, because it says NZBKing spoke rather than that we
                    // declined to ask.
                    return refusal ?? new NzbKingApiResult(false, null, pool.Lease.Reason);
                }

                var result = await ExecuteAsync(apiKey, pool.Lease, query, ct);
                if (!result.Refused)
                {
                    return result;
                }

                // That key is spent and has just been rested by ReportOutcomeAsync. Drop it
                // explicitly too, so this loop cannot pick it again whatever the budget
                // decides to do with it.
                refusal = result;
                remaining.Remove(apiKey);
            }

            return refusal ?? new NzbKingApiResult(
                false, null, "Every key tried for this search was refused by NZBKing.");
        }

        /// <summary>
        /// Issues the request a granted lease has already paid for, and reconciles the
        /// spend however it ends.
        /// </summary>
        private async Task<NzbKingApiResult> ExecuteAsync(
            string apiKey,
            NzbKingTokenLease lease,
            string query,
            CancellationToken ct)
        {
            var uri = new Uri(QueryHelpers.AddQueryString(
                SearchFeedPath,
                new Dictionary<string, string?> { ["q"] = query, ["key"] = apiKey }));

            var status = 0;
            try
            {
                var (response, _) = await OutboundRequestSecurity.SendWithValidatedRedirectsAsync(
                    target => new HttpRequestMessage(HttpMethod.Get, target),
                    uri,
                    _httpClient,
                    _logger,
                    cancellationToken: ct);

                using (response)
                {
                    status = (int)response.StatusCode;
                    if (!response.IsSuccessStatusCode)
                    {
                        return new NzbKingApiResult(false, null,
                            status == 429
                                ? "NZBKing refused the request (429): this key's allowance is spent. "
                                  + "One token returns per key per hour."
                                : $"NZBKing returned HTTP {status}.",
                            Refused: status == 429);
                    }

                    var body = await response.Content.ReadAsStringAsync(ct);
                    return new NzbKingApiResult(true, body, null);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "NZBKing request failed for query {Query}", query);
                return new NzbKingApiResult(false, null, $"NZBKing request failed: {ex.Message}");
            }
            finally
            {
                // Reconcile the spend even on failure: the token is gone either way, and a
                // 429 here is how we learn the key's real balance has reached zero.
                await _budget.ReportOutcomeAsync(lease, status, ct);
            }
        }
    }
}
