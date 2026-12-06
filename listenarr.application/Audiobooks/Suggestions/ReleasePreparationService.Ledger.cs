/*
 * Listenarr - Audiobook Management System
 * Copyright (C) 2024-2025 Robbie Davis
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

using Listenarr.Application.Audiobooks.AutoGrab;
using Listenarr.Application.Search.Nzb;
using Microsoft.Extensions.Logging;

namespace Listenarr.Application.Audiobooks.Suggestions
{
    /// <summary>
    /// The record of which index was asked about which release, and the one thing that
    /// record is acted on for: asking an index that was never asked.
    /// </summary>
    public sealed partial class ReleasePreparationService
    {
        /// <summary>What a release put back for an index it has never been asked of says of itself.</summary>
        public const string ReopenedDetail = "Asked again: an index now in use has never been asked about this release.";

        public const string ReopenedUnrecordedDetail =
            "Asked again: nothing recorded which indexes had been asked about this release.";

        /// <summary>
        /// Writes down what this attempt learned of each index.
        ///
        /// <para>
        /// A release that is given up on, or left waiting on the one metered index,
        /// also gets "not asked" for every index the attempt never reached - the post
        /// would not open, or gave no search string - so that it has a row for every
        /// index there is. The absence of a row then means one thing: the index came
        /// along afterwards. That is what <see cref="ReopenUnaskedAsync"/> looks for,
        /// and it is why a release is brought back for a new index once and not on
        /// every pass.
        /// </para>
        ///
        /// <para>
        /// Never allowed to fail the preparation it describes: the release is already
        /// saved, and a missing row costs one more question later, not a book.
        /// </para>
        /// </summary>
        private async Task RecordAsksAsync(
            string releaseKey,
            string? fingerprint,
            IReadOnlyList<NzbResolverResult> attempts,
            ReleasePreparationState state,
            string? detail,
            CancellationToken cancellationToken)
        {
            if (asks is null)
            {
                return;
            }

            try
            {
                var now = timeProvider.GetUtcNow().UtcDateTime;
                var rows = ReleaseIndexLedger.FromResolution(releaseKey, fingerprint, attempts, now);
                if (chain is not null
                    && state is ReleasePreparationState.Unresolvable or ReleasePreparationState.NeedsMeteredIndex)
                {
                    rows.AddRange(ReleaseIndexLedger.Unasked(releaseKey, fingerprint, chain.IndexNames, rows, detail, now));
                }

                await asks.RecordAsync(rows, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException and not StackOverflowException)
            {
                logger.LogWarning(ex, "Could not record which indexes were asked about {Asin}", releaseKey);
            }
        }

        /// <summary>
        /// Puts back releases that were given up on before an index now in the chain
        /// could be asked about them.
        ///
        /// <para>
        /// "Unresolvable" was a statement about the indexes there were. When one is
        /// added - or one that was never reachable becomes so - every release written
        /// off before it is a book that index might hold, and nothing would ask until
        /// the release's thirty-day check came round. Here they are found exactly: a
        /// forum release, written off or waiting on the metered index, with no row for
        /// some index in the chain.
        /// </para>
        ///
        /// <para>
        /// They go back as not prepared, to be resolved by the queue like any other, a
        /// few at a time: each one is a post read at the forum, and a new index should
        /// not mean three thousand of those in an afternoon. A release blocked for its
        /// own failure is left alone - no index changes that.
        /// </para>
        ///
        /// <para>
        /// A release with no record at all is not one of these. It was given up on
        /// before anything was written down, so which indexes were asked is unknown,
        /// not known to be incomplete - and on the day the record began that was every
        /// release ever written off. Those wait for their own next check, which writes
        /// their rows, unless <see cref="ReopenUnrecordedAsync"/> is asked for by hand.
        /// </para>
        /// </summary>
        public Task<int> ReopenUnaskedAsync(int limit, CancellationToken cancellationToken = default) =>
            ReopenAsync(limit, (recorded, indexes) => recorded > 0 && recorded < indexes, ReopenedDetail, cancellationToken);

        /// <summary>
        /// Puts back releases given up on before the record began, so that they are
        /// asked about again and the record says what each index holds. Never run on a
        /// timer: it is as many forum reads as it is given, for answers that will
        /// mostly be the ones already had.
        /// </summary>
        public Task<int> ReopenUnrecordedAsync(int limit, CancellationToken cancellationToken = default) =>
            ReopenAsync(limit, (recorded, _) => recorded == 0, ReopenedUnrecordedDetail, cancellationToken);

        private async Task<int> ReopenAsync(
            int limit, Func<int, int, bool> due, string reason, CancellationToken cancellationToken)
        {
            if (asks is null || chain is null || limit <= 0 || chain.IndexNames.Count == 0)
            {
                return 0;
            }

            var settings = await configuration.GetApplicationSettingsAsync();
            if (!settings.PrepareReleasesEnabled)
            {
                return 0;
            }

            var indexes = chain.IndexNames;
            var recorded = await asks.CountRecordedAsync(ReleaseIndexAskKinds.Resolve, indexes, cancellationToken);
            var unasked = (await store.GetAllAsync(cancellationToken)).Values
                .Where(release => release.Status == SuggestionReleaseStatus.Found
                    && release.Preparation is ReleasePreparationState.Unresolvable
                        or ReleasePreparationState.NeedsMeteredIndex
                    && string.Equals(
                        release.IndexerName, AutoGrabCandidate.AbookLinkIndexerName, StringComparison.OrdinalIgnoreCase)
                    && release.PreparationDetail?.StartsWith(
                        ReleaseUnblockService.BlockedDetailPrefix, StringComparison.Ordinal) != true
                    && due(recorded.GetValueOrDefault(release.Asin.Trim()), indexes.Count))
                // The newest first: what was posted lately is likeliest to be on an index still.
                .OrderByDescending(release => release.CheckedAt)
                .Take(limit)
                .ToList();

            foreach (var release in unasked)
            {
                release.Preparation = ReleasePreparationState.NotPrepared;
                release.PreparationDetail = reason;
                await store.SaveAsync(release, cancellationToken);
            }

            if (unasked.Count > 0)
            {
                logger.LogInformation(
                    "Put {Count} release(s) back to be resolved against {Indexes}. {Reason}",
                    unasked.Count, string.Join(", ", indexes), reason);
            }

            return unasked.Count;
        }
    }
}
