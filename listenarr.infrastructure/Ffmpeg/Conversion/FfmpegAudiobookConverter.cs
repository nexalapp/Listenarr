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
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.Ffmpeg.Conversion
{
    /// <summary>
    /// Runs one ffmpeg encode per conversion and verifies what it produced.
    ///
    /// The output is written to the scratch path the caller names and is never moved
    /// into place here, so a failed or half-written encode cannot replace a file the
    /// library is serving.
    /// </summary>
    public sealed class FfmpegAudiobookConverter(
        IFfmpegService ffmpegService,
        IProcessRunner processRunner,
        ILogger<FfmpegAudiobookConverter> logger) : IAudiobookConverter
    {
        /// <summary>
        /// The least drift the output duration is allowed from the sum of the source
        /// durations. AAC frames are 1024 samples, and priming plus the final partial frame
        /// accounts for a fraction of a second.
        /// </summary>
        private static readonly TimeSpan MinimumDurationTolerance = TimeSpan.FromSeconds(2);

        /// <summary>
        /// The share of the book's length the output may drift by, when that is more than
        /// <see cref="MinimumDurationTolerance"/>. The source durations are an MP3's own
        /// header estimate ("Estimating duration from bitrate"), a few seconds off per
        /// part, so the error grows with the number of parts: Oryx and Crake lost a sound
        /// 10.5-hour encode to 2.4 seconds of it. A dropped input costs minutes, which 0.2%
        /// of even a long book does not reach.
        /// </summary>
        private const double ProportionalDurationTolerance = 0.002;

        private const string SourceTotalMismatch = "but the source files total";

        /// <summary>The limit on normalising one source file.</summary>
        private const int NormaliseTimeoutMs = 30 * 60 * 1000;

        internal static TimeSpan DurationToleranceFor(TimeSpan expected) =>
            TimeSpan.FromTicks(Math.Max(
                MinimumDurationTolerance.Ticks,
                (long)(expected.Ticks * ProportionalDurationTolerance)));

        public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default)
        {
            var path = await ffmpegService.GetFfmpegPathAsync();
            return !string.IsNullOrEmpty(path);
        }

        public Task<ConversionResult> VerifyExistingOutputAsync(
            ConversionRequest request,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);
            return VerifyOutputAsync(request, cancellationToken);
        }

        public async Task<ConversionResult> ConvertAsync(
            ConversionRequest request,
            IProgress<ConversionProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(request);

            var ffmpegPath = await ffmpegService.GetFfmpegPathAsync();
            if (string.IsNullOrEmpty(ffmpegPath))
            {
                return ConversionResult.Fail(
                    ConversionFailureKind.EncoderUnavailable,
                    "No ffmpeg encoder is installed. Set LISTENARR_FFMPEG_PATH or let the bundled installer finish, then retry.");
            }

            // Check the sources before spending an encode on them: a missing file is the
            // common case after a share drops, and it reads far better as its own reason
            // than as ffmpeg's exit code.
            foreach (var source in request.Plan.OrderedSources)
            {
                if (!File.Exists(source.FullPath))
                {
                    return ConversionResult.Fail(
                        ConversionFailureKind.SourceUnreadable,
                        $"Source file is missing: {LogRedaction.SanitizeFilePath(source.FullPath)}");
                }
            }

            string? metadataPath = null;
            IReadOnlyList<string> normalisedPaths = [];
            try
            {
                metadataPath = Path.Combine(
                    Path.GetDirectoryName(request.ScratchOutputPath) ?? Path.GetTempPath(),
                    Path.GetFileNameWithoutExtension(request.ScratchOutputPath) + ".ffmetadata");

                await File.WriteAllTextAsync(
                    metadataPath,
                    FfmpegCommandBuilder.BuildMetadataDocument(request.Plan, request.Tags),
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                    cancellationToken);

                var arguments = FfmpegCommandBuilder.BuildArguments(
                    request.Plan,
                    metadataPath,
                    request.ScratchOutputPath,
                    request.CoverArtPath);

                var run = await RunEncoderAsync(
                    ffmpegPath,
                    arguments,
                    request.Plan.TotalDuration,
                    progress,
                    cancellationToken);

                var cover = request.CoverArtPath;
                var normalised = false;

                // Normalising decodes each source on its own into a FLAC copy at the
                // target rate, and the encode then reads those. Two failures need it:
                //
                // - A source that changes sample rate part way through - a few 48kHz
                //   frames inside a 24kHz file. ffmpeg rebuilds the whole filter graph at
                //   the switch, the concat filter restarts at zero, and every later frame
                //   is written over earlier audio: a ten-hour book came out as 80 minutes,
                //   with nothing worse than warnings.
                // - A damaged part ("Header missing"). Decoded alone, ffmpeg skips the bad
                //   frames; inside the concat graph the same error ends the encode.
                async Task<string?> NormaliseAsync()
                {
                    var result = await NormaliseSourcesAsync(ffmpegPath, request, cancellationToken);
                    if (result.Error != null)
                    {
                        return result.Error;
                    }

                    normalisedPaths = result.Paths;
                    normalised = true;
                    return null;
                }

                ConversionPlan CurrentPlan() => normalised
                    ? request.Plan with
                    {
                        OrderedSources = request.Plan.OrderedSources
                            .Select((source, index) => source with { FullPath = normalisedPaths[index] })
                            .ToList()
                    }
                    : request.Plan;

                Task<(int ExitCode, string Stderr, int BackwardTimestamps)> EncodeAsync() => RunEncoderAsync(
                    ffmpegPath,
                    FfmpegCommandBuilder.BuildArguments(CurrentPlan(), metadataPath, request.ScratchOutputPath, cover),
                    request.Plan.TotalDuration,
                    progress,
                    cancellationToken);

                if (run.ExitCode == 0 && run.BackwardTimestamps > 0)
                {
                    logger.LogWarning(
                        "The encode met {Count} backward timestamp(s), so a source changes its audio format part way through; re-encoding from normalised copies",
                        run.BackwardTimestamps);
                    var error = await NormaliseAsync();
                    if (error != null)
                    {
                        return ConversionResult.Fail(ConversionFailureKind.EncodeFailed, error);
                    }

                    run = await EncodeAsync();
                }

                if (run.ExitCode != 0 && !string.IsNullOrWhiteSpace(cover))
                {
                    // A picture the mov muxer will not take fails the whole encode with
                    // "Invalid argument", and a book is worth more than its cover. Once
                    // without it; the tag write can still embed a good one later.
                    logger.LogWarning(
                        "The encode failed with a cover ({Exit}); trying once more without it",
                        DescribeExit(run.ExitCode));
                    cover = null;
                    run = await EncodeAsync();
                }

                if (run.ExitCode != 0 && !normalised)
                {
                    logger.LogWarning(
                        "The encode failed ({Exit}: {Reason}); re-encoding from normalised copies of the sources",
                        DescribeExit(run.ExitCode),
                        FfmpegService.SummariseFfprobeFailure(run.Stderr));
                    var error = await NormaliseAsync();
                    if (error != null)
                    {
                        return ConversionResult.Fail(ConversionFailureKind.EncodeFailed, error);
                    }

                    run = await EncodeAsync();
                }

                if (run.ExitCode != 0)
                {
                    return ConversionResult.Fail(
                        ConversionFailureKind.EncodeFailed,
                        $"ffmpeg {DescribeExit(run.ExitCode)}: {FfmpegService.SummariseFfprobeFailure(run.Stderr)}");
                }

                var measured = normalised
                    ? await MeasureDurationAsync(normalisedPaths, cancellationToken)
                    : null;
                var verified = await VerifyOutputAsync(request, cancellationToken, measured);

                if (!verified.Success && !normalised && verified.Message?.Contains(SourceTotalMismatch, StringComparison.Ordinal) == true)
                {
                    // The sources' own lengths may be the thing that is wrong: a raw ADTS
                    // .aac or an MP3 without a Xing header states none, and ffmpeg guesses
                    // from the bitrate (The Ten Loves of Nishino: 89 hours "of" a 5-hour
                    // book). Decoded to FLAC their lengths are exact, so encode once more
                    // from those and judge against what was actually there.
                    logger.LogWarning(
                        "The output's length disagrees with the sources' stated lengths; re-encoding from normalised copies to measure them exactly");
                    var error = await NormaliseAsync();
                    if (error != null)
                    {
                        return verified;
                    }

                    run = await EncodeAsync();
                    if (run.ExitCode != 0)
                    {
                        return ConversionResult.Fail(
                            ConversionFailureKind.EncodeFailed,
                            $"ffmpeg {DescribeExit(run.ExitCode)}: {FfmpegService.SummariseFfprobeFailure(run.Stderr)}");
                    }

                    verified = await VerifyOutputAsync(
                        request,
                        cancellationToken,
                        await MeasureDurationAsync(normalisedPaths, cancellationToken));
                }

                return verified;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Conversion could not write its working files");
                return ConversionResult.Fail(
                    ConversionFailureKind.Transient,
                    $"Could not write the conversion's working files: {ex.Message}");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException && ex is not StackOverflowException)
            {
                logger.LogError(ex, "Unexpected failure converting to M4B");
                return ConversionResult.Fail(ConversionFailureKind.Unknown, ex.Message);
            }
            finally
            {
                foreach (var normalisedPath in normalisedPaths)
                {
                    TryDeleteScratch(normalisedPath);
                }

                if (metadataPath != null)
                {
                    try
                    {
                        if (File.Exists(metadataPath))
                        {
                            File.Delete(metadataPath);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        logger.LogDebug(ex, "Could not remove the conversion metadata scratch file");
                    }
                }
            }
        }

        /// <summary>
        /// Decode each source on its own into a FLAC copy at the plan's target rate and
        /// channels, beside the scratch output. Lossless, so the encode that follows loses
        /// nothing it would not have lost from the original.
        /// </summary>
        private async Task<(IReadOnlyList<string> Paths, string? Error)> NormaliseSourcesAsync(
            string ffmpegPath,
            ConversionRequest request,
            CancellationToken cancellationToken)
        {
            var directory = Path.GetDirectoryName(request.ScratchOutputPath) ?? Path.GetTempPath();
            var stem = Path.GetFileNameWithoutExtension(request.ScratchOutputPath);
            var paths = new List<string>();
            var rate = request.Plan.TargetSampleRate.ToString(CultureInfo.InvariantCulture);
            var channels = request.Plan.TargetChannels.ToString(CultureInfo.InvariantCulture);

            foreach (var source in request.Plan.OrderedSources)
            {
                var output = Path.Combine(directory, $"{stem}.norm{paths.Count:D4}.flac");
                paths.Add(output);

                var startInfo = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                foreach (var argument in new[]
                         {
                             "-hide_banner", "-nostdin", "-y", "-v", "error",
                             "-i", source.FullPath,
                             "-map", "0:a:0",
                             "-af", $"aresample={rate}",
                             "-ar", rate,
                             "-ac", channels,
                             "-sample_fmt", "s16",
                             "-c:a", "flac",
                             output
                         })
                {
                    startInfo.ArgumentList.Add(argument);
                }

                var result = await processRunner.RunAsync(startInfo, NormaliseTimeoutMs, cancellationToken);
                if (result.TimedOut || result.ExitCode != 0 || !File.Exists(output))
                {
                    foreach (var written in paths)
                    {
                        TryDeleteScratch(written);
                    }

                    return ([], $"Could not normalise {Path.GetFileName(source.FullPath)} before re-encoding: {FfmpegService.SummariseFfprobeFailure(result.Stderr)}");
                }
            }

            return (paths, null);
        }

        /// <summary>The summed length of files whose containers state it exactly, or null if any cannot be read.</summary>
        private async Task<TimeSpan?> MeasureDurationAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken)
        {
            var ffprobePath = await ffmpegService.GetFfprobePathAsync();
            if (string.IsNullOrEmpty(ffprobePath))
            {
                return null;
            }

            var total = TimeSpan.Zero;
            foreach (var path in paths)
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = ffprobePath,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                foreach (var argument in new[] { "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", path })
                {
                    startInfo.ArgumentList.Add(argument);
                }

                var result = await processRunner.RunAsync(startInfo, 60_000, cancellationToken);
                if (result.TimedOut
                    || result.ExitCode != 0
                    || !double.TryParse(result.Stdout.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
                {
                    return null;
                }

                total += TimeSpan.FromSeconds(seconds);
            }

            return total;
        }

        private void TryDeleteScratch(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogDebug(ex, "Could not remove a normalised source copy");
            }
        }

        private async Task<(int ExitCode, string Stderr, int BackwardTimestamps)> RunEncoderAsync(
            string ffmpegPath,
            IReadOnlyList<string> arguments,
            TimeSpan total,
            IProgress<ConversionProgress>? progress,
            CancellationToken cancellationToken)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = false,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            // ArgumentList, never a joined string: source paths come from the library and
            // may hold quotes or spaces, and the list form is passed to exec verbatim.
            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            using var process = processRunner.StartProcess(startInfo);

            // Bounded, and bounded at the tail: a source that warns on every frame
            // would grow this without limit over a multi-hour encode, and the line that
            // says why an encode died is the last one, not the first. Keeping the head
            // reported hours of "estimating duration" and never the failure.
            var stderr = new Queue<string>();
            var backwardTimestamps = 0;
            var stderrPump = Task.Run(async () =>
            {
                string? line;
                while ((line = await process.StandardError.ReadLineAsync(cancellationToken)) != null)
                {
                    if (line.Contains("Non-monotonic DTS", StringComparison.Ordinal))
                    {
                        backwardTimestamps++;
                    }

                    stderr.Enqueue(line);
                    if (stderr.Count > StderrTailLines)
                    {
                        stderr.Dequeue();
                    }
                }
            }, CancellationToken.None);

            var stdoutPump = Task.Run(
                () => PumpProgressAsync(process, total, progress, cancellationToken),
                CancellationToken.None);

            try
            {
                await process.WaitForExitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                TryKill(process);
                throw;
            }

            await Task.WhenAll(stderrPump, stdoutPump);
            return (process.ExitCode, string.Join('\n', stderr), backwardTimestamps);
        }

        private const int StderrTailLines = 200;

        /// <summary>
        /// What an exit code means in words. A child that dies of a signal exits with
        /// 128 plus the signal number, and "code 136" says nothing to a reader where
        /// "killed by SIGFPE" says a division by zero inside ffmpeg.
        /// </summary>
        internal static string DescribeExit(int exitCode)
        {
            if (exitCode <= 128 || exitCode > 128 + 64)
            {
                return $"exited with code {exitCode}";
            }

            var signal = exitCode - 128;
            var name = signal switch
            {
                1 => "SIGHUP",
                2 => "SIGINT",
                4 => "SIGILL",
                6 => "SIGABRT",
                7 => "SIGBUS",
                8 => "SIGFPE",
                9 => "SIGKILL",
                11 => "SIGSEGV",
                13 => "SIGPIPE",
                15 => "SIGTERM",
                _ => $"signal {signal}"
            };
            return $"was killed by {name} (exit code {exitCode})";
        }

        /// <summary>
        /// Read ffmpeg's <c>-progress</c> stream. It emits <c>key=value</c> lines and closes
        /// each block with <c>progress=continue</c> or <c>progress=end</c>; the useful field
        /// is <c>out_time_us</c>, the position reached in the output.
        /// </summary>
        private static async Task PumpProgressAsync(
            Process process,
            TimeSpan total,
            IProgress<ConversionProgress>? progress,
            CancellationToken cancellationToken)
        {
            if (progress == null)
            {
                // Still drain it: a full pipe buffer would stall the encoder.
                await process.StandardOutput.ReadToEndAsync(cancellationToken);
                return;
            }

            string? line;
            while ((line = await process.StandardOutput.ReadLineAsync(cancellationToken)) != null)
            {
                var separator = line.IndexOf('=');
                if (separator <= 0)
                {
                    continue;
                }

                if (!line.AsSpan(0, separator).SequenceEqual("out_time_us"))
                {
                    continue;
                }

                if (!long.TryParse(
                        line.AsSpan(separator + 1),
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out var microseconds)
                    || microseconds < 0)
                {
                    continue;
                }

                var encoded = TimeSpan.FromMilliseconds(microseconds / 1000.0);
                var fraction = total > TimeSpan.Zero
                    ? Math.Clamp(encoded.TotalSeconds / total.TotalSeconds, 0, 1)
                    : 0;

                progress.Report(new ConversionProgress(fraction, encoded, total));
            }
        }

        /// <summary>
        /// Prove the encoder produced what was asked for. A zero exit code is not enough:
        /// the point of converting is the chapters, and a file that lost them is a
        /// failure even though ffmpeg was happy.
        /// </summary>
        private async Task<ConversionResult> VerifyOutputAsync(
            ConversionRequest request,
            CancellationToken cancellationToken,
            TimeSpan? measuredSourceDuration = null)
        {
            var output = request.ScratchOutputPath;
            if (!File.Exists(output))
            {
                return ConversionResult.Fail(
                    ConversionFailureKind.OutputRejected,
                    "ffmpeg reported success but wrote no output file.");
            }

            if (new FileInfo(output).Length == 0)
            {
                return ConversionResult.Fail(
                    ConversionFailureKind.OutputRejected,
                    "ffmpeg reported success but the output file is empty.");
            }

            var ffprobePath = await ffmpegService.GetFfprobePathAsync();
            if (string.IsNullOrEmpty(ffprobePath))
            {
                // Without ffprobe the file cannot be checked. Say so rather than
                // reporting an unverified conversion as verified.
                return ConversionResult.Fail(
                    ConversionFailureKind.OutputRejected,
                    "The converted file could not be verified because ffprobe is unavailable.");
            }

            var probeInfo = new ProcessStartInfo
            {
                FileName = ffprobePath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            probeInfo.ArgumentList.Add("-v");
            probeInfo.ArgumentList.Add("error");
            probeInfo.ArgumentList.Add("-print_format");
            probeInfo.ArgumentList.Add("json");
            probeInfo.ArgumentList.Add("-show_format");
            probeInfo.ArgumentList.Add("-show_chapters");
            probeInfo.ArgumentList.Add(output);

            var probe = await processRunner.RunAsync(probeInfo, 60_000, cancellationToken);
            if (probe.TimedOut || probe.ExitCode != 0)
            {
                return ConversionResult.Fail(
                    ConversionFailureKind.OutputRejected,
                    $"The converted file could not be read back: {FfmpegService.SummariseFfprobeFailure(probe.Stderr)}");
            }

            TimeSpan duration;
            int chapterCount;
            try
            {
                using var document = JsonDocument.Parse(probe.Stdout);
                var root = document.RootElement;

                chapterCount = root.TryGetProperty("chapters", out var chapters)
                    ? chapters.GetArrayLength()
                    : 0;

                duration = root.TryGetProperty("format", out var format)
                           && format.TryGetProperty("duration", out var durationValue)
                           && double.TryParse(
                               durationValue.GetString(),
                               NumberStyles.Float,
                               CultureInfo.InvariantCulture,
                               out var seconds)
                    ? TimeSpan.FromSeconds(seconds)
                    : TimeSpan.Zero;
            }
            catch (JsonException ex)
            {
                return ConversionResult.Fail(
                    ConversionFailureKind.OutputRejected,
                    $"The converted file's metadata could not be parsed: {ex.Message}");
            }

            var expectedChapters = request.Plan.Chapters.Count;
            if (chapterCount != expectedChapters)
            {
                return ConversionResult.Fail(
                    ConversionFailureKind.OutputRejected,
                    $"The converted file has {chapterCount} chapter(s) but {expectedChapters} were expected. The original files have been left alone.");
            }

            // The plan's total is the sum of the sources' own durations, which for an MP3
            // without a Xing header is ffmpeg's estimate from the bitrate - minutes off
            // over a long book (Cyclops: 3 of 15 hours). After a normalised re-encode the
            // FLAC copies' lengths are exact, and they are what the output must match.
            var expectedDuration = measuredSourceDuration ?? request.Plan.TotalDuration;
            if (expectedDuration > TimeSpan.Zero)
            {
                var drift = (duration - expectedDuration).Duration();
                if (drift > DurationToleranceFor(expectedDuration))
                {
                    return ConversionResult.Fail(
                        ConversionFailureKind.OutputRejected,
                        $"The converted file runs {duration:hh\\:mm\\:ss} {SourceTotalMismatch} {expectedDuration:hh\\:mm\\:ss}. The original files have been left alone.");
                }
            }

            logger.LogInformation(
                "Conversion produced a {Duration} file with {Chapters} chapter(s)",
                duration,
                chapterCount);

            return ConversionResult.Ok(duration, chapterCount);
        }

        private void TryKill(Process process)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or SystemException)
            {
                logger.LogDebug(ex, "Could not stop the ffmpeg process after cancellation");
            }
        }
    }
}
