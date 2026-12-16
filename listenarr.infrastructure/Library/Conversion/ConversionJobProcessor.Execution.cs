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
using Listenarr.Application.Common.Exceptions;
using Listenarr.Domain.Common;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.Library.Conversion
{
    public sealed partial class ConversionJobProcessor
    {
        private async Task<ExecutionOutcome> ExecuteAsync(
            ConversionJob job,
            IServiceProvider services,
            IConversionQueueService queue,
            CancellationToken cancellationToken)
        {
            var audiobookRepository = services.GetRequiredService<IAudiobookRepository>();
            var audiobook = await audiobookRepository.GetByIdAsync(job.AudiobookId);
            if (audiobook == null)
            {
                return ExecutionOutcome.Failed(
                    ConversionFailureKind.SourceUnreadable,
                    "That audiobook no longer exists.");
            }

            var sources = CollectSourceFiles(audiobook);
            if (sources.Count == 0)
            {
                return ExecutionOutcome.Failed(
                    ConversionFailureKind.SourceUnreadable,
                    "This book no longer has any MP3 files to convert.");
            }

            // A conversion rewrites what the library serves for this book, so it must not
            // run while a move owns the book's filesystem state. Transient by design: the
            // move finishes, and the retry then finds the files where the move left them.
            try
            {
                await services.GetRequiredService<IMoveQueueService>()
                    .EnsureFilesystemMutationAllowedAsync(job.AudiobookId, cancellationToken);
            }
            catch (ApplicationConflictException conflict)
            {
                return ExecutionOutcome.Failed(
                    ConversionFailureKind.Transient,
                    conflict.SafeDetail);
            }

            var semanticsResolver = services.GetRequiredService<IFileSystemSemanticsResolver>();
            var pathComparer = await ResolvePathComparerAsync(
                semanticsResolver,
                audiobook,
                cancellationToken);

            await queue.ReportProgressAsync(job.Id, ConversionJobPhase.Probing, 0, cancellationToken);

            var settings = await services.GetRequiredService<IConfigurationService>()
                .GetApplicationSettingsAsync();

            var ffmpegService = services.GetRequiredService<IFfmpegService>();
            var planning = await BuildPlanAsync(
                audiobook,
                sources.Select(s => s.File).ToList(),
                ffmpegService,
                services.GetRequiredService<AudiobookTagPlanner>(),
                TagCatalog.Reconcile(settings.TagMappings),
                // Conversion routes through the same planner a tag write uses so the two
                // produce identical tags; that only holds if it also knows how wide each
                // series writes its positions.
                await services.GetRequiredService<IAudiobookRepository>()
                    .GetSeriesPositionStylesAsync(cancellationToken),
                pathComparer,
                cancellationToken);

            if (!planning.Success)
            {
                return ExecutionOutcome.Failed(planning.FailureKind, planning.Error!);
            }

            var plan = planning.Plan!;

            var destinationPath = await BuildDestinationPathAsync(
                audiobook,
                planning.Metadata!,
                services,
                settings);

            if (destinationPath == null)
            {
                return ExecutionOutcome.Failed(
                    ConversionFailureKind.Unknown,
                    "The converted file's destination could not be determined because this book has no known folder.");
            }

            // The encode writes outside the library, and publication then imports the
            // result the same way a completed download is imported. The library
            // filesystem carries no scratch namespace by design, and a partly written
            // encode sitting next to the book is exactly what that rule exists to
            // prevent — a reader cannot tell it from a real file.
            var scratchDirectory = services.GetRequiredService<IApplicationPathService>()
                .ResolveFromConfig("conversion");
            Directory.CreateDirectory(scratchDirectory);

            var scratchPath = Path.Combine(scratchDirectory, $"conversion-{job.Id:N}.m4b");

            var converter = services.GetRequiredService<IAudiobookConverter>();
            // ffmpeg reports about once a second, so an hour-long book would otherwise
            // write the job row and broadcast roughly 3,600 times to move a bar that has
            // 100 positions. Report only when the whole percent actually changes.
            var lastReportedPercent = -1;
            var progress = new Progress<ConversionProgress>(report =>
            {
                var percent = (int)Math.Round(Math.Clamp(report.Fraction, 0, 1) * 100);
                if (percent == Interlocked.Exchange(ref lastReportedPercent, percent))
                {
                    return;
                }

                // Fire-and-forget: progress that could not be persisted must never stall
                // or fail the encode reporting it. A report can also land after the job
                // has finished and its scope has been disposed, so nothing here may throw
                // into an unobserved task.
                _ = ReportProgressSafelyAsync(job.Id, percent);
            });

            var cover = await ResolveCoverForEncodeAsync(
                audiobook, plan.OrderedSources, scratchDirectory, job.Id, settings, services, cancellationToken);
            var request = new ConversionRequest(plan, scratchPath, planning.Tags!, cover?.Path);

            ConversionResult? result;
            try
            {
                // A previous attempt may have encoded this book already and failed only when
                // publishing it. Re-encoding a twenty-hour book to repeat a step that takes
                // seconds is the wrong trade, so reuse that output when it still holds up.
                //
                // Only a *finished* encode can be reused. ffmpeg cannot resume a partial one,
                // so an attempt interrupted mid-encode always starts over.
                result = await TryReuseVerifiedOutputAsync(job, request, queue, converter, cancellationToken);

                if (result == null)
                {
                    await queue.ReportProgressAsync(job.Id, ConversionJobPhase.Encoding, 0, cancellationToken);

                    try
                    {
                        result = await converter.ConvertAsync(request, progress, cancellationToken);
                    }
                    catch (OperationCanceledException)
                    {
                        // A cancelled encode leaves a partial file behind; nothing has been
                        // published, so removing it is safe and keeps the folder clean.
                        TryDeleteScratch(scratchPath);
                        throw;
                    }
                }
            }
            finally
            {
                DeleteScratchCover(cover);
            }

            if (!result.Success)
            {
                TryDeleteScratch(scratchPath);
                return ExecutionOutcome.Failed(result.FailureKind, result.Message ?? "The conversion failed.");
            }

            // ffmpeg's mov muxer writes only the tags it has standard atoms for, and
            // silently drops the rest - SERIES, SERIESPOSITION, ASIN and sort_album among
            // them, which is precisely the set this library's files carry. The flag that
            // would make it keep them writes QuickTime mdta metadata instead of the
            // iTunes atoms players read, and drops cover art besides. So the complete set
            // is applied here, by the same writer that applies it to a book already in
            // the library: one code path decides what a tag says, and one writes it.
            var tagged = await services.GetRequiredService<IAudiobookTagWriter>()
                .ApplyAsync(scratchPath, planning.Tags!, cancellationToken);

            if (!tagged.Success)
            {
                // A file that was written and then failed inspection is the only
                // evidence of why: tag writing has produced M4Bs that read back corrupt,
                // and others carrying chapters they were never given, and neither
                // reproduces from the source. Deleting it on failure meant every
                // occurrence destroyed what was needed to explain it.
                //
                // Kept by renaming out of the sweeper's "conversion-*.m4b" pattern. The
                // one field that would otherwise protect it is VerifiedOutputPath, and a
                // retry republishes whatever that names - so recording it there would
                // publish the corrupt bytes rather than preserve them for inspection.
                //
                // A transient failure keeps nothing; that file is incidental, and
                // book-sized scratch would fill the volume a retry at a time.
                var kept = tagged.FailureKind == TagWriteFailureKind.OutputRejected
                    && TryKeepRejectedOutput(job.Id, scratchPath);
                if (!kept)
                {
                    TryDeleteScratch(scratchPath);
                }

                return ExecutionOutcome.Failed(
                    ConversionFailureKind.OutputRejected,
                    $"The converted file's tags could not be written: {tagged.Message}");
            }

            await queue.ReportProgressAsync(job.Id, ConversionJobPhase.Publishing, 95, cancellationToken);

            PublicationOutcome publication;
            try
            {
                publication = await PublishConvertedFileAsync(
                    job.Id,
                    audiobook,
                    scratchPath,
                    destinationPath,
                    services.GetRequiredService<IFileMover>(),
                    services.GetRequiredService<IAudiobookFileService>(),
                    cancellationToken);
            }
            catch
            {
                // The scratch file is several hundred megabytes for a real book, and one
                // is written per attempt. Losing it on an unexpected path would fill the
                // config volume a retry at a time.
                TryDeleteScratch(scratchPath);
                throw;
            }

            if (!publication.Success)
            {
                // Keep the encode. It is verified, and only publication failed — a retry
                // should not have to produce it again.
                await RememberVerifiedOutputAsync(job, scratchPath, result, queue);
                return ExecutionOutcome.Failed(
                    ConversionFailureKind.OutputRejected,
                    publication.Error!);
            }

            await queue.ReportProgressAsync(job.Id, ConversionJobPhase.RetiringSources, 98, cancellationToken);

            var disposition = ConversionSourceRetention.Resolve(
                settings.ConversionSourceDisposition,
                plan.TotalDuration,
                audiobook.Runtime);

            var warning = await RetireSourcesAsync(
                audiobook,
                sources.Select(s => new SourceFileReference(s.File.Id, s.FullPath)).ToList(),
                settings,
                await services.GetRequiredService<IRootFolderService>().GetAllAsync(),
                services.GetRequiredService<IAudiobookFileRepository>(),
                services.GetRequiredService<IFileSystem>(),
                cancellationToken,
                disposition);

            if (disposition != settings.ConversionSourceDisposition)
            {
                logger.LogWarning(
                    "Kept the source files of audiobook {AudiobookId}: it converted to {Converted} against a listed runtime of {Runtime} minute(s)",
                    audiobook.Id,
                    plan.TotalDuration,
                    audiobook.Runtime);

                // A warning already here says the files could not be archived either, which
                // is the more pressing of the two.
                warning ??= DescribeKeptSources(plan.TotalDuration, audiobook.Runtime);
            }

            return ExecutionOutcome.Succeeded(
                publication.OutputPath!,
                result.ChapterCount,
                audiobook.Title,
                warning);
        }

        private async Task ReportProgressSafelyAsync(Guid jobId, int percent)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                await scope.ServiceProvider.GetRequiredService<IConversionQueueService>()
                    .ReportProgressAsync(
                        jobId,
                        ConversionJobPhase.Encoding,
                        percent,
                        CancellationToken.None);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException && ex is not StackOverflowException)
            {
                logger.LogDebug(ex, "Could not record progress for conversion {JobId}", jobId);
            }
        }

        /// <summary>
        /// Where the M4B lands: the book's own directory, named from the configured file
        /// naming pattern. Conversion replaces a book's files; it does not relocate it.
        /// </summary>
        private static async Task<string?> BuildDestinationPathAsync(
            Audiobook audiobook,
            AudioMetadata tags,
            IServiceProvider services,
            ApplicationSettings settings)
        {
            if (string.IsNullOrWhiteSpace(audiobook.BasePath))
            {
                return null;
            }

            var namingService = services.GetRequiredService<IFileNamingService>();

            string fileName;
            try
            {
                fileName = namingService.ApplyNamingPattern(
                    settings.FileNamingPattern,
                    tags,
                    treatAsFilename: true);
            }
            catch (Exception ex) when (
                ex is not OperationCanceledException
                && ex is not OutOfMemoryException
                && ex is not StackOverflowException)
            {
                fileName = string.Empty;
            }

            if (string.IsNullOrWhiteSpace(fileName))
            {
                fileName = FileUtils.SafeFileName(
                    audiobook.Title is { Length: > 0 } title ? title : $"audiobook-{audiobook.Id}");
            }

            return await Task.FromResult(
                Path.GetFullPath(Path.Combine(audiobook.BasePath, fileName + ".m4b")));
        }

        /// <summary>The book's convertible files, with their paths resolved.</summary>
        private static List<(AudiobookFile File, string FullPath)> CollectSourceFiles(Audiobook audiobook)
        {
            var results = new List<(AudiobookFile, string)>();
            foreach (var file in audiobook.Files ?? [])
            {
                if (!ConvertibleSource.IsConvertible(file.Path))
                {
                    continue;
                }

                var fullPath = ResolveFullPath(audiobook, file);
                if (fullPath != null)
                {
                    results.Add((file, fullPath));
                }
            }

            return results;
        }

        /// <summary>
        /// Ordering has to use the source filesystem's own case semantics, or two files
        /// differing only in case would be treated as one on a case-sensitive share.
        /// </summary>
        private static async Task<StringComparer> ResolvePathComparerAsync(
            IFileSystemSemanticsResolver resolver,
            Audiobook audiobook,
            CancellationToken cancellationToken)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(audiobook.BasePath))
                {
                    var resolution = await resolver.ResolveAsync(
                        audiobook.BasePath,
                        FileSystemCaseSensitivityMode.Auto,
                        cancellationToken);
                    if (resolution.Semantics.Comparer is { } comparer)
                    {
                        return comparer;
                    }
                }
            }
            catch (Exception ex) when (
                ex is not OperationCanceledException
                && ex is not OutOfMemoryException
                && ex is not StackOverflowException)
            {
                // Fall through to the conservative default below.
            }

            // Ordinal treats more paths as distinct, which is the safe direction: it can
            // list a duplicate, never silently drop a chapter.
            return StringComparer.Ordinal;
        }
    }
}
