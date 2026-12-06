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

using Listenarr.Application.Audiobooks.Suggestions;
using Microsoft.Extensions.Logging;

namespace Listenarr.Application.Downloads.Blocklist
{
    /// <summary>Lifts a block, and sees that the book is looked for again because of it.</summary>
    public interface IReleaseUnblockService
    {
        /// <summary>Unblocks one release. False when there is no such block.</summary>
        Task<bool> UnblockAsync(int blockedReleaseId, CancellationToken cancellationToken = default);

        /// <summary>Unblocks every release blocked for one book, and says how many there were.</summary>
        Task<int> UnblockAudiobookAsync(int audiobookId, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Removing a block is half of trying a release again. The other half is the answer
    /// stored for the book, which the block rewrote on its way in.
    ///
    /// <para>
    /// When a grab fails the release is blocked and the book is searched for again;
    /// finding nothing else, the book is recorded as held by nobody and left for a
    /// week, or its release is written off with "Unblock it to try this release
    /// again". Unblocking then removed the block and nothing more, so the promise in
    /// that sentence was not kept: the book sat out its week, or stayed written off,
    /// with the release it wanted free to take the whole time. Measured 2026-12-06,
    /// when 92 releases had been blocked for a password this code had failed to send:
    /// lifting the blocks alone would have brought none of the 84 books back before
    /// the following weekend.
    /// </para>
    ///
    /// <para>
    /// So the stored answer is dated to the epoch, which is how the block itself says
    /// "ask again" - the checker reads nothing but that date - and a release written
    /// off for being blocked stops saying so.
    /// </para>
    /// </summary>
    public sealed class ReleaseUnblockService(
        IReleaseBlocklistRepository blocklist,
        IAudiobookRepository audiobooks,
        ISuggestionReleaseRepository releases,
        ILogger<ReleaseUnblockService> logger) : IReleaseUnblockService
    {
        /// <summary>How a release written off for its block begins what it says of itself.</summary>
        public const string BlockedDetailPrefix = "Blocked on ";

        public async Task<bool> UnblockAsync(int blockedReleaseId, CancellationToken cancellationToken = default)
        {
            var entry = await blocklist.FindAsync(blockedReleaseId, cancellationToken);
            if (entry is null || !await blocklist.DeleteAsync(blockedReleaseId, cancellationToken))
            {
                return false;
            }

            if (entry.AudiobookId is { } audiobookId)
            {
                await LookAgainAsync(audiobookId, cancellationToken);
            }

            return true;
        }

        public async Task<int> UnblockAudiobookAsync(int audiobookId, CancellationToken cancellationToken = default)
        {
            var removed = await blocklist.DeleteForAudiobookAsync(audiobookId, cancellationToken);
            if (removed > 0)
            {
                await LookAgainAsync(audiobookId, cancellationToken);
            }

            return removed;
        }

        private async Task LookAgainAsync(int audiobookId, CancellationToken cancellationToken)
        {
            // The block is gone whatever happens here, so a failure to requeue is
            // reported and not thrown: the book comes round by itself in time.
            try
            {
                var key = (await audiobooks.GetByIdAsync(audiobookId))?.Asin?.Trim();
                if (string.IsNullOrWhiteSpace(key) || await releases.GetAsync(key, cancellationToken) is not { } stored)
                {
                    return;
                }

                stored.CheckedAt = DateTime.MinValue;
                if (stored.Preparation == ReleasePreparationState.Unresolvable
                    && stored.PreparationDetail?.StartsWith(BlockedDetailPrefix, StringComparison.Ordinal) == true)
                {
                    stored.Preparation = ReleasePreparationState.NotPrepared;
                    stored.PreparationDetail = null;
                }

                await releases.SaveAsync(stored, cancellationToken);
                logger.LogInformation(
                    "A release was unblocked for audiobook {AudiobookId}, so its availability check is due again",
                    audiobookId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException and not StackOverflowException)
            {
                logger.LogWarning(ex, "Could not make audiobook {AudiobookId} due for a check after unblocking", audiobookId);
            }
        }
    }
}
