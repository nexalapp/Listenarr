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

namespace Listenarr.Application.Search.Usenet
{
    /// <summary>
    /// What the provider holds for the group, and what reading all of it would take.
    /// </summary>
    /// <remarks><c>Problem</c>: Why the server could not be read, in its own words where it gave any.</remarks>
    /// <remarks><c>Articles</c>: How many articles the server says it holds for the group.</remarks>
    /// <remarks><c>OldestPostedUtc</c>: The date of the oldest article found: how far back the provider's listing goes.</remarks>
    /// <remarks><c>EstimatedDownloadBytes</c>: The whole listing, at the size the sample came in at.</remarks>
    /// <remarks><c>EstimatedHours</c>: At the speed the sample came in at, on one connection.</remarks>
    public sealed record UsenetIndexProbeResult(
        bool Reached,
        string? Problem,
        string Group,
        long Articles,
        long Low,
        long High,
        DateTime? OldestPostedUtc,
        DateTime? NewestPostedUtc,
        int SampleArticles,
        int SampleFiles,
        long SampleBytes,
        double SampleSeconds,
        long? EstimatedDownloadBytes,
        double? EstimatedHours,
        long? EstimatedFiles,
        long? EstimatedStoreBytes);

    /// <summary>
    /// Signs in, asks how big the group is, and reads a small stretch of it to see how
    /// fast and how large the rest would be.
    ///
    /// <para>
    /// It exists so the decision to read the whole group is made with the figures in
    /// front of the person making it. The read is every header the provider holds for
    /// the group; on an account sold by the gigabyte that is paid for, and nobody can
    /// say how much from the outside - the group's size, the provider's retention and
    /// the line's speed are all facts about this account.
    /// </para>
    /// </summary>
    public sealed class UsenetIndexProbe(INewsServer server)
    {
        /// <summary>Recent article numbers read to take the measure of the rest.</summary>
        public const int Sample = 20_000;

        /// <summary>What a file costs to keep: its subject, its poster, its numbers, and the index over them.</summary>
        public const int StoreBytesPerFile = 450;

        private static readonly double[] WhereToLookForTheOldest = [0, 0.001, 0.01, 0.05, 0.1, 0.25, 0.5];

        public async Task<UsenetIndexProbeResult> RunAsync(NewsServerSettings settings, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(settings);
            if (!settings.HasServer)
            {
                return Failed(settings.Group, "No news server has been entered.");
            }

            try
            {
                await using var session = await server.OpenAsync(settings, ct);
                var status = await session.SelectGroupAsync(settings.Group, ct);
                if (status.High < status.Low || status.High <= 0)
                {
                    return new UsenetIndexProbeResult(
                        true, "The server lists the group and holds no articles for it.", settings.Group,
                        0, status.Low, status.High, null, null, 0, 0, 0, 0, null, null, null, null);
                }

                var files = new HashSet<(string, string)>();
                var articles = 0;
                DateTime? newest = null;
                var clock = Stopwatch.StartNew();
                var bytes = await session.ReadOverviewAsync(
                    Math.Max(status.Low, status.High - Sample + 1),
                    status.High,
                    line =>
                    {
                        articles++;
                        files.Add((UsenetSubject.Parse(line.Subject).FileSubject, line.Poster));
                        if (line.PostedUtc is { } posted && (newest is null || posted > newest))
                        {
                            newest = posted;
                        }
                    },
                    ct);
                clock.Stop();

                var oldest = await OldestAsync(session, status, ct);
                var span = status.High - status.Low + 1;
                var held = status.Count > 0 ? Math.Min(status.Count, span) : span;
                if (articles == 0)
                {
                    return new UsenetIndexProbeResult(
                        true, "The newest stretch of the group came back empty, so nothing could be measured.",
                        settings.Group, held, status.Low, status.High, oldest, null, 0, 0, bytes, clock.Elapsed.TotalSeconds,
                        null, null, null, null);
                }

                var estimatedFiles = (long)((double)held * files.Count / articles);
                return new UsenetIndexProbeResult(
                    true,
                    null,
                    settings.Group,
                    held,
                    status.Low,
                    status.High,
                    oldest,
                    newest,
                    articles,
                    files.Count,
                    bytes,
                    clock.Elapsed.TotalSeconds,
                    (long)((double)held * bytes / articles),
                    clock.Elapsed.TotalSeconds > 0 ? held / (articles / clock.Elapsed.TotalSeconds) / 3600 : null,
                    estimatedFiles,
                    estimatedFiles * StoreBytesPerFile);
            }
            catch (NewsServerException ex)
            {
                return Failed(settings.Group, ex.Message);
            }
        }

        /// <summary>
        /// The date of the oldest article the server still lists. The group's lowest
        /// number is often long gone - a server keeps the number and drops the article -
        /// so the look is taken at a few places up from the bottom until one answers.
        /// </summary>
        private static async Task<DateTime?> OldestAsync(INewsSession session, NewsGroupStatus status, CancellationToken ct)
        {
            var span = status.High - status.Low;
            foreach (var fraction in WhereToLookForTheOldest)
            {
                DateTime? oldest = null;
                var from = status.Low + (long)(span * fraction);
                await session.ReadOverviewAsync(
                    from,
                    Math.Min(status.High, from + 1_999),
                    line =>
                    {
                        if (line.PostedUtc is { } posted && (oldest is null || posted < oldest))
                        {
                            oldest = posted;
                        }
                    },
                    ct);
                if (oldest is not null)
                {
                    return oldest;
                }
            }

            return null;
        }

        private static UsenetIndexProbeResult Failed(string group, string problem) =>
            new(false, problem, group, 0, 0, 0, null, null, 0, 0, 0, 0, null, null, null, null);
    }
}
