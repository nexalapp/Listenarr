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
using Microsoft.Extensions.Logging;

namespace Listenarr.Application.Audiobooks.Audit
{
    /// <summary>The two files a book is heard in, and what it is expected to call itself.</summary>
    /// <param name="FirstPath">The file the book opens in.</param>
    /// <param name="LastPath">The file it closes in; the same one for a single-file book.</param>
    /// <param name="LastDurationSeconds">How long the last file runs, or null when that was never measured.</param>
    /// <param name="Title">The title to listen for, which decides whether the opening was swallowed.</param>
    /// <param name="Authors">The authors to listen for.</param>
    public sealed record BookToHear(
        string FirstPath,
        string LastPath,
        double? LastDurationSeconds,
        string? Title,
        IReadOnlyList<string>? Authors);

    /// <param name="Transcript">The opening, then the closing after <see cref="AudioAuditTranscript.ClosingMarker"/> when one was heard.</param>
    /// <param name="CreditsFoundAt">How far in the hunt for the credits got; zero when there was nothing to hunt for.</param>
    public sealed record BookHearing(string Transcript, TimeSpan CreditsFoundAt);

    /// <summary>
    /// The ear: the opening of a book's first file and the close of its last, as text.
    ///
    /// <para>
    /// This was the middle of <see cref="AudioAuditService"/> until 2026-12-09, when the
    /// Found on disk rows needed to be heard the same way before they are imported. It is
    /// one class so there is one way a book is listened to: a row heard here and the
    /// record it becomes are judged on the same words, taken from the same windows, and
    /// every rule about where those windows go - learned one book at a time - is learned
    /// once.
    /// </para>
    /// </summary>
    public sealed class BookListener(
        IFileSystem fileSystem,
        ILogger logger,
        ITranscriber? transcriber = null,
        TranscriptCache? transcripts = null,
        IAudiobookTagWriter? tagWriter = null,
        ISilenceDetector? silenceDetector = null)
    {
        /// <summary>Whether there is anything to listen with.</summary>
        public bool CanListen => transcriber != null;

        /// <param name="book">What to hear.</param>
        /// <param name="model">The model the words are taken with, which keys the transcript cache.</param>
        /// <param name="listenFurther">Leave no gaps in the hunt for the credits and carry it out to five minutes.</param>
        /// <param name="progress">Told twice: once the opening is heard, once the closing is.</param>
        /// <param name="policy">
        /// Whether the transcription setting is consulted. A person pressing Listen on a
        /// row is listening whatever the setting says; the audit is not.
        /// </param>
        /// <param name="cancellationToken">Cancellation.</param>
        public async Task<BookHearing> HearAsync(
            BookToHear book,
            string? model,
            bool listenFurther = false,
            IProgress<double>? progress = null,
            TranscriptionPolicy policy = TranscriptionPolicy.WhenEnabled,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(book);
            if (transcriber == null)
            {
                throw new InvalidOperationException("Transcription is not available.");
            }

            // Two stretches to hear, so two steps of progress; whisper gives no rate to
            // estimate from, and a bar that moves twice beats one that does not move.
            //
            // Always from the very start. The opening window used to begin after the shop's
            // ident, which meant the first thing said was never heard and had to be salvaged
            // from whatever was on the record - a book whose opening line is its own title
            // lost the title that way, and re-listening stacked copies of the passage it had
            // just re-read. The credits are hunted for separately below, in windows of their
            // own, so this one has no reason to skip anything.
            progress?.Report(0.1);
            var heardOpening = await HearAsync(book.FirstPath, TimeSpan.Zero, AudioAuditService.OpeningWindow, model, policy, cancellationToken);

            // What came back names neither the book nor anyone who made it, so the credits
            // are in there somewhere and whisper did not read them. Hunt: short windows,
            // walking in, stopping at the first that reads like credits.
            //
            // One offset is not enough, and the obvious one is wrong more often than not. The
            // pause rule stops where the ident ends, and on The Barsoom Project that is
            // exactly where nine seconds of music begin, so every window from there comes
            // back as "[music]" and nothing else - at seventeen seconds, at thirty, at
            // eighty-eight. Eight seconds further in, with the music behind it, whisper reads
            // "Audible Frontiers presents The Barsoom Project. Written by Larry Niven and
            // Stephen Barnes and narrated by Stefan Rudnicki": the title, both authors and
            // the narrator, none of which is spoken anywhere else in the recording.
            var found = TimeSpan.Zero;
            if (OpeningIdent.LooksSwallowed(heardOpening, book.Title, book.Authors))
            {
                var afterIdent = await OpeningStartAsync(book.FirstPath, cancellationToken);
                var pastFrontMatter = false;
                foreach (var at in OpeningIdent.CreditsProbes(afterIdent, listenFurther))
                {
                    // Recorded as it is tried, so that a hunt which finds nothing is still a
                    // hunt that happened. Left off the identity it would be run again on
                    // every audit, for a book already known to have nothing to find.
                    found = at;
                    var credits = await HearAsync(book.FirstPath, at, OpeningIdent.CreditsWindow, model, policy, cancellationToken);

                    // Only taken when it really found them. A book that simply opens on its
                    // story has nothing to find, and a window that merely starts later is
                    // how 2001: A Space Odyssey lost its title. What it found goes in front,
                    // because the parser takes the first thing that reads like a credit.
                    if (AudioCreditsParser.LooksLikeOpeningCredits(credits))
                    {
                        heardOpening = string.IsNullOrWhiteSpace(heardOpening)
                            ? credits
                            : credits + "\n" + heardOpening;
                        break;
                    }

                    if (listenFurther)
                    {
                        continue;
                    }

                    // The book proper has started. Nothing is read in front of the credits
                    // after this, so there is nothing ahead to find.
                    if (FrontMatter.IsBookStarting(credits))
                    {
                        break;
                    }

                    // A foreword, an introduction, an author's note: not the story, and a
                    // recording that announces itself after one has not had its chance yet.
                    // Crawling through five minutes of it twenty seconds at a time would
                    // spend the whole budget on prose, so where the file carries chapter
                    // marks, step to the one after this and look there instead - that is
                    // where a delayed announcement sits.
                    if (FrontMatter.IsHeading(credits))
                    {
                        pastFrontMatter = true;
                        var boundary = await NextChapterStartAsync(book.FirstPath, at, cancellationToken);
                        if (boundary is { } start)
                        {
                            found = start;
                            var atBoundary = await HearAsync(book.FirstPath, start, OpeningIdent.CreditsWindow, model, policy, cancellationToken);
                            if (AudioCreditsParser.LooksLikeOpeningCredits(atBoundary))
                            {
                                heardOpening = string.IsNullOrWhiteSpace(heardOpening)
                                    ? atBoundary
                                    : atBoundary + "\n" + heardOpening;
                            }

                            // Either way the front matter has been stepped over, and what
                            // follows it is the book. Walking on through the foreword would
                            // find the same prose a dozen more times.
                            break;
                        }

                        continue;
                    }

                    // Words that are neither a credit nor a heading. Inside front matter that
                    // is the foreword still being read, and worth walking on through; before
                    // any heading it is the story, and there is nothing ahead.
                    if (!pastFrontMatter && !OpeningIdent.NothingButNoise(credits))
                    {
                        break;
                    }
                }
            }

            progress?.Report(0.55);

            string? closing = null;
            if (book.LastDurationSeconds is { } seconds && seconds > AudioAuditService.ClosingWindow.TotalSeconds + 5)
            {
                var duration = TimeSpan.FromSeconds(seconds);
                var (start, window) = await ClosingWindowFor(book.LastPath, duration, cancellationToken);
                closing = await HearAsync(book.LastPath, start, window, model, policy, cancellationToken);
            }

            progress?.Report(0.9);

            // The closing is kept apart from the opening so the page can show which is which.
            var heard = string.IsNullOrWhiteSpace(closing)
                ? heardOpening ?? string.Empty
                : $"{heardOpening}{AudioAuditTranscript.ClosingMarker}{closing}";
            return new BookHearing(heard, found);
        }

        /// <summary>
        /// How far into the first file to start listening. A shop's ident in front of the
        /// credits makes whisper swallow everything after it, so the window begins at the
        /// end of the first pause when there is one. Costs one decode of a few seconds.
        /// </summary>
        private async Task<TimeSpan> OpeningStartAsync(string fullPath, CancellationToken cancellationToken)
        {
            if (silenceDetector == null)
            {
                return TimeSpan.Zero;
            }

            try
            {
                var pauses = await silenceDetector.DetectAsync(
                    fullPath,
                    OpeningIdent.ShortestGap,
                    OpeningIdent.MostToSkip + TimeSpan.FromSeconds(2),
                    cancellationToken);
                var afterPause = OpeningIdent.StartsAfter(pauses);

                // Music has no pauses, so a book that opens on a bed of it offers nothing
                // to start after. Start past it instead; the credits are usually read over
                // the tail of the music and whisper hears them once the window does not
                // begin in it.
                return afterPause > TimeSpan.Zero ? afterPause : OpeningIdent.PastAnIntro;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "Could not look for an ident at the start of {Path}", LogRedaction.SanitizeFilePath(fullPath));
                return TimeSpan.Zero;
            }
        }

