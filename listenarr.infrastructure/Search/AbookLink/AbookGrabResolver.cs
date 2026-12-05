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
using Listenarr.Application.Search.Guards;
using Listenarr.Application.Search.Nzb;
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.Search.AbookLink
{
    /// <summary>
    /// Thanks a post, reads its payload and resolves it to an NZB.
    ///
    /// The stages are separated deliberately, because each fails differently and each
    /// wants a different remedy: a post that will not reveal its payload needs a person to
    /// look at it, whereas a search string no index holds needs an NZB supplying by hand.
    /// Both are reported as themselves rather than as one generic failure.
    /// </summary>
    public class AbookGrabResolver : IAbookGrabResolver
    {
        private readonly AbookLinkClient _client;
        private readonly AbookLinkSession _session;
        private readonly IIndexerRepository _indexers;
        private readonly ISecretProtector _secrets;
        private readonly INzbResolverChain _resolvers;
        private readonly IAbookThankBudget _thanks;
        private readonly AbookThankYield _thankYield;
        private readonly IToastService _toasts;
        private readonly TimeProvider _time;
        private readonly ILogger<AbookGrabResolver> _logger;

        public AbookGrabResolver(
            AbookLinkClient client,
            AbookLinkSession session,
            IIndexerRepository indexers,
            ISecretProtector secrets,
            INzbResolverChain resolvers,
            IAbookThankBudget thanks,
            AbookThankYield thankYield,
            IToastService toasts,
            TimeProvider time,
            ILogger<AbookGrabResolver> logger)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
            _session = session ?? throw new ArgumentNullException(nameof(session));
            _indexers = indexers ?? throw new ArgumentNullException(nameof(indexers));
            _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
            _resolvers = resolvers ?? throw new ArgumentNullException(nameof(resolvers));
            _thanks = thanks ?? throw new ArgumentNullException(nameof(thanks));
            _thankYield = thankYield ?? throw new ArgumentNullException(nameof(thankYield));
            _toasts = toasts ?? throw new ArgumentNullException(nameof(toasts));
            _time = time ?? throw new ArgumentNullException(nameof(time));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public async Task<AbookGrabResult> ResolveAsync(
            int topicId,
            bool meteredAllowed = true,
            CancellationToken ct = default)
        {
            var credentials = await ResolveCredentialsAsync(ct);
            if (credentials is null || !credentials.HasAnything)
            {
                return Failed(topicId, AbookGrabStages.NotConfigured,
                    "No abook.link source is configured. Add a username and password in its settings.");
            }

            var signIn = await _session.GetCookieAsync(credentials, forceRefresh: false, ct);
            if (!signIn.Succeeded || signIn.Cookie is null)
            {
                return Failed(topicId, AbookGrabStages.SignIn, signIn.Reason ?? "Could not sign in to abook.link.");
            }

            // Read the post first. If it already carries a payload the account has thanked
            // it before, and thanking again would be a second public action for nothing.
            var before = await _client.GetTopicAsync(signIn.Cookie, topicId, ct);
            if (!before.Succeeded)
            {
                return Failed(topicId, AbookGrabStages.ReadTopic, before.Reason ?? "Could not read the topic.");
            }

            var post = Parse(before.Body, topicId);
            var thanked = false;

            if (post.Outcome == AbookParseOutcome.NotARelease)
            {
                // Said by the topic's title, which a thank does not change. This stood
                // beneath the thank, so a request was thanked in public and then
                // refused.
                return Failed(topicId, "Classify",
                    "This topic is a request or a reading order, not a release.", post, thanked);
            }

            var postedAt = PostedAt(before.Body, topicId);

            if (!post.CanGrab && _resolvers.KnownWithoutAsking(postedAt, meteredAllowed) is { } settled)
            {
                // The indexes drop a post once it is old enough, and this one is older
                // than every index that would be asked keeps anything. So what they
                // would say is known, and a thank pressed to find the search string
                // would be pressed for nothing.
                var waiting = settled.Attempts.Any(attempt => attempt.Failure == NzbResolutionFailure.NotAsked);
                var age = postedAt is { } put ? (_time.GetUtcNow().UtcDateTime - put).TotalDays : 0;

                return new AbookGrabResult(
                    topicId,
                    false,
                    AbookGrabStages.TooOld,
                    $"This was put up {age:N0} days ago, which is longer than the free indexes keep anything, "
                    + "so the post was not thanked and no index was asked. "
                    + (waiting
                        ? "Only the metered index could still hold it, and that one is not being asked."
                        : "No index could still hold it. Supply an NZB file to continue."),
                    thanked,
                    post,
                    settled,
                    null,
                    post.Password);
            }

            if (!post.CanGrab)
            {
                // Everything above this line is free. Pressing thank is not: it is public,
                // it cannot be taken back, and several unrelated paths arrive here, so the
                // budget is asked at the press rather than by any one caller.
                //
                // The place is reserved rather than merely asked about. Asking returns an
                // answer that is already stale: resolving used to happen one book at a time
                // and so could not race itself, and resolving several at once makes the gap
                // between the answer and the press reachable by another caller holding the
                // same last place.
                var budget = await _thanks.TryReserveAsync(topicId, ct);
                if (!budget.Granted || budget.ReservationId is not { } reservation)
                {
                    return Failed(topicId, AbookGrabStages.SayThanks, budget.Reason
                        ?? "The abook.link thank budget is spent for now.", post, thanked);
                }

                _logger.LogInformation(
                    "Thanking abook.link topic {TopicId} to reveal its payload; this is publicly "
                    + "visible ({Count} in the last hour)",
                    topicId, budget.ThanksThisHour);

                var revealed = await _client.ThankAsync(signIn.Cookie, topicId, ct);
                thanked = true;
                await _thanks.ReconcileAsync(reservation, revealed.Succeeded, revealed.Reason, ct);

                if (!revealed.Succeeded)
                {
                    return Failed(topicId, AbookGrabStages.SayThanks,
                        revealed.Reason ?? "Could not thank the post, so its payload stays hidden.",
                        post, thanked);
                }

                post = Parse(revealed.Body, topicId);
            }

            if (!post.CanGrab)
            {
                await RecordThankYieldAsync(thanked, fetched: false, topicId);
                return Failed(topicId, "Read payload",
                    "The post was thanked but no search string could be read from it. "
                    + "Its payload is laid out in a way the reader does not recognise; "
                    + "open the topic to check it, and report the layout so it can be supported.",
                    post, thanked);
            }

            var resolution = await _resolvers.ResolveAsync(post.SearchString, meteredAllowed, ct, postedAt);
            await RecordThankYieldAsync(thanked, resolution.Succeeded, topicId);
            if (!resolution.Succeeded)
            {
                // A book nobody asked about is not a book nobody has. The metered index is
                // skipped when the setting forbids it or its allowance is spent, and
                // reporting that as "no index holds this release" states the opposite of
                // what happened: verified by hand 2026-11-19, three releases reported that
                // way were sitting on NZBKing under the very search string we hold.
                var notAsked = resolution.Attempts.Any(
                    attempt => attempt.Failure == NzbResolutionFailure.NotAsked);

                // Nor is an index that gave no answer. "No index has this release yet" was
                // what five days of an NZBKing outage wrote against every book it touched:
                // the one index that might have held them was returning an error page, and
                // the message said the release was still propagating.
                var unanswered = resolution.Unanswered;

                var detail = notAsked
                    ? "The metered index was not asked, so nothing here says whether it holds "
                      + "this release. Allow it in settings, or supply an NZB."
                    : unanswered.Count > 0
                        ? $"{string.Join(" and ", unanswered.Select(attempt => attempt.Resolver).Distinct())} "
                          + "gave no answer, so nothing here says whether this release can be had: "
                          + $"{unanswered[0].Detail} The indexes that did answer have nothing for it."
                        : resolution.WorthRetrying
                            ? "No index has this release yet. It may still be propagating — try again later, or supply an NZB."
                            : "No free index holds this release. Supply an NZB file to continue.";

                return new AbookGrabResult(
                    topicId, false, AbookGrabStages.ResolveNzb, detail, thanked, post, resolution, null,
                    post.Password);
            }

            return new AbookGrabResult(topicId, true, "Done",
                $"Resolved via {resolution.ResolvedBy}.", thanked, post, resolution,
                resolution.NzbUrl, post.Password);
        }

        /// <summary>
        /// Tells the yield watch what a thank bought, and says so once when that pauses it.
        ///
        /// <para>
        /// Only a thank actually pressed here counts. A post already thanked cost
        /// nothing this time, and counting its outcome would let a run of old posts
        /// decide whether new ones are worth pressing for.
        /// </para>
        /// </summary>
        private async Task RecordThankYieldAsync(bool thanked, bool fetched, int topicId)
        {
            if (!thanked)
            {
                return;
            }

            var trip = _thankYield.Record(fetched, _time.GetUtcNow().UtcDateTime);
            if (trip is null)
            {
                return;
            }

            _logger.LogWarning(
                "abook.link thanks paused until {Until:u}: only {Bought} of the last {Spent} thanked posts "
                + "could be fetched (topic {TopicId} was the last)",
                trip.RestingUntil, trip.Bought, trip.Spent, topicId);

            try
            {
                await _toasts.PublishNotificationAsync(
                    "abook.link thanks paused",
                    $"Only {trip.Bought} of the last {trip.Spent} posts thanked could then be fetched from an "
                    + $"index, so no more are being thanked until {trip.RestingUntil:HH:mm} UTC. A few are then "
                    + "tried, and it carries on if they work. Releases already in hand are still sent.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Could not publish the thank-yield notification");
            }
        }

        /// <summary>Set once the layout of an undated page has been written to the log.</summary>
        private static int _undatedLayoutLogged;

        /// <summary>
        /// When the post was put up, or null where the page does not say so in a form
        /// that is recognised - which is taken as "age unknown", and every index asked.
        ///
        /// <para>
        /// A page that will not give up its date is said so once, with the stretch of
        /// it that was read: if the forum changes how it prints the date, nothing here
        /// fails, the age check simply stops doing anything, and that needs to be seen.
        /// </para>
        /// </summary>
        private DateTime? PostedAt(string? html, int topicId)
        {
            var postedAt = AbookPostDate.LastPutUp(html, _time.GetUtcNow().UtcDateTime);
            if (postedAt is null
                && AbookPostDate.WhereTheDateWasLookedFor(html) is { } layout
                && Interlocked.Exchange(ref _undatedLayoutLogged, 1) == 0)
            {
                _logger.LogWarning(
                    "abook.link topic {TopicId} carries no date this reader recognises, so its age is unknown "
                    + "and every index is asked about it. Said once; where the date was looked for: {Layout}",
                    topicId, layout);
            }
            else if (postedAt is { } put)
            {
                _logger.LogDebug("abook.link topic {TopicId} was put up {PostedAt:yyyy-MM-dd}", topicId, put);
            }

            return postedAt;
        }

        private static AbookPost Parse(string? html, int topicId) =>
            AbookPostParser.Parse(
                AbookPostHtml.ToText(AbookPostHtml.FirstPost(html)),
                TopicTitleOf(html));

        private static string? TopicTitleOf(string? body)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                return null;
            }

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

        private static AbookGrabResult Failed(
            int topicId,
            string stage,
            string detail,
            AbookPost? post = null,
            bool thanked = false) =>
            new(topicId, false, stage, detail, thanked, post, null, null, post?.Password);
    }
}
