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
using Listenarr.Application.Audiobooks.AutoGrab;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.Library.AutoGrab
{
    /// <summary>
    /// Sends the release already found for a book the library is waiting on.
    ///
    /// <para>
    /// Measured 2026-11-03: 621 books were monitored with no file, 580 of them had a
    /// release found and stored, and none of them was being downloaded. Nothing walked
    /// that backlog. Auto-grab works the suggestion lists and stops when none is ticked;
    /// the six-hourly search for monitored books asks only the indexers flagged for
    /// automatic search, which does not include abook.link - where 2,568 of the found
    /// releases are. The backfill endpoint did exactly the right thing and only a person
    /// pressing a button ever called it.
    /// </para>
    /// <para>
    /// Its own worker rather than part of the auto-grab cycle, because that cycle returns
    /// at once when no list is followed, and a monitored book with no file is wanted
    /// whatever lists are ticked. On the tasks page it is its own row, which is where
    /// somebody looks to ask why a book they added has not arrived.
    /// </para>
    /// <para>
    /// This never searches. It sends the release the availability check already
    /// identified through <c>SuggestionReleaseMatch</c>, which is the strict matcher - no
    /// loose query, no scorer picking the best of whatever came back. That is what makes
    /// it safe to run unattended where <c>SearchAndDownloadAsync</c> was not.
    /// </para>
    /// </summary>
    public class WantedBookBackfillBackgroundService(
        ILogger<WantedBookBackfillBackgroundService> logger,
        IWantedBookBackfillProcessor processor,
        IWorkerCycleRunner cycleRunner) : BackgroundService
    {
        private static readonly TimeSpan Tick = TimeSpan.FromMinutes(10);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            logger.LogInformation("WantedBookBackfillBackgroundService started");

            await cycleRunner.RunPeriodicAsync(
                nameof(WantedBookBackfillBackgroundService),
                initialDelay: TimeSpan.FromMinutes(2),
                intervalProvider: () => Tick,
                runCycle: processor.RunCycleAsync,
                stoppingToken);

            logger.LogInformation("WantedBookBackfillBackgroundService stopped");
        }
    }

    public interface IWantedBookBackfillProcessor
    {
        Task RunCycleAsync(CancellationToken cancellationToken);
    }

    public class WantedBookBackfillProcessor(
        ILogger<WantedBookBackfillProcessor> logger,
        IServiceScopeFactory serviceScopeFactory) : IWantedBookBackfillProcessor
    {
        /// <summary>
        /// How many go per cycle. Ninety an hour, which drains a backlog of six hundred
        /// in about seven hours and stays under the hourly thank budget even in the worst
        /// case where every one of them needs the forum's button pressed - most do not,
        /// the availability check having already read their post. Sending the whole
        /// backlog at once would hand the download client six hundred jobs and fill the
        /// scratch disk before anyone saw it happen.
        /// </summary>
        private const int PerCycle = 15;

        public async Task RunCycleAsync(CancellationToken cancellationToken)
        {
            using var scope = serviceScopeFactory.CreateScope();
            var report = await scope.ServiceProvider
                .GetRequiredService<IAutoGrabBackfillService>()
                .RunAsync(PerCycle, cancellationToken);

            if (report.Sent > 0 || report.Considered > 0)
            {
                logger.LogInformation(
                    "Wanted-book backfill: {Considered} waiting, {Sent} sent, {Skipped} skipped",
                    report.Considered, report.Sent, report.Skipped);
            }
        }
    }
}
