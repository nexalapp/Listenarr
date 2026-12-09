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
using Listenarr.Application.Audiobooks.Transcription;
using Listenarr.Application.FoundBooks.Contracts;
using Listenarr.Application.FoundBooks.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.FoundBooks.Workers
{
    /// <summary>
    /// Listens to the books on the Found tab before anyone imports them: the opening
    /// and the close of each, one row at a time, so its match can be confirmed or
    /// refused on what the recording says and a severed file is caught while it is
    /// still in the download folder.
    ///
    /// <para>
    /// One row a cycle, and a cycle a minute. A row costs about three minutes of
    /// whisper, so the few hundred rows a watch folder holds fill in over a day rather
    /// than standing in front of the conversions and audits that share the CPU, and a
    /// freed place goes by the job order like any other. It is its own worker rather
    /// than a step of the scan because the scan holds its gate while it runs, and a
    /// day's listening inside that gate would be a day without a scan.
    /// </para>
    /// <para>
    /// A row that cannot be listened to - a file gone, a decode that fails - is left
    /// alone until the next start rather than asked for every minute. Nothing here is
    /// stored about that: the row simply still wants listening to.
    /// </para>
    /// </summary>
    public sealed class FoundBookListenBackgroundService(
        IServiceScopeFactory scopeFactory,
        IWorkerCycleRunner cycleRunner,
        ILogger<FoundBookListenBackgroundService> logger) : BackgroundService
    {
        public const string WorkerName = "found-listen";

        private static readonly TimeSpan Tick = TimeSpan.FromMinutes(1);
        private readonly HashSet<int> _refused = [];

        protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
            cycleRunner.RunPeriodicAsync(
                WorkerName,
                initialDelay: TimeSpan.FromMinutes(3),
                intervalProvider: () => Tick,
                runCycle: RunCycleAsync,
                cancellationToken: stoppingToken);

        internal async Task RunCycleAsync(CancellationToken cancellationToken)
        {
            using var scope = scopeFactory.CreateScope();
            var settings = await scope.ServiceProvider.GetRequiredService<IConfigurationService>().GetApplicationSettingsAsync();
            var transcriber = scope.ServiceProvider.GetService<ITranscriber>();
            if (!settings.TranscriptionEnabled || transcriber == null || !await transcriber.IsAvailableAsync(cancellationToken))
            {
                return;
            }

            var matches = scope.ServiceProvider.GetRequiredService<IFoundBookMatchService>();
            var waiting = (await matches.WaitingToBeHeardAsync(cancellationToken)).Where(id => !_refused.Contains(id)).ToList();
            if (waiting.Count == 0)
            {
                return;
            }

            var id = waiting[0];
            try
            {
                var heard = await matches.ListenAsync(id, cancellationToken);
                if (heard != null && (heard.Credits.Title != null || heard.Credits.Author != null))
                {
                    // A row the tags could not place has something to be matched by now.
                    await scope.ServiceProvider.GetRequiredService<IFoundBookAutoMatchService>().IdentifyAsync(id, cancellationToken);
                }

                logger.LogInformation(
                    "Listened to found book {Id} ({Waiting} more waiting): {Title}",
                    id,
                    waiting.Count - 1,
                    heard?.Credits.Title ?? "no title credited");
            }
            catch (TranscriptionUnavailableException)
            {
                // The model is on its way down; the row is asked for again next cycle.
            }
            catch (Exception ex) when (ex is not OperationCanceledException && WorkerExceptionClassifier.IsNonFatal(ex))
            {
                _refused.Add(id);
                logger.LogWarning(ex, "Could not listen to found book {Id}; left until the next start", id);
            }
        }
    }
}
