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
    /// Records that a release must not be taken for a book again, and makes the book's
    /// stored answer due so something else can be found for it.
    ///
    /// <para>
    /// One implementation for the two ways a release is lost: the client could not
    /// fetch it, or it arrived and the import would not take it. The second had no
    /// block at all. A book whose import was refused stayed monitored and empty with
    /// the same release still stored as ready, so it was sent again within minutes;
    /// the client threw the grab away as a copy of the one it had just finished, that
    /// was recorded as a "Duplicate" failure, and the row saying what was really wrong
    /// - "4h 29m of the declared 4h 45m, left in the download directory" - was retired
    /// as superseded. Measured 2026-12-06 on Tunnels of Blood and Hurricane Force.
    /// </para>
    /// </summary>
    internal static class ReleaseBlockRecorder
    {
        /// <summary>
        /// A download with no book behind it has nothing to block it for - the search
        /// that would read the block is per book - so it is left alone.
        /// </summary>
        public static async Task BlockAsync(
            IServiceProvider services,
            Download download,
            DownloadFailureReason reason,
            string detail,
            ILogger logger,
            CancellationToken cancellationToken)
        {
            if (!download.AudiobookId.HasValue)
            {
                return;
            }

            try
            {
                var blocklist = services.GetRequiredService<IReleaseBlocklistRepository>();
                await blocklist.AddAsync(BlockedRelease.For(download, reason, detail), cancellationToken);
                logger.LogInformation(
                    "Blocked release '{Title}' for audiobook {AudiobookId} after a {Reason} failure; the next search will pass over it",
                    LogRedaction.SanitizeText(download.Title),
                    download.AudiobookId.Value,
                    reason);

                await MarkStoredReleaseStaleAsync(services, download.AudiobookId.Value, logger, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ex is not OutOfMemoryException && ex is not StackOverflowException)
            {
                // Better to search again without the block than to abandon the book: the
                // worst case is one wasted grab of the release that just failed.
                logger.LogWarning(ex, "Could not block the failed release for download {DownloadId}", download.Id);
            }
        }

        /// <summary>
        /// Makes the stored availability answer due again, so the book is offered a
        /// different release instead of waiting out the thirty days a found release is
        /// normally trusted for.
        ///
        /// The check stores one release per book. Blocking that release without this left
        /// the book holding a pointer to something it may no longer grab, and nothing to
        /// replace it until the next monthly pass - which is how a book could fail and
        /// then sit idle for weeks. The re-check reads the blocklist now, so what it
        /// stores next is a release this book has not already lost.
        /// </summary>
        public static async Task MarkStoredReleaseStaleAsync(
            IServiceProvider services,
            int audiobookId,
            ILogger logger,
            CancellationToken cancellationToken)
        {
            try
            {
                var audiobook = await services.GetRequiredService<IAudiobookRepository>().GetByIdAsync(audiobookId);
                var asin = audiobook?.Asin?.Trim();
                if (string.IsNullOrWhiteSpace(asin))
                {
                    return;
                }

                var store = services.GetRequiredService<ISuggestionReleaseRepository>();
                var stored = await store.GetAsync(asin, cancellationToken);
                if (stored == null)
                {
                    return;
                }

                // Dated to the epoch rather than deleted: the row is the record of what was
                // found, and the worker's "is this due" question only reads the date.
                stored.CheckedAt = DateTime.MinValue;
                await store.SaveAsync(stored, cancellationToken);
                logger.LogInformation(
                    "The stored release for '{Title}' ({Asin}) was blocked, so its availability check is due again",
                    audiobook!.Title,
                    asin);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ex is not OutOfMemoryException && ex is not StackOverflowException)
            {
                logger.LogWarning(
                    ex,
                    "Could not make the stored release for audiobook {AudiobookId} due again",
                    audiobookId);
            }
        }
    }
}
