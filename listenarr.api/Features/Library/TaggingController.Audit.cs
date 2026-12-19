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
using Listenarr.Application.Audiobooks.Audit;
using Listenarr.Application.Audiobooks.Transcription;
using Listenarr.Domain.Audiobooks.Audit;
using Microsoft.AspNetCore.Mvc;

namespace Listenarr.Api.Features.Library
{
    /// <summary>Whether the audit's verdict is being overruled, or the override withdrawn.</summary>
    public sealed record AudioAuditAcceptedRequest(bool Accepted = true);

    public sealed partial class TaggingController
    {
        /// <summary>
        /// Queue an audio audit: listen to the book's opening and closing and record
        /// whether they agree with its record. The verdict lands on the book.
        /// </summary>
        /// <response code="202">The audit was queued.</response>
        /// <response code="404">No such audiobook.</response>
        /// <response code="409">Already queued, no audio files, or transcription is off.</response>
        [HttpPost("audiobooks/{audiobookId:int}/audit")]
        public async Task<IActionResult> AuditAudio(
            int audiobookId,
            [FromServices] IAudioAuditService auditor,
            CancellationToken cancellationToken = default,
            [FromQuery] bool listenFurther = false)
        {
            var result = await auditor.EnqueueAsync(audiobookId, TagTrigger.Manual, cancellationToken, listenFurther);
            logger.LogInformation(
                "Audio audit request for audiobook {AudiobookId}: {Outcome} (listening further: {Further})",
                audiobookId,
                result.Outcome,
                listenFurther);
            return ToResponse(result);
        }

        /// <summary>
        /// Whether this book's record can be made to describe the recording on disk, and
        /// what it would say. Stores nothing.
        /// </summary>
        /// <response code="200">The plan: offered or not, and why.</response>
        /// <response code="404">No such audiobook.</response>
        [HttpGet("audiobooks/{audiobookId:int}/recording")]
        public async Task<IActionResult> GetRecordingAdoption(
            int audiobookId,
            [FromServices] IAudiobookRepository audiobooks)
        {
            var book = await audiobooks.GetByIdAsync(audiobookId);
            return book == null ? NotFound(new { message = "No such audiobook." }) : Ok(PlanAdoption(book));
        }

        /// <summary>
        /// Make the record describe the recording on disk: the narrator heard and the length
        /// measured, both locked so a metadata refresh does not put the catalogue's back.
        /// The book's own facts are kept.
        /// </summary>
        /// <response code="200">Adopted; the plan that was applied.</response>
        /// <response code="404">No such audiobook.</response>
        /// <response code="409">Not offered for this book, with the reason.</response>
        [HttpPost("audiobooks/{audiobookId:int}/recording")]
        public async Task<IActionResult> AdoptRecording(
            int audiobookId,
            [FromServices] IAudiobookRepository audiobooks,
            [FromServices] IRetagOnEdit? retag = null)
        {
            var book = await audiobooks.GetByIdAsync(audiobookId);
            if (book == null)
            {
                return NotFound(new { message = "No such audiobook." });
            }

            var plan = PlanAdoption(book);
            if (!plan.Offered)
            {
                return Conflict(new { message = plan.Reason });
            }

            var taggedBefore = TaggedFields.Fingerprint(book);
            var locks = new List<string>();
            if (plan.Narrators != null)
            {
                book.Narrators = [.. plan.Narrators];
                locks.Add(LockableFields.Narrators);
            }

            if (plan.RuntimeMinutes != null)
            {
                book.Runtime = plan.RuntimeMinutes;
                locks.Add(LockableFields.Runtime);
            }

            book.LockedFields = [.. (book.LockedFields ?? []).Union(locks, StringComparer.OrdinalIgnoreCase)];
            await audiobooks.UpdateAsync(book);
            if (retag != null)
            {
                // The narrator is written into the composer tag, so the file has to follow.
                await retag.QueueIfChangedAsync(
                    audiobookId,
                    taggedBefore,
                    TaggedFields.Fingerprint(book),
                    "recording adopted",
                    CancellationToken.None);
            }

            logger.LogInformation(
                "Audiobook {AudiobookId} adopted its recording: narrators {Narrators}, runtime {Runtime} min",
                audiobookId,
                plan.Narrators == null ? "(kept)" : string.Join(", ", plan.Narrators),
                plan.RuntimeMinutes?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "(kept)");
            return Ok(plan);
        }

