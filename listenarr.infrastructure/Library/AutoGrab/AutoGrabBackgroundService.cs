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
    /// Runs auto-grab on its interval. One run adds at most what the setting allows, so
    /// a list that has filled up overnight arrives over hours rather than in one burst
    /// that fills a disk before anyone sees it.
    /// </summary>
    public class AutoGrabBackgroundService(
        ILogger<AutoGrabBackgroundService> logger,
        IAutoGrabProcessor processor,
        IWorkerCycleRunner cycleRunner) : BackgroundService
    {
        private static readonly TimeSpan Tick = TimeSpan.FromMinutes(1);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            logger.LogInformation("AutoGrabBackgroundService started");

            await cycleRunner.RunPeriodicAsync(
                nameof(AutoGrabBackgroundService),
                initialDelay: TimeSpan.FromMinutes(5),
                intervalProvider: () => Tick,
                runCycle: processor.RunCycleAsync,
                stoppingToken);

            logger.LogInformation("AutoGrabBackgroundService stopped");
        }
    }

    public interface IAutoGrabProcessor
    {
        Task RunCycleAsync(CancellationToken cancellationToken);

        /// <summary>
        /// When the next run will start, or null when none will — the switch is off, or
        /// no cycle has looked yet.
        ///
        /// <para>
        /// The loop's own tick is a minute and says nothing: it wakes, reads its clock
        /// and goes back to sleep until the configured interval has passed. This is that
        /// clock, so a page can say when the queue next moves instead of guessing from a
        /// tick that means nothing.
        /// </para>
        /// </summary>
        DateTime? NextRunAt { get; }

        /// <summary>
        /// When the run now in progress began, or null when none is.
        ///
        /// <para>
        /// A run is not an instant. Measured here it walks the list for the best part of
        /// an hour, so "when does the queue next move" is answered by the run already
        /// going, not by the next one - which is what the ETA pointed at, putting every
        /// book a full interval away while the thing that would take it was running.
        /// </para>
        /// </summary>
        DateTime? RunningSince { get; }
    }

    public class AutoGrabProcessor(
        ILogger<AutoGrabProcessor> logger,
        IServiceScopeFactory serviceScopeFactory,
        IAutoGrabTrigger trigger,
        TimeProvider timeProvider) : IAutoGrabProcessor
    {
        private DateTime? _lastRunStartedAt;

        public DateTime? NextRunAt { get; private set; }

        public DateTime? RunningSince { get; private set; }

        /// <summary>
        /// One run when the configured interval has elapsed and the switch is on.
        /// Everything is read fresh each cycle, so turning it off takes effect at the
        /// next tick rather than at the next restart.
        /// </summary>
        public async Task RunCycleAsync(CancellationToken cancellationToken)
        {
            using var scope = serviceScopeFactory.CreateScope();
            var settings = AutoGrabSettingsJson.Read(
                (await scope.ServiceProvider
                    .GetRequiredService<IConfigurationService>()
                    .GetApplicationSettingsAsync()).AutoGrabSettingsJson);

            if (!settings.Enabled || !settings.Active.Any())
            {
                // Nothing is scheduled, which is not the same as "soon": a page showing
                // a time here would be promising a run that is never going to happen.
                NextRunAt = null;
                return;
            }

            var now = timeProvider.GetUtcNow().UtcDateTime;
            var interval = TimeSpan.FromMinutes(settings.IntervalMinutes);
            // Read from the same clock the gate below uses, each tick, so a changed
            // interval is reflected within the minute rather than at the next restart.
            NextRunAt = _lastRunStartedAt is { } last ? last + interval : now;

            // Somebody has just changed what is followed; the interval is for the
            // unattended case, not for making a person wait an hour to see their tick
            // do something.
            var askedFor = trigger.Consume();
            if (!askedFor
                && _lastRunStartedAt.HasValue
                && now - _lastRunStartedAt.Value < interval)
            {
                return;
            }

            _lastRunStartedAt = now;
            NextRunAt = now + interval;
            RunningSince = now;
            try
            {
                var report = await scope.ServiceProvider
                    .GetRequiredService<IAutoGrabService>()
                    .RunAsync(cancellationToken);

                // Every run says what it did, including a run that did nothing. Logging
                // only when something was added or failed meant a run that deferred three
                // hundred candidates was indistinguishable from no run at all, and "why
                // is auto-grab on but nothing queued" had no answer anywhere in the log.
                logger.LogInformation(
                    "Auto-grab run: {Added} added, {Downloaded} sent, {Failed} failed, "
                    + "{Deferred} deferred of {Considered} candidates{Stopped}",
                    report.Added,
                    report.Downloaded,
                    report.Failed,
                    report.Deferred,
                    report.Added + report.Failed + report.Deferred,
                    string.IsNullOrWhiteSpace(report.StoppedBecause)
                        ? string.Empty
                        : $" - stopped: {report.StoppedBecause}");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (WorkerExceptionClassifier.IsNonFatal(ex))
            {
                logger.LogWarning(ex, "Auto-grab run failed");
            }
            finally
            {
                RunningSince = null;
            }
        }
    }
}
