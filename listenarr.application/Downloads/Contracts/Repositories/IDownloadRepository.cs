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

namespace Listenarr.Application.Downloads.Contracts.Repositories
{
    public interface IDownloadRepository
    {
        Task<Download> AddAsync(Download download);
        Task<Download?> FindAsync(string id);
        Task UpdateAsync(Download download);
        Task UpdateMetadataAsync(string id, string key, object? value);
        Task RemoveAsync(string id);
        Task<List<Download>> GetAllAsync();
        Task<List<Download>> GetQueueDisplayCandidatesAsync();
        Task<List<Download>> GetQueueMatchingCandidatesAsync();
        Task<List<string>> GetKnownClientItemIdsAsync();
        Task<List<Download>> GetByClientAsync(string clientId);
        Task<Download?> GetByIdAsync(string id);
        Task<List<Download>> GetByIdsAsync(IEnumerable<string> ids);
        Task<List<Download>> GetByAudiobookIdAsync(int audiobookId, CancellationToken ct = default);
        /// <summary>Returns downloads in Completed/ImportPending/Processing status ordered by CompletedAt, for processing job creation.</summary>
        Task<List<Download>> GetCompletionCandidatesAsync(int limit);

        /// <summary>
        /// Get all active downloads from database
        /// Include: 
        /// - Queued, Downloading, Paused, Processing (actively being monitored)
        /// - Completed without FinalPath (completed in client but not yet imported)
        /// - ImportPending without FinalPath (import attempted but still unresolved)
        /// - Moved with DownloadClientId (imported but deferred client removal pending;
        ///   we keep polling so CanBeRemoved metadata stays fresh for ProcessDeferredRemovalsAsync)
        /// Exclude:
        /// - ImportBlocked (blocked due to repeated failures, no point in retrying)
        /// - Failed, Cancelled (terminal states)
        /// </summary>
        Task<List<Download>> GetActiveAsync();

        /// <summary>
        /// The downloads that are waiting on an import: ImportPending, ImportBlocked,
        /// Paused - a download paused at the client is waiting on an import that will
        /// never be asked for - and Completed, which is where a download sits if its
        /// import finished but nothing wrote the result back to the row.
        ///
        /// Its own query rather than a filter over everything, because it runs on a timer
        /// and the download table only grows - reading the whole of it on a schedule is
        /// how the queue snapshot became unusable.
        /// </summary>
        Task<List<Download>> GetAwaitingImportAsync(CancellationToken ct = default);

        /// <summary>
        /// The downloads that have failed for good: Failed, and ImportBlocked. Its own
        /// query for the same reason as the one above - it runs on a timer.
        /// </summary>
        Task<List<Download>> GetSettledFailuresAsync(CancellationToken ct = default);

        /// <summary>Returns the most recent <paramref name="count"/> downloads ordered by StartedAt descending.</summary>
        Task<List<Download>> GetRecentAsync(int count);
        /// <summary>Returns distinct audiobook IDs for downloads whose status is in <paramref name="statuses"/>.</summary>
        Task<List<int>> GetActiveAudiobookIdsAsync(IEnumerable<DownloadStatus> statuses);
    }
}
