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
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Listenarr.Application.Search.AbookLink;
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.Search.AbookLink
{
    /// <summary>Why a request to the new forum produced nothing to read.</summary>
    public enum FlarumFailure
    {
        None = 0,

        /// <summary>No username and password are stored to sign in with.</summary>
        NotConfigured,

        /// <summary>The forum would not sign the stored account in.</summary>
        SignIn,

        /// <summary>Nothing was asked: the reads are busy, or the forum is being left alone.</summary>
        NotAsked,

        /// <summary>The forum, signed in, says there is no such thing.</summary>
        NotFound,

        /// <summary>The forum, signed in, says this account may not.</summary>
        Refused,

        /// <summary>An error, or no reply.</summary>
        NoAnswer
    }

    /// <summary>What the new forum answered.</summary>
    /// <param name="Succeeded">True when a body was read from a signed-in session.</param>
    /// <param name="Body"></param>
    /// <param name="Failure"></param>
    /// <param name="Reason">Why not, in words fit to show.</param>
    public sealed record FlarumResponse(bool Succeeded, string? Body, FlarumFailure Failure, string? Reason)
    {
        public static FlarumResponse Failed(FlarumFailure failure, string? reason) =>
            new(false, null, failure, reason);
    }

    /// <summary>
    /// The new forum's sign-in, kept between requests.
    ///
    /// <para>
    /// One for the process: every request shares the token, and a sign-in the forum
    /// has refused is remembered here so that nothing asks again with the same
    /// password. The forum locks a login after five wrong passwords in a minute, and
    /// a queue of books each trying once would reach that in a second.
    /// </para>
    /// </summary>
    public sealed class FlarumSession
    {
        internal SemaphoreSlim Gate { get; } = new(1, 1);

        internal string? Token { get; set; }

        /// <summary>Which credentials the token was issued to, as a digest of them.</summary>
        internal string? TokenFor { get; set; }

        /// <summary>When the forum last showed the token to be a live sign-in.</summary>
        internal DateTime ShownLiveAt { get; set; }

        internal string? RefusedFor { get; set; }

        internal DateTime RefusedUntil { get; set; }

        internal string? RefusedReason { get; set; }

        internal IReadOnlyList<FlarumBoard>? Boards { get; set; }

        internal DateTime BoardsReadAt { get; set; }
    }

    /// <summary>
    /// Talks to the new abook.link forum through the API its operators published for
    /// members' own scripts: sign in for a token, send it with each request.
    ///
    /// <para>
    /// The forum does not say when a token has stopped working. A caller it does not
    /// recognise is answered as a guest, and a guest's answer to a search is an empty
    /// list with a 200 on it - indistinguishable from "nothing was posted" - and to a
    /// discussion, 404. So an answer a guest would also have got is not believed until
    /// the session has been shown to be live, by a request only a member is answered
    /// on. Without that, an expired token would report every wanted book as absent.
    /// </para>
    /// </summary>
    public class FlarumAbookClient
    {
        /// <summary>Said where no account is stored for the forum.</summary>
        public const string NotConfigured =
            "No abook.link source is configured. Add a username and password in its settings.";

        /// <summary>Answered to members and refused to guests, and one row long.</summary>
        internal const string MembersOnlyPath = "api/abook/recent-releases?limit=1";

        // Who is asking, said plainly: the guide these requests follow invites scripts.
        private const string UserAgent = "Listenarr";

        private static readonly TimeSpan LaneWait = TimeSpan.FromSeconds(30);

        /// <summary>How long a session shown to be live is taken to still be.</summary>
        private static readonly TimeSpan Trust = TimeSpan.FromMinutes(2);

        /// <summary>How long a refused sign-in is left alone.</summary>
        private static readonly TimeSpan RefusalRest = TimeSpan.FromHours(1);

        private readonly HttpClient _httpClient;
        private readonly FlarumSession _session;
        private readonly IIndexerRepository _indexers;
        private readonly ISecretProtector _secrets;
        private readonly ILaneRegistry _lanes;
        private readonly NewAbookForumAvailability _availability;
        private readonly TimeProvider _time;
        private readonly ILogger<FlarumAbookClient> _logger;

        public FlarumAbookClient(
            HttpClient httpClient,
            FlarumSession session,
            IIndexerRepository indexers,
            ISecretProtector secrets,
            ILaneRegistry lanes,
            NewAbookForumAvailability availability,
            TimeProvider time,
            ILogger<FlarumAbookClient> logger)
        {
            _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
            _session = session ?? throw new ArgumentNullException(nameof(session));
            _indexers = indexers ?? throw new ArgumentNullException(nameof(indexers));
            _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
            _lanes = lanes ?? throw new ArgumentNullException(nameof(lanes));
            _availability = availability ?? throw new ArgumentNullException(nameof(availability));
            _time = time ?? throw new ArgumentNullException(nameof(time));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        /// <summary>The session, for what is kept beside the token.</summary>
        internal FlarumSession Session => _session;

        /// <summary>Reads a path under the forum's root. Free.</summary>
        public Task<FlarumResponse> GetAsync(string path, CancellationToken ct = default) =>
            SendAsync(HttpMethod.Get, path, null, ct);

        /// <summary>
        /// Presses thank on a post, which this forum keeps as a like. Public, and what
        /// opens the post's release details to the account.
        /// </summary>
        public Task<FlarumResponse> LikeAsync(int postId, CancellationToken ct = default)
        {
            var id = postId.ToString(CultureInfo.InvariantCulture);
            var body = JsonSerializer.Serialize(new
            {
                data = new { type = "posts", id, attributes = new { isLiked = true } }
            });

            return SendAsync(HttpMethod.Patch, $"api/posts/{id}", body, ct);
        }

        private async Task<FlarumResponse> SendAsync(
            HttpMethod method, string path, string? json, CancellationToken ct)
        {
            var credentials = await ResolveCredentialsAsync(ct);
            if (credentials is null || !credentials.CanSignIn)
            {
                return FlarumResponse.Failed(FlarumFailure.NotConfigured, NotConfigured);
            }

            // The same lane the old forum's reads wait in: two at once between them is
            // plenty to ask of anybody's forum.
            using var lane = await _lanes.TryAcquireAsync("abook:read", LaneWait, ct);
            if (lane is null)
            {
                return FlarumResponse.Failed(
                    FlarumFailure.NotAsked, "abook.link is busy with other reads; try again shortly.");
            }

            var verdict = _availability.Check();
            if (!verdict.MayAsk)
            {
                return FlarumResponse.Failed(FlarumFailure.NotAsked, verdict.Reason);
            }

            try
            {
                var (token, refusal) = await TokenAsync(credentials, ct);
                if (token is null)
                {
                    return refusal!;
                }

                var answer = await RawAsync(method, path, json, token, ct);
                if (AGuestWouldGetThisToo(answer))
                {
                    var live = await IsLiveAsync(token, ct);
                    if (live is null)
                    {
                        await _availability.DidNotAnswerAsync("no answer to a session check");
                        return FlarumResponse.Failed(
                            FlarumFailure.NoAnswer,
                            "abook.link's new forum did not say whether the sign-in still holds, "
                            + "so what it answered is not being taken as an answer.");
                    }

                    if (live == false)
                    {
                        await ForgetAsync(token, ct);
                        (token, refusal) = await TokenAsync(credentials, ct);
                        if (token is null)
                        {
                            return refusal!;
                        }

                        answer = await RawAsync(method, path, json, token, ct);
                    }
                }
                else if (answer.Status is >= 200 and < 300)
                {
                    _session.ShownLiveAt = _time.GetUtcNow().UtcDateTime;
                }

                return await ClassifyAsync(answer);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "abook.link's new forum did not reply to {Path}", PathOnly(path));
                await _availability.DidNotAnswerAsync("no response");
                return FlarumResponse.Failed(
                    FlarumFailure.NoAnswer, $"abook.link's new forum could not be reached: {ex.Message}");
            }
        }

        private async Task<FlarumResponse> ClassifyAsync((int Status, string Body) answer)
        {
            switch (answer.Status)
            {
                case >= 200 and < 300:
                    await _availability.AnsweredAsync();
                    return new FlarumResponse(true, answer.Body, FlarumFailure.None, null);

                // Both are the forum answering, signed in: one topic that has gone, or
                // one thing this account may not do, says nothing about the rest.
                case 404:
                    await _availability.AnsweredAsync();
                    return FlarumResponse.Failed(
                        FlarumFailure.NotFound, "abook.link's new forum has nothing at that address.");

                case 401 or 403:
                    await _availability.AnsweredAsync();
                    return FlarumResponse.Failed(
                        FlarumFailure.Refused,
                        $"abook.link's new forum does not allow this account to do that (HTTP {answer.Status}).");

                case 429:
                    await _availability.DidNotAnswerAsync("HTTP 429");
                    return FlarumResponse.Failed(
                        FlarumFailure.NoAnswer, "abook.link's new forum is asking for fewer requests (HTTP 429).");

                default:
                    await _availability.DidNotAnswerAsync($"HTTP {answer.Status}");
                    return FlarumResponse.Failed(
                        FlarumFailure.NoAnswer, $"abook.link's new forum returned HTTP {answer.Status}.");
            }
        }

        /// <summary>
        /// Whether the answer is one the forum also gives a caller it does not know:
        /// refused, not found, or a list with nothing in it.
        /// </summary>
        private static bool AGuestWouldGetThisToo((int Status, string Body) answer) =>
            answer.Status is 401 or 403 or 404
            || (answer.Status is >= 200 and < 300 && FlarumForumJson.IsEmptyList(answer.Body));

        /// <summary>
        /// Whether the token is a live sign-in: true, false, or null where the forum
        /// would not say.
        /// </summary>
        private async Task<bool?> IsLiveAsync(string token, CancellationToken ct)
        {
            var now = _time.GetUtcNow().UtcDateTime;
            if (_session.Token == token && now - _session.ShownLiveAt < Trust)
            {
                return true;
            }

            var probe = await RawAsync(HttpMethod.Get, MembersOnlyPath, null, token, ct);
            if (probe.Status is >= 200 and < 300)
            {
                _session.ShownLiveAt = now;
                return true;
            }

            return probe.Status is 401 or 403 ? false : null;
        }

        private async Task<(int Status, string Body)> RawAsync(
            HttpMethod method, string path, string? json, string? token, CancellationToken ct)
        {
            var uri = new Uri(AbookSites.NewRoot + path);
            var (response, _) = await OutboundRequestSecurity.SendWithValidatedRedirectsAsync(
                target =>
                {
                    var request = new HttpRequestMessage(method, target);
                    request.Headers.TryAddWithoutValidation("Accept", "application/json");
                    request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                    if (token is not null)
                    {
                        request.Headers.TryAddWithoutValidation("Authorization", $"Token {token}");
                    }

                    if (json is not null)
                    {
                        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
                    }

                    return request;
                },
                uri, _httpClient, _logger, cancellationToken: ct);

            using (response)
            {
                return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(ct));
            }
        }

        /// <summary>
        /// The token to send, signing in for one where none is held. Null with the
        /// reason when the forum will not give one.
        /// </summary>
        private async Task<(string? Token, FlarumResponse? Refusal)> TokenAsync(
            AbookCredentials credentials, CancellationToken ct)
        {
            var whose = Digest(credentials);

            await _session.Gate.WaitAsync(ct);
            try
            {
                if (_session.Token is { } held && _session.TokenFor == whose)
                {
                    return (held, null);
                }

                var now = _time.GetUtcNow().UtcDateTime;
                if (_session.RefusedFor == whose && now < _session.RefusedUntil)
                {
                    return (null, FlarumResponse.Failed(FlarumFailure.SignIn, _session.RefusedReason));
                }

                var body = JsonSerializer.Serialize(new
                {
                    identification = credentials.Username,
                    password = credentials.Password
                });

                var answer = await RawAsync(HttpMethod.Post, "api/token", body, null, ct);
                if (answer.Status is >= 200 and < 300 && FlarumForumJson.Token(answer.Body) is { Length: > 0 } token)
                {
                    _session.Token = token;
                    _session.TokenFor = whose;
                    _session.ShownLiveAt = now;
                    _session.RefusedFor = null;
                    _logger.LogInformation("Signed in to abook.link's new forum");
                    await _availability.AnsweredAsync();
                    return (token, null);
                }

                if (answer.Status is >= 500 or < 200)
                {
                    await _availability.DidNotAnswerAsync($"HTTP {answer.Status}");
                    return (null, FlarumResponse.Failed(
                        FlarumFailure.NoAnswer,
                        $"abook.link's new forum returned HTTP {answer.Status} to a sign-in."));
                }

                // The forum answered, and the answer was no. Not asked again with the
                // same password for an hour: wrong ones lock the login, and waiting
                // does not make a password right.
                await _availability.AnsweredAsync();
                var until = now + RefusalRest;
                var reason =
                    $"abook.link's new forum did not accept the username and password stored for abook.link "
                    + $"(HTTP {answer.Status}), so it is not tried with them again until {until:HH:mm} UTC. "
                    + "If the new forum has its own password, enter it under the abook.link source's settings.";

                _session.RefusedFor = whose;
                _session.RefusedUntil = until;
                _session.RefusedReason = reason;
                _logger.LogWarning(
                    "abook.link's new forum refused the stored sign-in (HTTP {Status}); not tried again until {Until:u}",
                    answer.Status, until);

                return (null, FlarumResponse.Failed(FlarumFailure.SignIn, reason));
            }
            finally
            {
                _session.Gate.Release();
            }
        }

        private async Task ForgetAsync(string token, CancellationToken ct)
        {
            await _session.Gate.WaitAsync(ct);
            try
            {
                if (_session.Token == token)
                {
                    _session.Token = null;
                    _logger.LogInformation("abook.link's new forum no longer knows the session; signing in again");
                }
            }
            finally
            {
                _session.Gate.Release();
            }
        }

        private async Task<AbookCredentials?> ResolveCredentialsAsync(CancellationToken ct)
        {
            foreach (var indexer in await _indexers.GetAllAsync(ct))
            {
                var credentials = AbookLinkSettings.ReadNewForum(indexer.AdditionalSettings, _secrets.Unprotect);
                if (credentials.CanSignIn)
                {
                    return credentials;
                }
            }

            return null;
        }

        /// <summary>
        /// Names a pair of credentials without holding them: enough to tell that the
        /// password has been changed since the forum refused it.
        /// </summary>
        private static string Digest(AbookCredentials credentials) =>
            Convert.ToHexString(SHA256.HashData(
                Encoding.UTF8.GetBytes($"{credentials.Username}\n{credentials.Password}")));

        /// <summary>The path without what was asked of it, which may be a search.</summary>
        private static string PathOnly(string path) =>
            path.IndexOf('?') is var at and >= 0 ? path[..at] : path;
    }
}
