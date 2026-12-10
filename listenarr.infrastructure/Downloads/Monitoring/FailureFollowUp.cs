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

using Listenarr.Application.Audiobooks.Suggestions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.Downloads.Monitoring
{
    /// <summary>
    /// Whether a book has already lost its allowance of grabs for the day.
    ///
    /// <para>
    /// This used to count the book's failed download rows. Those rows are now taken out
    /// of Activity once nothing is left to do about them, which would have reset the
    /// count to nothing every time and let a book posted badly a dozen times over spend
    /// the night working through all of them. The history keeps every failure whatever
    /// happens to the row, and a refused import is as much a lost grab as a failed
    /// download, so both are counted there.
    /// </para>
    /// </summary>
    public static class FailureAllowance
    {
        public static async Task<bool> ExhaustedAsync(
            IHistoryRepository history,
            int audiobookId,
            DateTime nowUtc,
            CancellationToken cancellationToken)
        {
            var since = nowUtc.AddDays(-1);
            var events = await history.GetByAudiobookIdAsync(audiobookId, cancellationToken);
            return events.Count(entry =>
                entry.Timestamp >= since
                && entry.EventType is HistoryEvents.DownloadFailed or HistoryEvents.ImportFailed) >= DownloadFailurePolicy.MaxAutomaticAttemptsPerDay;
        }
    }

    /// <summary>
    /// Records that no indexer holds a release a book could use, after a failure whose
    /// re-search came back with nothing. Shared by the two places a grab can be lost: the
    /// client reporting a failure, and the import refusing what arrived.
    /// </summary>
    public static class UnobtainableRecorder
    {
        public static async Task RecordAsync(
            IServiceProvider services,
            Audiobook audiobook,
            ILogger logger,
            CancellationToken cancellationToken)
        {
            var asin = audiobook.Asin?.Trim();
            if (string.IsNullOrWhiteSpace(asin))
            {
                return;
            }

            try
            {
                var store = services.GetRequiredService<ISuggestionReleaseRepository>();
                var stored = await store.GetAsync(asin, cancellationToken) ?? new SuggestionRelease { Asin = asin };
                stored.Status = SuggestionReleaseStatus.NotFound;
                stored.CheckedAt = DateTime.UtcNow;
                stored.Detail = "Every indexer was asked after a failed grab and none held a release this book could use.";
                // The release it used to point at is the one that just failed and is now
                // blocked, so keeping any of it would offer the book back its own failure.
                stored.IndexerName = null;
                stored.ReleaseTitle = null;
                stored.SizeBytes = null;
                stored.ProtectedResult = null;
                stored.ProtectedNzbUrl = null;
                stored.Preparation = ReleasePreparationState.NotPrepared;
                stored.PreparationDetail = null;
                stored.PreparedAt = null;
                stored.PayloadFingerprint = null;
                stored.ResolvedVia = null;
                await store.SaveAsync(stored, cancellationToken);

                logger.LogInformation(
                    "No indexer holds a release for '{Title}' that it has not already lost; recorded as unobtainable for now",
                    LogRedaction.SanitizeText(audiobook.Title));
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ex is not OutOfMemoryException && ex is not StackOverflowException)
            {
                logger.LogWarning(ex, "Could not record audiobook {AudiobookId} as unobtainable", audiobook.Id);
            }
        }
    }
}
