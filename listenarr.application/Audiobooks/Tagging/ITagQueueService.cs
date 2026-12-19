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
using Listenarr.Domain.Audiobooks.Chapters;

namespace Listenarr.Application.Audiobooks.Tagging
{
    /// <summary>Why a book was not queued for tagging. A refusal is reported, never swallowed.</summary>
    public enum TagEnqueueOutcome
    {
        Queued,

        /// <summary>An active job for this book already exists.</summary>
        AlreadyQueued,

        /// <summary>The book has no M4B files whose tags could be written.</summary>
        NothingToTag,

        /// <summary>No ffmpeg is installed, so queueing would only produce a failed job.</summary>
        WriterUnavailable,

        /// <summary>Automatic tagging is switched off and this was not a manual request.</summary>
        Disabled,

        /// <summary>The audiobook does not exist.</summary>
        NotFound
    }

    public sealed record TagEnqueueResult(
        TagEnqueueOutcome Outcome,
        Guid? JobId = null,
        string? Reason = null)
    {
        public bool Queued => Outcome == TagEnqueueOutcome.Queued;
    }

    /// <summary>
    /// The durable queue of tag-writing runs.
    ///
    /// Rewriting a book-sized container across a NAS share is slow, so it never runs on
    /// an import's critical path. Every entry point enqueues and returns; a worker does
    /// the work and reports progress.
    /// </summary>
    public interface ITagQueueService
    {
        /// <summary>
        /// Queue a tag write, or explain why one was not queued. A manual request ignores
        /// the automatic-tagging setting; everything else still applies.
        /// </summary>
        /// <remarks>
        /// <c>selectedTags</c> names the tags to write, or is null for every tag the
        /// mapping allows. <c>values</c> carries what the operator typed in the preview,
        /// replacing what those tags' patterns would produce. <c>fileIds</c> names which
        /// of the book's files to write, or is null for all of them — a book's parts are
        /// not always the same work. All three narrow this run only and none touches the
        /// settings.
        /// </remarks>
        Task<TagEnqueueResult> EnqueueAsync(
            int audiobookId,
            TagTrigger trigger,
            IReadOnlyCollection<string>? selectedTags = null,
            IReadOnlyDictionary<string, string>? values = null,
            IReadOnlyCollection<int>? fileIds = null,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Queue a chapter rewrite for the given files, each with the list it will be
        /// written with. The same queue and the same one-active-job-per-book rule as a
        /// tag write, because both replace the book's files through the same path.
        /// </summary>
        Task<TagEnqueueResult> EnqueueChapterRepairAsync(
            int audiobookId,
            IReadOnlyDictionary<int, ChapterPlan> plans,
            TagTrigger trigger,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Queue putting the book's cover into those of its M4B files that carry none.
        /// No tag is changed and a file that already has art is not touched. The same
        /// one-write-per-book rule as a tag write, through the same publication path.
        /// </summary>
        Task<TagEnqueueResult> EnqueueCoverAsync(
            int audiobookId,
            TagTrigger trigger,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Queue an audio audit for a book. Its own deduplication key, because it writes
        /// nothing and may wait beside a tag write for the same book.
        /// </summary>
        Task<TagEnqueueResult> EnqueueAudioAuditAsync(
            int audiobookId,
            TagTrigger trigger,
            CancellationToken cancellationToken = default,
            bool listenFurther = false);

        /// <summary>Queue an audio-quality probe for a book. Writes nothing to any file; its own key.</summary>
        Task<TagEnqueueResult> EnqueueAudioQualityProbeAsync(
            int audiobookId,
            TagTrigger trigger,
            CancellationToken cancellationToken = default);

        /// <summary>Queue the working-out of a chapter fix for a book's files. Writes nothing; its own key.</summary>
        Task<TagEnqueueResult> EnqueueChapterPlanAsync(
            int audiobookId,
            IReadOnlyCollection<int> fileIds,
            TagTrigger trigger,
            CancellationToken cancellationToken = default);

        /// <summary>Re-queue a terminal job that is allowed to retry.</summary>
        Task<TagEnqueueResult> RetryAsync(Guid jobId, CancellationToken cancellationToken = default);

        /// <summary>
        /// Stop a tag write the operator no longer wants. Refused once the job is holding
        /// the book's only copy: at that point the original has already been removed to
        /// make room, and abandoning the job would strand the replacement.
        /// </summary>
        Task<JobControlResult> CancelAsync(
            Guid jobId,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Clear a finished tag write out of Activity, refusing for the same reason
        /// <see cref="CancelAsync"/> does.
        /// </summary>
        Task<JobControlResult> DismissAsync(
            Guid jobId,
            CancellationToken cancellationToken = default);

        Task<TagJob?> GetJobAsync(Guid jobId, CancellationToken cancellationToken = default);

        /// <summary>The active job for one book, if any. Drives the book page's button state.</summary>
        Task<TagJob?> GetActiveJobForAudiobookAsync(
            int audiobookId,
            CancellationToken cancellationToken = default);

        /// <summary>Every job worth showing in Activity: active, plus recent terminal ones.</summary>
        Task<IReadOnlyList<TagJob>> GetVisibleJobsAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Take the next job whose lease is free and whose retry time has arrived, marking
        /// it Running under <paramref name="leaseOwner"/>. Returns null when there is none.
        /// </summary>
        Task<TagJob?> ClaimNextAsync(string leaseOwner, CancellationToken cancellationToken = default);

        /// <summary>
        /// Extend the lease of a job still being worked. Returns false when the lease has
        /// been lost, which means another worker owns the job and this one must stop.
        /// </summary>
        Task<bool> HeartbeatAsync(Guid jobId, string leaseOwner, CancellationToken cancellationToken = default);

        Task ReportProgressAsync(
            Guid jobId,
            TagJobPhase phase,
            double progress,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Remember that this job holds a verified rewrite it has not published, and that
        /// the library file it replaces has already been removed.
        ///
        /// Written before the original is removed, not after: a crash between the two
        /// must leave a row pointing at the replacement, never a book whose only copy has
        /// gone with nothing recording where the other one is.
        /// </summary>
        Task RecordPendingPublicationAsync(
            Guid jobId,
            int fileId,
            string outputPath,
            long outputLength,
            string destinationPath,
            CancellationToken cancellationToken = default);

        /// <summary>Forget a pending publication, because it has been published.</summary>
        Task ClearPendingPublicationAsync(Guid jobId, CancellationToken cancellationToken = default);

        Task CompleteAsync(Guid jobId, int tagsWritten, CancellationToken cancellationToken = default);

        /// <summary>
        /// Record a failed attempt. Schedules another attempt when one is left and the
        /// failure is worth retrying; otherwise the job becomes terminally failed.
        /// </summary>
        Task FailAsync(
            Guid jobId,
            TagWriteFailureKind failureKind,
            string error,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// Return jobs abandoned by a previous process to the queue. Called at startup,
        /// because a job left Running by a restart owns a lease nobody will renew.
        /// </summary>
        Task RecoverAbandonedJobsAsync(CancellationToken cancellationToken = default);
    }
}
