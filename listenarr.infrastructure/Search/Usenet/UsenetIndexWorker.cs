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
using Listenarr.Application.Search.Usenet;
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.Search.Usenet
{
    /// <summary>
    /// Reads the group into the index while the reading is switched on.
    ///
    /// <para>
    /// One connection, one stretch at a time, each stretch committed before the next
    /// is asked for: stopping it - by the switch, a restart or a dropped line - loses
    /// at most the stretch in hand. Caught up, it lets the connection go and looks
    /// again every quarter of an hour, because a provider sells a fixed number of
    /// connections and the download client wants them.
    /// </para>
    /// </summary>
    public sealed class UsenetIndexWorker(
        INewsServerSettingsStore settingsStore,
        INewsServer server,
        IUsenetIndexStore store,
        UsenetIndexReader reader,
        UsenetIndexActivity activity,
        TimeProvider time,
        ILogger<UsenetIndexWorker> logger) : BackgroundService
    {
        private static readonly TimeSpan LookAtTheSwitchEvery = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan LookForNewPostsEvery = TimeSpan.FromMinutes(15);
        private static readonly TimeSpan AskTheGroupsSizeEvery = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan LongestWaitAfterAFailure = TimeSpan.FromMinutes(15);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await Task.Yield();
            var wait = LookAtTheSwitchEvery;

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var settings = await settingsStore.ReadAsync(stoppingToken);
                    if (!settings.Indexing || !settings.HasServer)
                    {
                        activity.Off(await store.GetCursorAsync(stoppingToken), settings.HasServer);
                        await Task.Delay(LookAtTheSwitchEvery, time, stoppingToken);
                        continue;
                    }

                    await ReadUntilCaughtUpAsync(settings, stoppingToken);
                    wait = LookAtTheSwitchEvery;
                    await WaitWhileUnchangedAsync(settings, LookForNewPostsEvery, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
                {
                    // A sentence from the server is worth showing as it came; anything
                    // else is ours, and the log has the detail.
                    activity.Failing(ex is NewsServerException ? ex.Message : $"The index could not be read into: {ex.Message}");
                    logger.LogWarning(ex, "Reading the group into the index failed; trying again in {Wait}", wait);
                    try
                    {
                        await Task.Delay(wait, time, stoppingToken);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }

                    wait = wait + wait > LongestWaitAfterAFailure ? LongestWaitAfterAFailure : wait + wait;
                }
            }
        }

        private async Task ReadUntilCaughtUpAsync(NewsServerSettings settings, CancellationToken ct)
        {
            await using var session = await server.OpenAsync(settings, ct);
            var status = await session.SelectGroupAsync(settings.Group, ct);
            var asked = Stopwatch.StartNew();
            logger.LogInformation(
                "Reading {Group} into the index: the server lists articles {Low} to {High}", settings.Group, status.Low, status.High);

            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (await settingsStore.ReadAsync(ct) != settings)
                {
                    // Switched off, or pointed somewhere else: either way this read is over.
                    return;
                }

                if (asked.Elapsed > AskTheGroupsSizeEvery)
                {
                    status = await session.SelectGroupAsync(settings.Group, ct);
                    asked.Restart();
                }

                var clock = Stopwatch.StartNew();
                var step = await reader.ReadNextAsync(session, settings.Group, status, ct);
                activity.Read(
                    step, await store.GetCursorAsync(ct), status, clock.Elapsed.TotalSeconds, time.GetUtcNow().UtcDateTime);
                if (step.NothingToRead)
                {
                    logger.LogInformation("The index has read all of {Group}", settings.Group);
                    return;
                }
            }
        }

        private async Task WaitWhileUnchangedAsync(NewsServerSettings settings, TimeSpan howLong, CancellationToken ct)
        {
            var waited = Stopwatch.StartNew();
            while (waited.Elapsed < howLong && await settingsStore.ReadAsync(ct) == settings)
            {
                await Task.Delay(LookAtTheSwitchEvery, time, ct);
            }
        }
    }
}