        private static RecordingAdoptionPlan PlanAdoption(Audiobook book) => RecordingAdoption.Plan(
            book.AudioAuditVerdict,
            book.AudioAuditHeardNarrator,
            book.AudioAuditHeard,
            (book.Files ?? []).Sum(file => file.DurationSeconds ?? 0),
            book.Runtime);

        /// <summary>
        /// Overrule the audit for one book: someone listened and the record is right.
        /// The verdict is kept and shown, but the book stops being offered for repair.
        /// Pinned to the files as they are now, so a recording swapped in later is
        /// judged on its own.
        /// </summary>
        /// <response code="200">Accepted, or the acceptance withdrawn.</response>
        /// <response code="404">No such audiobook.</response>
        /// <response code="409">The book has not been listened to, so there is nothing to overrule.</response>
        [HttpPost("audiobooks/{audiobookId:int}/audit/accepted")]
        public async Task<IActionResult> SetAudioAuditAccepted(
            int audiobookId,
            [FromBody] AudioAuditAcceptedRequest? request,
            [FromServices] IAudiobookRepository audiobooks,
            [FromServices] TimeProvider timeProvider,
            CancellationToken cancellationToken = default)
        {
            var accepted = request?.Accepted ?? true;
            var book = await audiobooks.GetByIdAsync(audiobookId);
            if (book == null)
            {
                return NotFound(new { message = "No such audiobook." });
            }

            var saved = await audiobooks.SetAudioAuditAcceptedAsync(
                audiobookId, accepted, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
            if (!saved)
            {
                return Conflict(new
                {
                    message = "This book has not been listened to yet, so there is no verdict to overrule."
                });
            }

            logger.LogInformation(
                "Audio audit for audiobook {AudiobookId} {State} by hand",
                audiobookId,
                accepted ? "accepted" : "no longer accepted");
            return Ok(new { audiobookId, accepted });
        }

        /// <summary>
        /// Where the whisper model stands: on disk, downloading, missing, or failed. Asks
        /// about the configured model unless <c>model</c> names another.
        /// </summary>
        /// <response code="200">The model's status.</response>
        [HttpGet("transcription/model")]
        public async Task<IActionResult> GetTranscriptionModel(
            [FromServices] ITranscriber? transcriber,
            [FromQuery] string? model = null,
            CancellationToken cancellationToken = default)
        {
            if (transcriber == null)
            {
                return Ok(new { model, state = "missing", sizeBytes = (long?)null, error = "Transcription is not built into this server." });
            }

            return Ok(ToModelResponse(await transcriber.GetModelStatusAsync(model, cancellationToken)));
        }

        /// <summary>
        /// Start downloading a whisper model so the first transcription does not wait on
        /// it. Returns at once with the model's status; poll the GET to watch it land.
        /// </summary>
        /// <response code="200">The download is running, or the model is already on disk.</response>
        /// <response code="400">Not a model this server knows.</response>
        [HttpPost("transcription/model")]
        public async Task<IActionResult> DownloadTranscriptionModel(
            [FromServices] ITranscriber? transcriber,
            [FromBody] DownloadModelRequest request,
            CancellationToken cancellationToken = default)
        {
            if (transcriber == null)
            {
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new { reason = "Transcription is not built into this server." });
            }

            try
            {
                var status = await transcriber.DownloadModelAsync(request.Model, cancellationToken);
                logger.LogInformation("Whisper model {Model} download requested: {State}", request.Model, status.State);
                return Ok(ToModelResponse(status));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { reason = ex.Message });
            }
        }

        private static object ToModelResponse(TranscriptionModelStatus status) => new
        {
            model = status.Model,
            state = status.State.ToString().ToLowerInvariant(),
            sizeBytes = status.SizeBytes,
            error = status.Error
        };
    }

    public sealed class DownloadModelRequest
    {
        public string Model { get; set; } = "base.en";
    }
}
