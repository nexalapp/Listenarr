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
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Listenarr.Application.Search.AbookLink;
using Listenarr.Application.Search.Nzb;
using Microsoft.Extensions.Logging;

namespace Listenarr.Application.Audiobooks.Suggestions
{
    /// <summary>
    /// Does everything a download needs except sending it.
    ///
    /// <para>
    /// A found release is only half an answer: for an abook.link post the bytes are
    /// still behind a thanks, a payload and an index lookup, and all of that used to
    /// happen while somebody waited with a button pressed. Doing it when the book is
    /// found instead turns the press into a send.
    /// </para>
    /// <para>
    /// Posters edit a payload in place when they replace a release, so a stored NZB can
    /// quietly point at a superseded upload. What is stored is therefore a fingerprint
    /// of the payload it was resolved from; the grab re-reads the post — one free
    /// request — and uses the stored NZB only while that still matches.
    /// </para>
    /// </summary>
    public interface IReleasePreparationService
    {
        /// <summary>
        /// Prepares one found release that has not been prepared yet, newest first.
        /// Returns what it did, or null when there was nothing to do.
        /// </summary>
        Task<string?> PrepareNextAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Prepares one named release, whatever its state. Used by a retry.
        /// <paramref name="postedAt"/> is when the post went up, where the caller knows:
        /// a post too new to have been indexed is asked about again rather than given up on.
        /// </summary>
        Task<ReleasePreparationState> PrepareAsync(
            string asin,
            CancellationToken cancellationToken = default,
            DateTime? postedAt = null);

        /// <summary>
        /// Puts back up to <paramref name="limit"/> releases that were given up on
        /// before an index now in the chain could be asked about them, and says how
        /// many. See <see cref="ReleasePreparationService.ReopenUnaskedAsync"/>.
        /// </summary>
        Task<int> ReopenUnaskedAsync(int limit, CancellationToken cancellationToken = default);

        /// <summary>
        /// Puts back up to <paramref name="limit"/> releases given up on before any
        /// record was kept of which indexes were asked. Only ever on request. See
        /// <see cref="ReleasePreparationService.ReopenUnrecordedAsync"/>.
        /// </summary>
        Task<int> ReopenUnrecordedAsync(int limit, CancellationToken cancellationToken = default);
    }

