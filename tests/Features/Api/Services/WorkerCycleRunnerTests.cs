using Microsoft.Extensions.DependencyInjection;
using Listenarr.Infrastructure.HostedServices;

namespace Listenarr.Tests.Features.Api.Services
{
    [Trait("Name", "WorkerCycleRunnerTests")]
    [Trait("Category", "BackgroundWorkers")]
    public class WorkerCycleRunnerTests
    {
        [Fact]
        public async Task RunPeriodicAsync_SuccessfulCycle_EmitsStartedAndCompleted()
        {
            var metrics = new Mock<IAppMetricsService>();
            using var cts = new CancellationTokenSource();
            var runner = CreateRunner(metrics);

            await runner.RunPeriodicAsync(
                "ExampleWorker",
                initialDelay: null,
                intervalProvider: () => TimeSpan.FromMinutes(10),
                runCycle: _ =>
                {
                    cts.Cancel();
                    return Task.CompletedTask;
                },
                cts.Token);

            metrics.Verify(m => m.Increment("worker.exampleworker.cycle.started", It.IsAny<double>()), Times.Once);
            metrics.Verify(m => m.Increment("worker.exampleworker.cycle.completed", It.IsAny<double>()), Times.Once);
        }

        [Fact]
        public async Task RunPeriodicAsync_NonFatalFailure_EmitsFailed()
        {
            var metrics = new Mock<IAppMetricsService>();
            using var cts = new CancellationTokenSource();
            var runner = CreateRunner(metrics);

            await runner.RunPeriodicAsync(
                "ExampleWorker",
                initialDelay: null,
                intervalProvider: () => TimeSpan.FromMinutes(10),
                runCycle: _ =>
                {
                    cts.Cancel();
                    throw new InvalidOperationException("cycle failed");
                },
                cts.Token);

            metrics.Verify(m => m.Increment("worker.exampleworker.cycle.started", It.IsAny<double>()), Times.Once);
            metrics.Verify(m => m.Increment("worker.exampleworker.cycle.failed", It.IsAny<double>()), Times.Once);
        }

        [Fact]
        public async Task RunPeriodicAsync_CanceledBeforeInitialDelay_EmitsSkipped()
        {
            var metrics = new Mock<IAppMetricsService>();
            using var cts = new CancellationTokenSource();
            await cts.CancelAsync();
            var runner = CreateRunner(metrics);

            await runner.RunPeriodicAsync(
                "ExampleWorker",
                initialDelay: TimeSpan.FromMinutes(10),
                intervalProvider: () => TimeSpan.FromMinutes(10),
                runCycle: _ => Task.CompletedTask,
                cts.Token);

            metrics.Verify(m => m.Increment("worker.exampleworker.cycle.skipped", It.IsAny<double>()), Times.Once);
            metrics.Verify(m => m.Increment("worker.exampleworker.cycle.started", It.IsAny<double>()), Times.Never);
        }

        [Fact]
        public async Task RunPeriodicAsync_ShutdownDuringCycle_StopsWithoutFailureMetric()
        {
            var metrics = new Mock<IAppMetricsService>();
            using var cts = new CancellationTokenSource();
            var runner = CreateRunner(metrics);

            await runner.RunPeriodicAsync(
                "ExampleWorker",
                initialDelay: null,
                intervalProvider: () => TimeSpan.FromMinutes(10),
                runCycle: async cancellationToken =>
                {
                    await cts.CancelAsync();
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                },
                cts.Token);

            metrics.Verify(m => m.Increment("worker.exampleworker.cycle.skipped", It.IsAny<double>()), Times.Once);
            metrics.Verify(m => m.Increment("worker.exampleworker.cycle.failed", It.IsAny<double>()), Times.Never);
        }

        /// <summary>
        /// A scope factory that really hands out a configuration service, so the rank the
        /// cycle runs at is read rather than fallen back to.
        ///
        /// <para>
        /// Every other test here passes a bare <c>Mock.Of&lt;IServiceScopeFactory&gt;()</c>,
        /// whose CreateScope returns null - which means the read throws, the fallback
        /// catches it and the configured order is never exercised at all. That is a test
        /// passing while testing nothing, so the one case that matters is built properly.
        /// </para>
        /// </summary>
        private static IServiceScopeFactory ScopeServing(ApplicationSettings settings)
        {
            var configuration = new Mock<IConfigurationService>();
            configuration.Setup(c => c.GetApplicationSettingsAsync()).ReturnsAsync(settings);

            var provider = new Mock<IServiceProvider>();
            provider.Setup(p => p.GetService(typeof(IConfigurationService)))
                .Returns(configuration.Object);

            var scope = new Mock<IServiceScope>();
            scope.SetupGet(s => s.ServiceProvider).Returns(provider.Object);

            var scopes = new Mock<IServiceScopeFactory>();
            scopes.Setup(s => s.CreateScope()).Returns(scope.Object);
            return scopes.Object;
        }

        [Fact]
        public async Task TheCycleRunsAtThePlaceTheStoredOrderGivesIt()
        {
            var settings = new ApplicationSettings
            {
                JobPriorityOrderJson = JobPriorityOrder.Write(
                    ["SomeoneElse", "ExampleWorker"]),
            };

            var observed = -999;
            using var cts = new CancellationTokenSource();
            var runner = new WorkerCycleRunner(
                TimeProvider.System,
                Mock.Of<IAppMetricsService>(),
                new WorkerScheduleRegistry(TimeProvider.System),
                ScopeServing(settings),
                Mock.Of<ILogger<WorkerCycleRunner>>());

            await runner.RunPeriodicAsync(
                "ExampleWorker",
                initialDelay: null,
                intervalProvider: () => TimeSpan.FromMilliseconds(10),
                runCycle: _ =>
                {
                    observed = LaneWork.Rank;
                    cts.Cancel();
                    return Task.CompletedTask;
                },
                cts.Token);

            // Second in the stored order, so rank 1 - not the declared default, and not
            // the fallback either, both of which would read as Foremost.
            Assert.Equal(1, observed);
            Assert.NotEqual(LaneWork.Foremost, observed);
        }

        [Fact]
        public async Task ACycleStillRunsWhenTheOrderCannotBeRead()
        {
            // A settings row that cannot be read must not stop a loop; the worker's
            // declared place stands in.
            var ran = false;
            using var cts = new CancellationTokenSource();
            var runner = CreateRunner(new Mock<IAppMetricsService>());

            await runner.RunPeriodicAsync(
                "ExampleWorker",
                initialDelay: null,
                intervalProvider: () => TimeSpan.FromMilliseconds(10),
                runCycle: _ =>
                {
                    ran = true;
                    cts.Cancel();
                    return Task.CompletedTask;
                },
                cts.Token,
                LanePriority.Exploring);

            Assert.True(ran);
        }

        private static WorkerCycleRunner CreateRunner(
            Mock<IAppMetricsService> metrics, IWorkerScheduleRegistry? schedules = null) =>
            new(
                TimeProvider.System,
                metrics.Object,
                schedules ?? new WorkerScheduleRegistry(TimeProvider.System),
                Mock.Of<IServiceScopeFactory>(),
                Mock.Of<ILogger<WorkerCycleRunner>>());
    }
}
