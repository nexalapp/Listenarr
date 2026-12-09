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
using Listenarr.Application.Audiobooks.Chapters;
using Listenarr.Application.Audiobooks.Tagging;
using Listenarr.Application.Audiobooks.Transcription;
using Listenarr.Domain.Audiobooks.Audit;
using Listenarr.Domain.Audiobooks.Chapters;
using Listenarr.Domain.Common;
using Microsoft.Extensions.Logging;

namespace Listenarr.Application.Audiobooks.Audit
{
    /// <summary>
    /// The audio audit: the first minute of the book's first file and the last three
    /// quarters of a minute of its last, transcribed and judged against the record.
    ///
    /// <para>
    /// Those two stretches are where the credits live. A production reads the title,
    /// the author and often the narrator before the story and again after it, and
    /// nothing else in nine hours says what the book is. Both are heard so a file
    /// whose opening is trimmed still gets judged on its closing.
    /// </para>
    /// </summary>
    public sealed class AudioAuditService(
        IAudiobookRepository audiobookRepository,
        ITagQueueService tagQueue,
        IConfigurationService configurationService,
        IFileSystem fileSystem,
        ILogger<AudioAuditService> logger,
        ITranscriber? transcriber = null,
        TranscriptCache? transcripts = null,
        IAudiobookTagWriter? tagWriter = null,
        ISilenceDetector? silenceDetector = null) : IAudioAuditService
    {
        public static readonly TimeSpan OpeningWindow = TimeSpan.FromSeconds(90);
        public static readonly TimeSpan ClosingWindow = TimeSpan.FromSeconds(90);

        /// <summary>
        /// A final chapter no longer than this is the credits, not the story: the closing
        /// is heard from where it starts rather than from ninety seconds before the end.
        /// </summary>
        public static readonly TimeSpan CreditsChapterMaximum = TimeSpan.FromMinutes(3);

        private readonly BookListener listener = new(fileSystem, logger, transcriber, transcripts, tagWriter, silenceDetector);

        public async Task<TagEnqueueResult> EnqueueAsync(int audiobookId, TagTrigger trigger, CancellationToken cancellationToken = default, bool listenFurther = false)
        {
            var settings = await configurationService.GetApplicationSettingsAsync();
            if (!settings.TranscriptionEnabled || transcriber == null)
            {
                return new TagEnqueueResult(
                    TagEnqueueOutcome.Disabled,
                    Reason: "Listening to a book means transcription. Turn it on in Settings → Metadata Tags.");
            }

            if (trigger == TagTrigger.Automatic && !settings.AudioAuditOnImport)
            {
                return new TagEnqueueResult(TagEnqueueOutcome.Disabled, Reason: "Auditing new imports is switched off.");
            }

            return await tagQueue.EnqueueAudioAuditAsync(audiobookId, trigger, cancellationToken, listenFurther);
        }

        public async Task<AudioAuditResult> AuditAsync(int audiobookId, IProgress<double>? progress = null, CancellationToken cancellationToken = default, bool listenFurther = false)
        {
            var audiobook = await audiobookRepository.GetByIdAsync(audiobookId)
                ?? throw new InvalidOperationException("That audiobook no longer exists.");

            if (transcriber == null)
            {
                throw new InvalidOperationException("Transcription is not available.");
            }

            if (!await transcriber.IsAvailableAsync(cancellationToken))
            {
                // Enqueue refused while transcription was off, so this is the model still
                // on its way down — worth coming back to, not a verdict.
                throw new TranscriptionUnavailableException("The whisper model is still downloading; the audit will be tried again when it has landed.");
            }

            var files = (audiobook.Files ?? [])
                .Where(file => FileUtils.IsAudioFile(file.Path ?? string.Empty))
                .Select(file => (File: file, FullPath: AudiobookFilePaths.ResolveFullPath(audiobook, file)))
                .Where(pair => pair.FullPath != null && fileSystem.FileExists(pair.FullPath))
                .OrderBy(pair => pair.File.Path, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (files.Count == 0)
            {
                throw new InvalidOperationException("This book has no audio files here to listen to.");
            }

            var settings = await configurationService.GetApplicationSettingsAsync();
            var model = ChapterPlanKeys.ModelFor(settings.TranscriptionEnabled, settings.TranscriptionModel);

            var aliasesJson = settings.AuthorAliasesJson;

            // A transcript already on the record is reused when no file has changed since
            // it was taken. Listening costs minutes of CPU and the words do not change;
            // re-judging them does, every time the credits parser learns something. That
            // is what makes a re-run over a whole library affordable.
            //
            // The offset the credits were found at is part of that identity, so it is read
            // back rather than worked out again - otherwise the identity rebuilt here could
            // never equal the one on the record, and the book paid for a fresh transcription
            // on every audit to arrive at words it already had.
            var recorded = AudioAuditFileIdentity.OpeningSkipOf(audiobook.AudioAuditFileIdentity);
            var identity = CurrentFileIdentity(files, model, recorded);
            if (StoredTranscriptIsUsable(audiobook, identity, out var stored))
            {
                logger.LogInformation(
                    "Audio audit of audiobook {AudiobookId}: re-judging the transcript already on record",
                    audiobookId);
                progress?.Report(0.9);
                return await JudgeAndSaveAsync(
                    audiobookId, audiobook, stored!, aliasesJson, identity, cancellationToken);
            }

            // The listening itself is the ear's: one way a book is heard, shared with the
            // rows of Found on disk, which are heard before they are records at all.
            var hearing = await listener.HearAsync(
                new BookToHear(files[0].FullPath!, files[^1].FullPath!, files[^1].File.DurationSeconds, audiobook.Title, audiobook.Authors),
                model,
                listenFurther,
                progress,
                cancellationToken: cancellationToken);

            // Measured again after listening: the files are what the transcript describes
            // as of now, not as of before a long transcription.
            return await JudgeAndSaveAsync(
                audiobookId,
                audiobook,
                hearing.Transcript,
                aliasesJson,
                CurrentFileIdentity(files, model, hearing.CreditsFoundAt),
                cancellationToken);
        }

        /// <summary>
        /// What the two files the audit listens to sound like now, or null when either has no
        /// measured length. Only the first and the last are heard, so only those two decide
        /// whether a stored transcript still describes the book.
        ///
        /// <para>
        /// The audio's length, not the file's. A tag write rewrites the container and leaves
        /// the audio alone, and an identity built from size and modification time threw away
        /// the transcript - and lapsed the acceptance - every time a narrator was corrected.
        /// It also costs nothing to read: the duration is already on the file's record, so
        /// this no longer touches the disk at all.
        /// </para>
        /// </summary>
        private string? CurrentFileIdentity(IReadOnlyList<(AudiobookFile File, string? FullPath)> files, string? model, TimeSpan opening)
        {
            var heard = files.Count == 1 ? new[] { files[0] } : [files[0], files[^1]];
            var durations = new List<TimeSpan>(heard.Length);
            foreach (var (file, _) in heard)
            {
                if (file.DurationSeconds is not { } seconds || seconds <= 0)
                {
                    return null;
                }

                durations.Add(TimeSpan.FromSeconds(seconds));
            }

            return AudioAuditFileIdentity.Of(durations, model, opening.TotalSeconds);
        }

        /// <summary>
        /// Whether the words on the record can stand in for listening again: there is a
        /// transcript, and the files it was taken from are byte-for-byte the size they
        /// were, written when they were. A recording swapped in keeps neither.
        /// </summary>
        private static bool StoredTranscriptIsUsable(Audiobook audiobook, string? identity, out string? transcript)
        {
            transcript = audiobook.AudioAuditHeard;
            return !string.IsNullOrWhiteSpace(transcript)
                && AudioAuditFileIdentity.Matches(audiobook.AudioAuditFileIdentity, identity);
        }

        private async Task<AudioAuditResult> JudgeAndSaveAsync(
            int audiobookId,
            Audiobook audiobook,
            string heard,
            string? aliasesJson,
            string? fileIdentity,
            CancellationToken cancellationToken)
        {
            var aliases = AuthorAliases.Parse(aliasesJson);
            var known = await audiobookRepository.GetKnownNarratorsAsync(cancellationToken);
            var result = AudioIdentityMatcher.Judge(
                heard,
                audiobook.Title,
                audiobook.Authors,
                audiobook.Narrators,
                aliases,
                known);
            var credits = result.Credits;

            await audiobookRepository.SetAudioAuditAsync(
                audiobookId,
                new AudioAuditRecord(result.Verdict, result.Reason, heard, credits, DateTime.UtcNow, fileIdentity),
                cancellationToken);

            logger.LogInformation(
                "Audio audit of audiobook {AudiobookId}: {Verdict} (title {Title:P0}, author {Author:P0})",
                audiobookId,
                result.Verdict,
                result.TitleScore,
                result.AuthorScore);

            return result;
        }
    }
}