    public sealed partial class ReleasePreparationService(
        ISuggestionReleaseRepository store,
        ILibraryListService library,
        IAbookGrabResolver grabs,
        IConfigurationService configuration,
        ISecretProtector secrets,
        TimeProvider timeProvider,
        ILogger<ReleasePreparationService> logger,
        IReleaseIndexAskRepository? asks = null,
        INzbResolverChain? chain = null) : IReleasePreparationService
    {
        public async Task<string?> PrepareNextAsync(CancellationToken cancellationToken = default)
        {
            var settings = await configuration.GetApplicationSettingsAsync();
            if (!settings.PrepareReleasesEnabled)
            {
                return null;
            }

            // Books the library is actually waiting on first, then the newest check.
            //
            // Newest-first alone meant the Discover backlog, which is thousands of books
            // nobody has asked for, and the six hundred the library is waiting on were
            // last in a queue that moves at about fifty an hour - days away. Preparation
            // is what tells the backfill which of those can be fetched at all, so until
            // they are prepared the backfill is guessing.
            var wanted = (await library.GetAllAsync())
                .Where(item => item.Wanted && !string.IsNullOrWhiteSpace(item.Asin))
                .Select(item => item.Asin!.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var pending = (await store.GetAllAsync(cancellationToken)).Values
                .Where(release => release.Status == SuggestionReleaseStatus.Found
                    && release.Preparation == ReleasePreparationState.NotPrepared)
                .OrderBy(release => wanted.Contains(release.Asin.Trim()) ? 0 : 1)
                .ThenByDescending(release => release.CheckedAt)
                .FirstOrDefault();

            if (pending is null)
            {
                return null;
            }

            var state = await PrepareAsync(pending.Asin, cancellationToken);
            return $"{pending.ReleaseTitle ?? pending.Asin}: {state}";
        }

        /// <summary>
        /// How long after it is posted a release may still be on its way to the indexes.
        ///
        /// <para>
        /// An upload is announced on the forum when it is made, and the indexes list it
        /// when they have crawled it, which is later - minutes for some, most of a day
        /// for others. A post found within minutes of going up was being asked about
        /// before any index could hold it, and the "nothing has this" it got back was
        /// written down as final. Three days is far longer than an index takes and short
        /// enough that a release nothing ever carries stops being asked about.
        /// </para>
        /// </summary>
        public static readonly TimeSpan FreshFor = TimeSpan.FromDays(3);

        public async Task<ReleasePreparationState> PrepareAsync(
            string asin,
            CancellationToken cancellationToken = default,
            DateTime? postedAt = null)
        {
            var release = await store.GetAsync(asin, cancellationToken);
            if (release is not { Status: SuggestionReleaseStatus.Found, ProtectedResult: { Length: > 0 } protectedResult })
            {
                return ReleasePreparationState.NotPrepared;
            }

            var settings = await configuration.GetApplicationSettingsAsync();
            var result = JsonSerializer.Deserialize<IndexerSearchResult>(secrets.Unprotect(protectedResult));
            if (result is null)
            {
                return await SaveAsync(release, ReleasePreparationState.Unresolvable,
                    "The stored release could not be read.", null, null, null, cancellationToken);
            }

            // A Newznab hit already carries its NZB link: there is nothing to prepare
            // beyond noticing that, which is most of the work saved for nothing.
            if (!string.IsNullOrWhiteSpace(result.NzbUrl))
            {
                return await SaveAsync(release, ReleasePreparationState.Ready,
                    "The indexer's own NZB link.", new PreparedNzb(result.NzbUrl, null), result.Source, null,
                    cancellationToken);
            }

            // A reference says which forum numbered it: the two forums count their
            // topics separately, and a number asked of the wrong one is another book.
            if (AbookTopicRef.Parse(result.DownloadReference) is not { } topic)
            {
                return await SaveAsync(release, ReleasePreparationState.Unresolvable,
                    "This release has neither an NZB link nor a forum topic to resolve.",
                    null, null, null, cancellationToken);
            }

            var grab = await grabs.ResolveAsync(
                topic, settings.PrepareReleasesMayUseMeteredIndexes, cancellationToken);

            if (grab.Succeeded && grab.NzbUrl is { Length: > 0 })
            {
                // The password goes with the address. The send does not come back to
                // the post, and the post is the only place it is written.
                return await SaveAsync(release, ReleasePreparationState.Ready,
                    grab.Detail, new PreparedNzb(grab.NzbUrl, grab.Password), grab.Resolution?.ResolvedBy,
                    Fingerprint(grab.Post), cancellationToken, grab.Resolution?.Attempts);
            }

            // "The free indexes had nothing and we chose not to ask the metered one" is
            // a different answer from "nothing holds this", and only the first is worth
            // revisiting when the user grabs by hand.
            var attempts = grab.Resolution?.Attempts ?? [];
            var notAsked = attempts.Any(attempt => attempt.Failure == NzbResolutionFailure.NotAsked);

            // And neither of those is "we ran out of tokens" or "the index was down".
            // Unresolvable is terminal - nothing retries it, and the recheck window for a
            // found release is thirty days - so writing it for a shortage that lasts an
            // hour would permanently condemn a book that is sitting right there. With the
            // metered index switched on this would have been the common case, not the
            // rare one: twenty-six tokens an hour against a backlog of 6,789 means the
            // budget is empty almost always.
            var transient = attempts.Any(attempt =>
                attempt.Failure is NzbResolutionFailure.BudgetExhausted
                    or NzbResolutionFailure.Unavailable)
                // Nor is a spent thank allowance. It refills on the hour and the grab
                // never reached an index to have an attempt recorded, so the test above
                // cannot see it: measured 2026-11-17, 91 books in half an hour were
                // written off permanently reading "120 thanks in the last hour, which is
                // the configured limit of 120" - releases sitting right there, condemned
                // by a shortage that lasts minutes.
                || string.Equals(grab.Stage, AbookGrabStages.SayThanks, StringComparison.Ordinal)
                // Nor is a post that would not open. The forum being down, resting or
                // signed out is a fact about the forum; on 2026-12-05 it was replaced
                // outright, and every release still waiting to be looked at would have
                // been condemned by the first pass to try.
                || AbookGrabStages.NeverOpenedThePost(grab.Stage);

            // A metered index that was down or out of allowance, with every free index
            // having answered "nothing", is the same position as one that was never
            // asked: the release is waiting on that one index. It used to be left
            // NotPrepared, which the queue reads as "ask again now" - so it did, every
            // time the list was rebuilt. Measured 2026-12-01: 1,559 releases were each
            // resolved 129 times in a day, every pass reading the post and asking both
            // free indexes again before being turned away at the same budget.
            var waitingOnMetered = notAsked || grab.Resolution?.WaitingOnMetered == true;

            // Nothing indexed for a post that only just went up is "not yet", whichever
            // indexes were asked. It is put back to be asked again, not written off and
            // not parked behind the metered index either: the free ones may well have
            // it in an hour.
            var now = timeProvider.GetUtcNow().UtcDateTime;
            var notIndexedYet = postedAt is { } posted
                && now - posted < FreshFor
                && string.Equals(grab.Stage, AbookGrabStages.ResolveNzb, StringComparison.Ordinal)
                && attempts.All(attempt => attempt.Failure is not NzbResolutionFailure.NothingToResolve);

            if (notIndexedYet)
            {
                return await SaveAsync(
                    release,
                    ReleasePreparationState.NotPrepared,
                    $"Not on an index yet. It was posted {Ago(now - postedAt!.Value)} ago, and an upload takes "
                    + "time to be listed, so it is asked about again later.",
                    null,
                    null,
                    Fingerprint(grab.Post),
                    cancellationToken,
                    attempts);
            }

            var state = waitingOnMetered
                ? ReleasePreparationState.NeedsMeteredIndex
                : transient
                    ? ReleasePreparationState.NotPrepared
                    : ReleasePreparationState.Unresolvable;

            return await SaveAsync(
                release,
                state,
                grab.Detail,
                null,
                null,
                Fingerprint(grab.Post),
                cancellationToken,
                attempts);
        }

        private static string Ago(TimeSpan age) =>
            age < TimeSpan.FromHours(1)
                ? $"{Math.Max(1, (int)age.TotalMinutes)} minutes"
                : age < TimeSpan.FromHours(48)
                    ? $"{(int)age.TotalHours} hours"
                    : $"{(int)age.TotalDays} days";

        /// <summary>
        /// What the post's payload was when it resolved. A hash rather than the payload
        /// itself: this is the gated value, and the database has no business holding it
        /// twice.
        /// </summary>
        public static string? Fingerprint(AbookPost? post)
        {
            if (post?.SearchString is not { Length: > 0 } search)
            {
                return null;
            }

            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{search}\n{post.Password}"));
            return Convert.ToHexString(bytes)[..32];
        }

        private async Task<ReleasePreparationState> SaveAsync(
            SuggestionRelease release,
            ReleasePreparationState state,
            string? detail,
            PreparedNzb? nzb,
            string? resolvedVia,
            string? fingerprint,
            CancellationToken cancellationToken,
            IReadOnlyList<NzbResolverResult>? attempts = null)
        {
            release.Preparation = state;
            release.PreparationDetail = detail;
            release.ProtectedNzbUrl = nzb is { Url.Length: > 0 } prepared ? secrets.Protect(prepared.Pack()) : null;
            release.ResolvedVia = resolvedVia;
            release.PayloadFingerprint = fingerprint;
            release.PreparedAt = timeProvider.GetUtcNow().UtcDateTime;

            await store.SaveAsync(release, cancellationToken);
            await RecordAsksAsync(release.Asin, fingerprint, attempts ?? [], state, detail, cancellationToken);
            logger.LogDebug(
                "Prepared {Asin}: {State} ({Detail})", release.Asin, state, detail);
            return state;
        }
    }
}
