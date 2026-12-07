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
        private readonly IAbookReleaseGates _gates;
        private readonly INzbResolverChain _resolvers;
        private readonly IAbookThankBudget _thanks;
        private readonly AbookThankYield _thankYield;
        private readonly IToastService _toasts;
        private readonly TimeProvider _time;
        private readonly ILogger<AbookGrabResolver> _logger;

        public AbookGrabResolver(
            IAbookReleaseGates gates,
            INzbResolverChain resolvers,
            IAbookThankBudget thanks,
            AbookThankYield thankYield,
            IToastService toasts,
            TimeProvider time,
            ILogger<AbookGrabResolver> logger)
        {
            _gates = gates ?? throw new ArgumentNullException(nameof(gates));
            _resolvers = resolvers ?? throw new ArgumentNullException(nameof(resolvers));
            _thanks = thanks ?? throw new ArgumentNullException(nameof(thanks));
            _thankYield = thankYield ?? throw new ArgumentNullException(nameof(thankYield));
            _toasts = toasts ?? throw new ArgumentNullException(nameof(toasts));
            _time = time ?? throw new ArgumentNullException(nameof(time));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public Task<AbookGrabResult> ResolveAsync(
            int topicId,
            bool meteredAllowed = true,
            CancellationToken ct = default) =>
            ResolveAsync(AbookTopicRef.Old(topicId), meteredAllowed, ct);

        public async Task<AbookGrabResult> ResolveAsync(
            AbookTopicRef topic,
            bool meteredAllowed,
            CancellationToken ct)
        {
            // Everything that differs between the two forums is behind the gate: how a
            // post is opened and how a thank is pressed. What follows is the same for
            // both, so there is one place a thank is decided on and one budget for it.
            var topicId = topic.Id;
            var gate = _gates.For(topic.Site);

            // Read the post first. If it already carries a payload the account has thanked
            // it before, and thanking again would be a second public action for nothing.
            var before = await gate.ReadAsync(topicId, ct);
            if (!before.Succeeded || before.Post is null)
            {
                return Failed(topicId, before.Stage ?? AbookGrabStages.ReadTopic,
                    before.Reason ?? "Could not read the topic.");
            }

            var post = before.Post;
            var thanked = false;

            if (post.Outcome == AbookParseOutcome.NotARelease)
            {
                // Said by the topic's title, which a thank does not change. This stood
                // beneath the thank, so a request was thanked in public and then
                // refused.
                return Failed(topicId, AbookGrabStages.Classify,
                    "This topic is a request or a reading order, not a release.", post, thanked);
            }

            var postedAt = before.PostedAt;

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
                var budget = await _thanks.TryReserveAsync(topic.LedgerKey, ct);
                if (!budget.Granted || budget.ReservationId is not { } reservation)
                {
                    return Failed(topicId, AbookGrabStages.SayThanks, budget.Reason
                        ?? "The abook.link thank budget is spent for now.", post, thanked);
                }

                _logger.LogInformation(
                    "Thanking abook.link topic {TopicId} on the {Site} forum to reveal its payload; this is "
                    + "publicly visible ({Count} in the last hour)",
                    topicId, topic.Site, budget.ThanksThisHour);

                var revealed = await gate.ThankAsync(topicId, ct);
                thanked = true;
                await _thanks.ReconcileAsync(reservation, revealed.Succeeded, revealed.Reason, ct);

                if (!revealed.Succeeded || revealed.Post is null)
                {
                    return Failed(topicId, AbookGrabStages.SayThanks,
                        revealed.Reason ?? "Could not thank the post, so its payload stays hidden.",
                        post, thanked);
                }

                post = revealed.Post;
            }

            if (!post.CanGrab)
            {
                await RecordThankYieldAsync(thanked, fetched: false, topicId);
                return Failed(topicId, AbookGrabStages.ReadPayload,
                    "The post was thanked but no search string could be read from it. "
                    + "Its payload is laid out in a way the reader does not recognise; "
                    + "open the topic to check it, and report the layout so it can be supported.",
                    post, thanked);
            }

            var resolution = await _resolvers.ResolveAsync(
                post.SearchString, meteredAllowed, ct, postedAt, post.SizeBytes);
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

        private static AbookGrabResult Failed(
            int topicId,
            string stage,
            string detail,
            AbookPost? post = null,
            bool thanked = false) =>
            new(topicId, false, stage, detail, thanked, post, null, null, post?.Password);
    }
}