        /// <summary>
        /// The start of the first chapter mark after <paramref name="after"/>, or null when
        /// the file carries no marks or none beyond that point.
        ///
        /// <para>
        /// Dealing in Futures is the measured case: its first chapter is the introduction,
        /// nought to 331.7s, and the second begins the moment that stops. A probe there is
        /// one decode; crawling the introduction twenty seconds at a time is sixteen, and
        /// finds the same prose every time.
        /// </para>
        /// </summary>
        private async Task<TimeSpan?> NextChapterStartAsync(string fullPath, TimeSpan after, CancellationToken cancellationToken)
        {
            if (tagWriter == null)
            {
                return null;
            }

            try
            {
                var tags = await tagWriter.ReadAsync(fullPath, cancellationToken);
                if (tags.Chapters is not { Count: > 1 } chapters)
                {
                    return null;
                }

                foreach (var chapter in chapters)
                {
                    // Comfortably past this probe's own window, or it would read the same
                    // seconds again.
                    if (chapter.Start > after + OpeningIdent.CreditsWindow
                        && chapter.Start <= OpeningIdent.FrontMatterEndsBy)
                    {
                        return chapter.Start;
                    }
                }

                return null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "Could not read the chapter marks of {Path}", LogRedaction.SanitizeFilePath(fullPath));
                return null;
            }
        }

        /// <summary>
        /// Where the closing credits are. Productions read them at the top of a short
        /// final chapter ("This has been a Hachette Audio production of…") as often as at
        /// the very end, so when the last chapter is short the window starts there.
        /// </summary>
        private async Task<(TimeSpan Start, TimeSpan Window)> ClosingWindowFor(string fullPath, TimeSpan duration, CancellationToken cancellationToken)
        {
            var fromEnd = (duration - AudioAuditService.ClosingWindow, AudioAuditService.ClosingWindow);
            if (tagWriter == null)
            {
                return fromEnd;
            }

            try
            {
                var tags = await tagWriter.ReadAsync(fullPath, cancellationToken);
                var lastChapter = tags.Chapters is { Count: > 1 } chapters ? chapters[^1] : null;
                if (lastChapter == null)
                {
                    return fromEnd;
                }

                var length = duration - lastChapter.Start;
                if (length <= TimeSpan.Zero || length > AudioAuditService.CreditsChapterMaximum)
                {
                    return fromEnd;
                }

                // The whole of it, not the first ninety seconds of it. Capping the window
                // at ninety while starting at the chapter's beginning stops the transcript
                // short of the file's end - The Lost World's final chapter runs 161s, so
                // the window ended 71 seconds early, mid-sentence, and the completeness
                // check read our own truncation as the book being cut off. Whatever the
                // window starts at, it has to reach the end.
                return (lastChapter.Start, length);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ex is not OutOfMemoryException && ex is not StackOverflowException)
            {
                logger.LogDebug(ex, "Could not read chapters of {Path} to place the closing window", LogRedaction.SanitizeFilePath(fullPath));
                return fromEnd;
            }
        }

        private async Task<string?> HearAsync(string fullPath, TimeSpan start, TimeSpan window, string? model, TranscriptionPolicy policy, CancellationToken cancellationToken)
        {
            long length = 0;
            var lastWrite = DateTime.MinValue;
            try
            {
                length = fileSystem.GetFileLength(fullPath);
                lastWrite = fileSystem.GetLastWriteTimeUtc(fullPath);
                var cached = transcripts?.TryGet(fullPath, length, lastWrite, start, window, model);
                if (cached != null)
                {
                    return cached.Text;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogDebug(ex, "Could not stat {Path} for the transcript cache", LogRedaction.SanitizeFilePath(fullPath));
            }

            var transcript = policy == TranscriptionPolicy.Always
                ? await transcriber!.TranscribeAsync(fullPath, start, window, policy, cancellationToken)
                : await transcriber!.TranscribeAsync(fullPath, start, window, cancellationToken);
            if (length > 0)
            {
                transcripts?.Set(fullPath, length, lastWrite, start, window, transcript, model);
            }

            return transcript.Text;
        }
    }
}
