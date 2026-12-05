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
using Listenarr.Application.Search.AbookLink;
using Listenarr.Application.Search.NzbKing;
using Listenarr.Infrastructure.Search.NzbKing;
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.Search.AbookLink
{
    /// <summary>
    /// Searches abook.link and parses what it finds.
    ///
    /// Every hit the search returns is a candidate: the first few are opened for their
    /// NFO, and the rest are read from their title line, which names the author, the
    /// series and the book. One question costs one request and a handful, and the
    /// fiftieth hit is still considered rather than thrown away unseen.
    ///
    /// Topics are fetched one at a time rather than in parallel: this is somebody's forum,
    /// and a burst of concurrent requests for a single search is the kind of traffic that
    /// gets an account noticed.
    /// </summary>
    public class AbookLinkBrowser : IAbookLinkBrowser
    {
        private readonly AbookLinkClient _client;
        private readonly AbookLinkSession _session;
        private readonly IIndexerRepository _indexers;
        private readonly ISecretProtector _secrets;
        private readonly INzbKingTokenBudget _budget;
        private readonly INzbKingLedgerRepository _ledger;
        private readonly ILogger<AbookLinkBrowser> _logger;
        private readonly TimeProvider _time;

        /// <summary>Topics SMF shows on one board page, which is what addresses the next one.</summary>
        private const int TopicsPerBoardPage = 20;

        private const string NotConfigured =
            "No abook.link source is configured. Add a username and password in its settings.";

        public AbookSite Site => AbookSite.Old;

        public AbookLinkBrowser(
            AbookLinkClient client,
            AbookLinkSession session,
            IIndexerRepository indexers,
            ISecretProtector secrets,
            INzbKingTokenBudget budget,
            INzbKingLedgerRepository ledger,
            ILogger<AbookLinkBrowser> logger,
            TimeProvider? timeProvider = null)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
            _session = session ?? throw new ArgumentNullException(nameof(session));
            _indexers = indexers ?? throw new ArgumentNullException(nameof(indexers));
            _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
            _budget = budget ?? throw new ArgumentNullException(nameof(budget));
            _ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
            _time = timeProvider ?? TimeProvider.System;
        }

        public async Task<AbookListingResult<AbookBoard>> ListBoardsAsync(CancellationToken ct = default)
        {
            var credentials = await ResolveCredentialsAsync(ct);
            if (credentials is null || !credentials.HasAnything)
            {
                return AbookListingResult<AbookBoard>.Failed(NotConfigured);
            }

            var response = await WithSessionAsync(credentials, cookie => _client.GetBoardIndexAsync(cookie, ct), ct);
            return response.Succeeded
                ? new AbookListingResult<AbookBoard>(true, AbookBoardIndexParser.Parse(response.Body), null)
                : AbookListingResult<AbookBoard>.Failed(response.Reason ?? "abook.link's board list could not be read.");
        }

        public async Task<AbookListingResult<AbookTopicListing>> BoardTopicsAsync(
            string boardId,
            int page,
            CancellationToken ct = default)
        {
            var credentials = await ResolveCredentialsAsync(ct);
            if (credentials is null || !credentials.HasAnything)
            {
                return AbookListingResult<AbookTopicListing>.Failed(NotConfigured);
            }

            // SMF counts pages by the first topic on them. Twenty a page is what this
            // forum shows; a board that showed more would be read with an overlap, which
            // the cache absorbs, rather than with a gap.
            var start = Math.Max(0, page - 1) * TopicsPerBoardPage;
            var response = await WithSessionAsync(
                credentials, cookie => _client.GetBoardAsync(cookie, boardId, start, ct), ct);
            if (!response.Succeeded)
            {
                return AbookListingResult<AbookTopicListing>.Failed(
                    response.Reason ?? $"abook.link board {boardId} could not be read.");
            }

            var topics = AbookTopicListParser.ParseBoard(response.Body, boardId, _time.GetUtcNow().UtcDateTime);
            return new AbookListingResult<AbookTopicListing>(true, topics, null);
        }

        public async Task<AbookBrowseResult> SearchAsync(string query, int inspect, CancellationToken ct = default)
        {
            var credentials = await ResolveCredentialsAsync(ct);
            if (credentials is null || !credentials.HasAnything)
            {
                return Failed(NotConfigured);
            }

            var response = await WithSessionAsync(credentials,
                cookie => _client.SearchAsync(cookie, query, ct), ct);

            if (!response.Succeeded)
            {
                return Failed(response.Reason ?? "abook.link search failed.");
            }

            var hits = AbookSearchResultParser.Parse(response.Body);
            var report = new AbookParseReport();
            var candidates = new List<AbookCandidate>();

            var inspected = 0;
            foreach (var hit in hits)
            {
                ct.ThrowIfCancellationRequested();

                // The first few are opened, because their NFO carries what the result
                // list cannot: the size, the format, the file count. The rest are judged
                // from their title line, which already reads
                // "Author - Series NN - Title (Year)".
                //
                // Every hit past the limit used to be dropped, so a search answering with
                // fifty topics was judged on fifteen and a book sitting at sixteen read as
                // "no release exists". Opening all fifty is not the answer either: that is
                // fifty requests to somebody's forum to settle one question.
                if (inspected >= inspect)
                {
                    var fromTitle = AbookPostParser.FromTopicTitle(hit.Title);
                    report.Add(hit.TopicId.ToString(), fromTitle);
                    candidates.Add(new AbookCandidate(hit.TopicId, hit.Title, fromTitle));
                    continue;
                }

                var topic = await WithSessionAsync(credentials,
                    cookie => _client.GetTopicAsync(cookie, hit.TopicId, ct), ct);
                if (!topic.Succeeded)
                {
                    _logger.LogDebug("Could not read topic {TopicId}: {Reason}", hit.TopicId, topic.Reason);
                    continue;
                }

                inspected++;
                var post = AbookPostParser.Parse(AbookPostHtml.ToText(AbookPostHtml.FirstPost(topic.Body)), hit.Title);
                report.Add(hit.TopicId.ToString(), post);
                candidates.Add(new AbookCandidate(hit.TopicId, hit.Title, post));
            }

            return new AbookBrowseResult(true, hits.Count, candidates, report, null);
        }

        public async Task<AbookBrowseResult> GetTopicAsync(int topicId, CancellationToken ct = default)
        {
            var credentials = await ResolveCredentialsAsync(ct);
            if (credentials is null || !credentials.HasAnything)
            {
                return Failed(NotConfigured);
            }

            var topic = await WithSessionAsync(credentials,
                cookie => _client.GetTopicAsync(cookie, topicId, ct), ct);
            if (!topic.Succeeded)
            {
                return Failed(topic.Reason ?? "abook.link topic could not be read.");
            }

            var post = AbookPostParser.Parse(AbookPostHtml.ToText(AbookPostHtml.FirstPost(topic.Body)), AbookTopicTitleOf(topic.Body));
            var report = new AbookParseReport();
            report.Add(topicId.ToString(), post);

            return new AbookBrowseResult(true, 1,
                [new AbookCandidate(topicId, post.Title ?? string.Empty, post)], report, null);
        }

        public async Task<IReadOnlyDictionary<string, string>> DiagnoseLoginAsync(CancellationToken ct = default)
        {
            var credentials = await ResolveCredentialsAsync(ct);
            if (credentials is null)
            {
                return new Dictionary<string, string> { ["result"] = "no abook.link source is configured" };
            }

            var report = new Dictionary<string, string>(await _session.DiagnoseAsync(credentials, ct), StringComparer.Ordinal);

            // Exercise the real client path too: the diagnostic probes use a different
            // HttpClient, so a session that works there can still fail here.
            var signIn = await _session.GetCookieAsync(credentials, forceRefresh: false, ct);
            if (signIn.Succeeded && signIn.Cookie is { Length: > 0 })
            {
                var viaClient = await _client.SearchAsync(signIn.Cookie, "mistborn", ct);
                report["client.succeeded"] = viaClient.Succeeded ? "yes" : "no";
                report["client.signedIn"] = viaClient.SignedIn ? "yes" : "no";
                report["client.reason"] = viaClient.Reason ?? "(none)";
                report["client.bytes"] = (viaClient.Body?.Length ?? 0).ToString();
                report["client.hasLoginForm"] =
                    viaClient.Body?.Contains("action=login2", StringComparison.OrdinalIgnoreCase) == true ? "yes" : "no";

                // What the result links actually look like, so the parser is written
                // against the markup rather than against a guess at it.
                var body = viaClient.Body ?? string.Empty;
                var anchors = System.Text.RegularExpressions.Regex
                    .Matches(body, "<a[^>]+href=\"[^\"]*topic[^\"]*\"[^>]*>", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                    .Select(m => m.Value)
                    .Take(4)
                    .ToList();
                report["client.topicAnchorCount"] = System.Text.RegularExpressions.Regex
                    .Matches(body, "topic=", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count.ToString();
                report["client.topicAnchors"] = anchors.Count > 0
                    ? string.Join(" || ", anchors)
                    : "(none)";
                var text = System.Text.RegularExpressions.Regex.Replace(body, "<[^>]+>", " ");
                text = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();
                report["client.textExcerpt"] = text.Length > 500 ? text[..500] : text;

                var idx = body.IndexOf("topic=", StringComparison.OrdinalIgnoreCase);
                if (idx >= 0)
                {
                    var start = Math.Max(0, idx - 300);
                    var len = Math.Min(700, body.Length - start);
                    report["client.rawAroundTopic"] = body.Substring(start, len);
                }

                var second = body.IndexOf("topic=", Math.Min(body.Length, idx + 400), StringComparison.OrdinalIgnoreCase);
                if (second >= 0)
                {
                    var start = Math.Max(0, second - 250);
                    var len = Math.Min(600, body.Length - start);
                    report["client.rawAroundTopic2"] = body.Substring(start, len);
                }
            }

            return report;
        }

        public async Task<IReadOnlyList<NzbKingKeyStatus>> GetNzbKingPoolStatusAsync(
            CancellationToken ct = default)
        {
            var keys = await NzbKingConfiguredKeys.CollectAsync(_indexers, ct);
            return await _budget.GetPoolStatusAsync(keys, ct);
        }

        public async Task<IReadOnlyList<NzbKingApiAccess>> GetNzbKingLedgerAsync(
            int limit,
            CancellationToken ct = default)
        {
            // Merged across the pool rather than read from one key: a refusal is
            // interesting whichever key declined, and a per-key log would hide the pool's
            // busiest key behind whichever happened to be found first. Each key is asked
            // for `limit` so the newest `limit` of the merge cannot be starved by one
            // chatty key.
            var entries = new List<NzbKingApiAccess>();

            foreach (var key in await NzbKingConfiguredKeys.CollectAsync(_indexers, ct))
            {
                if (NzbKingKeyFingerprint.Compute(key) is { Length: > 0 } fingerprint)
                {
                    entries.AddRange(await _ledger.GetRecentAccessAsync(fingerprint, limit, ct));
                }
            }

            return entries
                .OrderByDescending(entry => entry.AttemptedAt)
                .Take(limit)
                .ToList();
        }

        private static string? AbookTopicTitleOf(string? body)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                return null;
            }

            // SMF titles the page "Board - Topic title"; the topic is what follows the
            // first separator.
            const string open = "<title>";
            const string close = "</title>";
            var start = body.IndexOf(open, StringComparison.OrdinalIgnoreCase);
            if (start < 0)
            {
                return null;
            }

            start += open.Length;
            var end = body.IndexOf(close, start, StringComparison.OrdinalIgnoreCase);
            if (end < 0)
            {
                return null;
            }

            var title = System.Net.WebUtility.HtmlDecode(body[start..end]).Trim();
            var separator = title.IndexOf(" - ", StringComparison.Ordinal);
            return separator >= 0 ? title[(separator + 3)..] : title;
        }

        /// <summary>
        /// Runs a request with a session, signing in again once if the forum shows a
        /// logged-out page. An expired session then recovers by itself rather than
        /// surfacing as a failure the operator has to act on.
        /// </summary>
        private async Task<AbookResponse> WithSessionAsync(
            AbookCredentials credentials,
            Func<string, Task<AbookResponse>> request,
            CancellationToken ct)
        {
            var signIn = await _session.GetCookieAsync(credentials, forceRefresh: false, ct);
            if (!signIn.Succeeded || signIn.Cookie is null)
            {
                return new AbookResponse(false, null, false, signIn.Reason);
            }

            var response = await request(signIn.Cookie);
            if (response.SignedIn || !credentials.CanSignIn)
            {
                return response;
            }

            _logger.LogInformation("abook.link session expired; signing in again");
            AbookLinkSession.Invalidate(credentials);

            var renewed = await _session.GetCookieAsync(credentials, forceRefresh: true, ct);
            return renewed.Succeeded && renewed.Cookie is not null
                ? await request(renewed.Cookie)
                : new AbookResponse(false, null, false, renewed.Reason);
        }

        private async Task<AbookCredentials?> ResolveCredentialsAsync(CancellationToken ct)
        {
            foreach (var indexer in await _indexers.GetAllAsync(ct))
            {
                var credentials = AbookLinkSettings.Read(indexer.AdditionalSettings, _secrets.Unprotect);
                if (credentials.HasAnything)
                {
                    return credentials;
                }
            }

            return null;
        }

        private static AbookBrowseResult Failed(string reason) =>
            new(false, 0, [], new AbookParseReport(), reason);
    }
}
