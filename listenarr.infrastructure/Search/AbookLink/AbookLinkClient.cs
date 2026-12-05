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
using System.Text.RegularExpressions;
using Listenarr.Application.Search.AbookLink;
using Listenarr.Application.Search.Guards;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.Search.AbookLink
{
    /// <summary>Outcome of an abook.link request.</summary>
    /// <param name="Succeeded">Whether the body was retrieved.</param>
    /// <param name="Body">Response HTML.</param>
    /// <param name="SignedIn">
    /// False when the response came back as a logged-out page, which is the common failure
    /// and needs a different message from a network error.
    /// </param>
    /// <param name="Reason">Operator-facing explanation.</param>
    public sealed record AbookResponse(bool Succeeded, string? Body, bool SignedIn, string? Reason);

    /// <summary>
    /// Talks to abook.link.
    ///
    /// Search and topic reads cost nothing — no thanks, no tokens — so they are safe to
    /// run freely. <see cref="ThankAsync"/> is different: it posts a visible action to the
    /// operator's account, so it is never called except on a deliberate grab.
    ///
    /// Authenticates with a session cookie rather than a password, following the
    /// MyAnonamouse precedent of storing a session value instead of credentials.
    /// </summary>
    public partial class AbookLinkClient
    {
        private const string BaseUrl = "https://abook.link/book/";

        /// <summary>How long a read waits for a place before giving up for this cycle.</summary>
        private static readonly TimeSpan LaneWait = TimeSpan.FromSeconds(30);

        // The forum answers a request without a browser user-agent with its logged-out
        // page, session cookie or not - so omitting this reads exactly like an expired
        // session. The MyAnonamouse provider sets one for the same reason.
        private const string UserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36";
        private const string FuzzySearchPath = "https://abook.link/book/tools/search_abook.php";

        [GeneratedRegex(@"action=thank;msg=(\d+);member=(\d+)", RegexOptions.IgnoreCase)]
        private static partial Regex ThankLink();

        private readonly HttpClient _httpClient;
        private readonly ILogger<AbookLinkClient> _logger;

        private readonly ILaneRegistry _lanes;
        private readonly AbookLinkOutage _outage;
        private readonly IToastService _toasts;
        private readonly TimeProvider _time;

        public AbookLinkClient(
            HttpClient httpClient,
            ILaneRegistry lanes,
            AbookLinkOutage outage,
            IToastService toasts,
            TimeProvider time,
            ILogger<AbookLinkClient> logger)
        {
            _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
            _lanes = lanes ?? throw new ArgumentNullException(nameof(lanes));
            _outage = outage ?? throw new ArgumentNullException(nameof(outage));
            _toasts = toasts ?? throw new ArgumentNullException(nameof(toasts));
            _time = time ?? throw new ArgumentNullException(nameof(time));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        /// <summary>Runs the fuzzy search. Free: no thanks, no tokens.</summary>
        public Task<AbookResponse> SearchAsync(string sessionCookie, string query, CancellationToken ct = default)
        {
            var uri = new Uri(QueryHelpers.AddQueryString(FuzzySearchPath, "search", query));
            return GetAsync(sessionCookie, uri, ct);
        }

        /// <summary>
        /// The board index: every board the account can see, with its id and name.
        /// Free, and the page is small.
        /// </summary>
        public Task<AbookResponse> GetBoardIndexAsync(string sessionCookie, CancellationToken ct = default)
        {
            return GetAsync(sessionCookie, new Uri($"{BaseUrl}index.php"), ct);
        }

        /// <summary>
        /// One page of a board's topics. SMF addresses pages by the index of the first
        /// topic on them, not by a page number: <c>board=7.20</c> is the second page.
        ///
        /// <para>
        /// The board id is checked here rather than trusted: it comes from stored
        /// settings and is pasted straight into the URL, so anything but digits is
        /// refused before a request is made.
        /// </para>
        /// </summary>
        public Task<AbookResponse> GetBoardAsync(
            string sessionCookie,
            string boardId,
            int start,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(boardId) || !boardId.All(char.IsAsciiDigit))
            {
                return Task.FromResult(new AbookResponse(false, null, true, $"'{boardId}' is not a board id."));
            }

            return GetAsync(sessionCookie, new Uri($"{BaseUrl}index.php?board={boardId}.{Math.Max(0, start)}"), ct);
        }

        /// <summary>Fetches a topic. Free, and returns the full NFO even while gated.</summary>
        public Task<AbookResponse> GetTopicAsync(string sessionCookie, int topicId, CancellationToken ct = default)
        {
            return GetAsync(sessionCookie, new Uri($"{BaseUrl}index.php?topic={topicId}"), ct);
        }

        /// <summary>
        /// Thanks the first post of a topic, revealing its payload.
        ///
        /// This is publicly attributed to the operator's account and cannot be assumed
        /// reversible, so it must only ever run on an explicit grab — never during search
        /// or matching. The message and member ids are read from the page rather than
        /// guessed, and a topic already thanked needs no second one.
        /// </summary>
        public async Task<AbookResponse> ThankAsync(string sessionCookie, int topicId, CancellationToken ct = default)
        {
            var topic = await GetTopicAsync(sessionCookie, topicId, ct);
            if (!topic.Succeeded || topic.Body is null)
            {
                return topic;
            }

            var link = ThankLink().Match(topic.Body);
            if (!link.Success)
            {
                // No thank link means either it is already thanked - in which case the
                // payload is present - or the post does not gate anything.
                return topic with { Reason = "No thanks was needed for this post." };
            }

            var uri = new Uri(
                $"{BaseUrl}index.php?action=thank;msg={link.Groups[1].Value};member={link.Groups[2].Value};topic={topicId};refresh=1");

            _logger.LogInformation(
                "Thanking abook.link topic {TopicId} - this is publicly visible on the configured account", topicId);

            return await GetAsync(sessionCookie, uri, ct);
        }

        private async Task<AbookResponse> GetAsync(string sessionCookie, Uri uri, CancellationToken ct)
        {
            // Every read of the forum comes through here, which is the only place a
            // limit on them can be honest. Nothing limited these before: a sweep of the
            // boards went out as fast as the loop asked.
            using var lane = await _lanes.TryAcquireAsync("abook:read", LaneWait, ct);
            if (lane is null)
            {
                return new AbookResponse(false, null, false,
                    "abook.link is busy with other reads; try again shortly.");
            }

            if (string.IsNullOrWhiteSpace(sessionCookie))
            {
                return new AbookResponse(false, null, false,
                    "No abook.link session cookie is configured.");
            }

            // Asked last, so the one caller let through after a rest is one that will
            // really make the request and report what came back.
            var verdict = _outage.Check(_time.GetUtcNow().UtcDateTime);
            if (!verdict.MayAsk)
            {
                return new AbookResponse(false, null, false, verdict.Reason);
            }

            try
            {
                var (response, _) = await OutboundRequestSecurity.SendWithValidatedRedirectsAsync(
                    target =>
                    {
                        var request = new HttpRequestMessage(HttpMethod.Get, target);
                        request.Headers.TryAddWithoutValidation("Cookie", sessionCookie);
                        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                        return request;
                    },
                    uri, _httpClient, _logger, cancellationToken: ct);

                using (response)
                {
                    if (!response.IsSuccessStatusCode)
                    {
                        await DidNotAnswerAsync($"HTTP {(int)response.StatusCode}");
                        return new AbookResponse(false, null, true,
                            $"abook.link returned HTTP {(int)response.StatusCode}.");
                    }

                    // A signed-out page is the forum answering. It needs a new cookie,
                    // which waiting will not supply, so it is not an outage.
                    await AnsweredAsync();
                    var body = await response.Content.ReadAsStringAsync(ct);
                    var signedIn = SmfLoginForm.IsSignedIn(body);

                    return new AbookResponse(signedIn, body, signedIn,
                        signedIn ? null : "The abook.link session has expired. Sign in again and update the cookie.");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "abook.link request failed for {Uri}", uri);
                await DidNotAnswerAsync("no response");
                return new AbookResponse(false, null, false, $"abook.link could not be reached: {ex.Message}");
            }
        }

        private async Task DidNotAnswerAsync(string what)
        {
            var now = _time.GetUtcNow().UtcDateTime;
            var transition = _outage.RecordFailure(now, what);
            if (transition == OutageTransition.None)
            {
                return;
            }

            var next = _outage.Check(now).RestingUntil;
            _logger.LogWarning(
                "abook.link is not answering ({What}); not asking again until {Until:u}", what, next);

            // Said when the asking stops and not at each look afterwards.
            if (transition == OutageTransition.Opened)
            {
                await NotifyAsync(
                    "abook.link is not answering",
                    $"Its last answers were all errors ({what}), so it is being left alone and tried again at "
                    + $"{next:HH:mm} UTC, then less and less often. Nothing is searched for, read or thanked "
                    + "there meanwhile. If the forum has moved or changed, this will not mend by waiting.");
            }
        }

        private async Task AnsweredAsync()
        {
            if (!_outage.RecordAnswer())
            {
                return;
            }

            _logger.LogInformation("abook.link is answering again");
            await NotifyAsync("abook.link is answering again", "It was not answering and now is.");
        }

        private async Task NotifyAsync(string title, string message)
        {
            try
            {
                await _toasts.PublishNotificationAsync(title, message);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Could not publish the abook.link notification");
            }
        }

    }
}
