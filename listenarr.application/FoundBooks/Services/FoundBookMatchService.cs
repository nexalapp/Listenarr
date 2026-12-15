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
using Listenarr.Application.FoundBooks.Contracts;
using Listenarr.Domain.Audiobooks.Audit;
using Listenarr.Domain.Audiobooks.Chapters;
using Listenarr.Domain.FoundBooks;
using Microsoft.Extensions.Logging;

namespace Listenarr.Application.FoundBooks.Services
{
    public sealed record FoundBookMatchChoice(
        string? Asin,
        string? Title,
        string? Author,
        string? Source,
        string? ImageUrl,
        double? Confidence,
        int? RuntimeSeconds = null,
        IReadOnlyList<string>? Narrators = null,
        string? Region = null,
        string? EditionJson = null);

    public sealed record FoundBookListenResult(AudioCredits Credits, string Transcript);

    public interface IFoundBookMatchService
    {
        /// <summary>Remember a catalogue match on the row; null clears it.</summary>
        Task<FoundBook?> SetMatchAsync(int id, FoundBookMatchChoice? choice, CancellationToken cancellationToken = default);

        /// <summary>
        /// Hear the opening of the book's first file and read the spoken credits out of
        /// it. Listens whatever the transcription setting says — the setting governs
        /// listening to every scanned book, not identifying one whose tags say nothing.
        /// Throws <see cref="TranscriptionUnavailableException"/> while the model downloads.
        /// </summary>
        Task<FoundBookListenResult?> ListenAsync(int id, CancellationToken cancellationToken = default);

        /// <summary>
        /// The offered rows that have not been heard as they now are, most wanted first:
        /// books the library is waiting for, then books it does not know, then copies of
        /// ones it already holds.
        /// </summary>
        Task<IReadOnlyList<int>> WaitingToBeHeardAsync(CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// The match a row carries, and the ear that helps choose one. Nothing here moves a
    /// file; a match is a note on the row until Import acts on it.
    /// </summary>
    public sealed class FoundBookMatchService(
        IFoundBookRepository repository,
        IConfigurationService configurationService,
        IFileSystem fileSystem,
        TimeProvider timeProvider,
        ILogger<FoundBookMatchService> logger,
        ITranscriber? transcriber = null,
        TranscriptCache? transcripts = null,
        IFoundBookIdentityService? identity = null,
        BookListener? listener = null) : IFoundBookMatchService
    {
        private BookListener Listener { get; } = listener ?? new BookListener(fileSystem, logger, transcriber, transcripts);

        public async Task<FoundBook?> SetMatchAsync(int id, FoundBookMatchChoice? choice, CancellationToken cancellationToken = default)
        {
            var updated = await repository.UpdateAsync(id, row =>
            {
                row.MatchAsin = Clip(choice?.Asin, 32);
                row.MatchTitle = Clip(choice?.Title, 500);
                row.MatchAuthor = Clip(choice?.Author, 500);
                row.MatchSource = Clip(choice?.Source, 64);
                row.MatchImageUrl = Clip(choice?.ImageUrl, 2000);
                row.MatchConfidence = choice?.Confidence is { } c ? Math.Clamp(c, 0, 1) : null;
                // Zero is kept: it says the edition's length was asked for and is not known,
                // which an edition vouched for by Open Library always is.
                row.MatchRuntimeSeconds = choice?.RuntimeSeconds is >= 0 ? choice.RuntimeSeconds : null;
                row.MatchEditionJson = choice?.EditionJson;
                row.MatchNarrators = Clip(FoundBookIdentityService.JoinNames(choice?.Narrators), 500);
                row.MatchRegion = Clip(choice?.Region?.Trim().ToLowerInvariant(), 8);
            }, cancellationToken);
            if (!updated)
            {
                return null;
            }

            return identity != null
                ? await identity.RejudgeAsync(id, cancellationToken)
                : await repository.GetAsync(id, cancellationToken);
        }

        public async Task<FoundBookListenResult?> ListenAsync(int id, CancellationToken cancellationToken = default)
        {
            var row = await repository.GetAsync(id, cancellationToken);
            if (row == null)
            {
                return null;
            }

            var settings = await configurationService.GetApplicationSettingsAsync();
            if (transcriber == null)
            {
                throw new InvalidOperationException("Transcription is not available in this host.");
            }

            if (!await transcriber.IsAvailableAsync(TranscriptionPolicy.Always, cancellationToken))
            {
                throw new TranscriptionUnavailableException("The whisper model is still downloading; try again in a minute.");
            }

            var audio = FoundBookHearing.Files(row).Where(f => fileSystem.FileExists(f.Path)).ToList();
            if (audio.Count == 0)
            {
                throw new InvalidOperationException("This book has no audio file here to listen to.");
            }

            // The same ear the audit uses, at the same windows: the opening, the hunt for
            // credits behind an ident or a foreword, and the close of the last file. What
            // is heard here is what the record will be judged on once it is one.
            var model = ChapterPlanKeys.ModelFor(transcriptionEnabled: true, settings.TranscriptionModel);
            var hearing = await Listener.HearAsync(
                new BookToHear(
                    audio[0].Path,
                    audio[^1].Path,
                    audio[^1].Probe is { Succeeded: true } last ? last.DurationSeconds : null,
                    row.MatchTitle ?? row.DetectedTitle,
                    [.. new[] { row.MatchAuthor, row.DetectedAuthor }.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name!)]),
                model,
                policy: TranscriptionPolicy.Always,
                cancellationToken: cancellationToken);
            var text = hearing.Transcript;
            var credits = AudioCreditsParser.Parse(text);
            var heardIdentity = FoundBookHearing.IdentityOf(audio, model, hearing.CreditsFoundAt);

            var now = timeProvider.GetUtcNow().UtcDateTime;
            await repository.UpdateAsync(id, r =>
            {
                r.HeardTitle = Clip(credits.Title, 500);
                r.HeardAuthor = Clip(credits.Author, 500);
                r.HeardNarrator = Clip(credits.Narrator, 500);
                r.HeardTranscript = text;
                r.HeardAt = now;
                r.HeardIdentity = Clip(heardIdentity, 200);
            }, cancellationToken);

            logger.LogInformation(
                "Listened to found book {Id}: title {Title}, author {Author}, narrator {Narrator}",
                id,
                credits.Title ?? "-",
                credits.Author ?? "-",
                credits.Narrator ?? "-");

            if (identity != null)
            {
                await identity.RejudgeAsync(id, cancellationToken);
            }

            return new FoundBookListenResult(credits, text);
        }

        public async Task<IReadOnlyList<int>> WaitingToBeHeardAsync(CancellationToken cancellationToken = default)
        {
            var settings = await configurationService.GetApplicationSettingsAsync();
            var model = ChapterPlanKeys.ModelFor(transcriptionEnabled: true, settings.TranscriptionModel);
            return (await repository.GetAllAsync(cancellationToken))
                .Where(row => row.State == FoundBookState.Pending
                    && row.Completeness != FoundBookCompleteness.Corrupt
                    && FoundBookHearing.NeedsListening(row, model))
                .OrderBy(row => row.LibraryStatus switch
                {
                    FoundBookLibraryStatus.Wanted => 0,
                    FoundBookLibraryStatus.New => 1,
                    _ => 2
                })
                .ThenBy(row => row.Id)
                .Select(row => row.Id)
                .ToList();
        }

        private static string? Clip(string? value, int max) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Length <= max ? value : value[..max];
    }
}
