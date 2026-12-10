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

using Listenarr.Infrastructure.Downloads.Import;
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Infrastructure.Downloads.Import
{
    /// <summary>
    /// An import commits in one transaction and the download is marked Moved by it. When
    /// something writes ImportPending back over that, the download sits in Activity as
    /// work that was already done. These rows have to find their own way back.
    /// </summary>
    [Trait("Name", "StalledImportRecoveryProcessorTests")]
    [Trait("Category", "Downloads")]
    public sealed class StalledImportRecoveryProcessorTests : BaseTests
    {
        private readonly Mock<IDownloadRepository> _downloads = new();
        private readonly Mock<IDownloadService> _downloadService = new();
        private readonly Mock<IDownloadProcessingJobService> _jobs = new();
        private readonly Mock<IDownloadClientGateway> _gateway = new();
        private readonly Mock<IConfigurationService> _configuration = new();
        private readonly List<Download> _saved = [];

        private StalledImportRecoveryProcessor Build(params Download[] awaiting) => Build(null, awaiting);

        private StalledImportRecoveryProcessor Build(IHistoryRepository? history, params Download[] awaiting)
        {
            _downloads
                .Setup(r => r.GetAwaitingImportAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(awaiting.ToList());
            _downloadService
                .Setup(s => s.UpdateAsync(It.IsAny<Download>()))
                .Callback<Download>(_saved.Add)
                .Returns(Task.CompletedTask);

            var provider = new Mock<IServiceProvider>();
            provider.Setup(p => p.GetService(typeof(IDownloadRepository))).Returns(_downloads.Object);
            provider.Setup(p => p.GetService(typeof(IDownloadService))).Returns(_downloadService.Object);
            provider.Setup(p => p.GetService(typeof(IDownloadProcessingJobService))).Returns(_jobs.Object);
            provider.Setup(p => p.GetService(typeof(IDownloadClientGateway))).Returns(_gateway.Object);
            provider.Setup(p => p.GetService(typeof(IConfigurationService))).Returns(_configuration.Object);
            if (history != null)
            {
                provider.Setup(p => p.GetService(typeof(IHistoryRepository))).Returns(history);
            }

            _configuration
                .Setup(c => c.GetDownloadClientConfigurationAsync(It.IsAny<string>()))
                .ReturnsAsync(new DownloadClientConfiguration { Id = "client", IsEnabled = true });

            var scope = new Mock<IServiceScope>();
            scope.Setup(s => s.ServiceProvider).Returns(provider.Object);
            var scopeFactory = new Mock<IServiceScopeFactory>();
            scopeFactory.Setup(f => f.CreateScope()).Returns(scope.Object);

            return new StalledImportRecoveryProcessor(
                NullLogger<StalledImportRecoveryProcessor>.Instance,
                scopeFactory.Object);
        }

        private static Download Awaiting(string id, DownloadStatus status, TimeSpan? age = null) => new()
        {
            Id = id,
            Title = id,
            Status = status,
            DownloadClientId = "client",
            StartedAt = DateTime.UtcNow - (age ?? TimeSpan.FromHours(2))
        };

        /// <summary>A job that has stopped for good: failed with its retries spent.</summary>
        private void AbandonedJobFor(string downloadId, string error, int retries = 3)
        {
            var job = new DownloadProcessingJob
            {
                Id = $"job-{downloadId}",
                DownloadId = downloadId,
                MaxRetries = retries,
                RetryCount = retries
            };
            job.MarkAsFailed(error);
            _jobs.Setup(s => s.GetJobsForDownloadAsync(downloadId)).ReturnsAsync([job]);
        }

        /// <summary>A job still working, or waiting to try again.</summary>
        private void LiveJobFor(string downloadId, ProcessingJobStatus status)
        {
            var job = new DownloadProcessingJob
            {
                Id = $"job-{downloadId}",
                DownloadId = downloadId,
                MaxRetries = 3,
                RetryCount = 3,
                Status = status
            };
            _jobs.Setup(s => s.GetJobsForDownloadAsync(downloadId)).ReturnsAsync([job]);
        }

        /// <summary>A job as the import leaves it when it commits.</summary>
        private void JobsFor(string downloadId, bool completed, bool committed)
        {
            var job = new DownloadProcessingJob { Id = $"job-{downloadId}", DownloadId = downloadId };
            if (committed)
            {
                job.SetCheckpoint("ImportCommitted");
            }

            if (completed)
            {
                job.MarkAsCompleted();
            }

            _jobs.Setup(s => s.GetJobsForDownloadAsync(downloadId)).ReturnsAsync([job]);
        }

        [Fact]
        public async Task ADownloadWhoseImportCommittedIsMarkedImported()
        {
            var download = Awaiting("pending", DownloadStatus.ImportPending);
            JobsFor("pending", completed: true, committed: true);

            await Build(download).RunCycleAsync(CancellationToken.None);

            Assert.Equal(DownloadStatus.Moved, download.Status);
            Assert.Single(_saved);
        }

        /// <summary>
        /// The other half of the same race: the retry found the source already consumed
        /// and blocked the import that had in fact succeeded.
        /// </summary>
        [Fact]
        public async Task ABlockedDownloadWhoseImportCommittedIsUnblockedAndMarkedImported()
        {
            var download = Awaiting("blocked", DownloadStatus.ImportBlocked);
            download.Blocked("Unable to import the download", "No importable files found");
            JobsFor("blocked", completed: true, committed: true);

            await Build(download).RunCycleAsync(CancellationToken.None);

            Assert.Equal(DownloadStatus.Moved, download.Status);
            // The reason it was blocked must not survive on a record now called imported.
            Assert.Null(download.ImportBlockReason);
            Assert.Single(_saved);
        }

        /// <summary>
        /// Completed is where a download sits when its import finished and nothing wrote
        /// the outcome back to the row. Five rows on this library sat there from
        /// 2026-10-27 with their files imported, their jobs complete and the checkpoint
        /// set - showing in Activity as unfinished work for six days, because the
        /// recovery query covered ImportPending, ImportBlocked and Paused but not this.
        /// </summary>
        [Fact]
        public async Task ACompletedDownloadWhoseImportFinishedIsMarkedImported()
        {
            var download = Awaiting("completed", DownloadStatus.Completed);
            JobsFor("completed", completed: true, committed: true);

            await Build(download).RunCycleAsync(CancellationToken.None);

            Assert.Equal(DownloadStatus.Moved, download.Status);
            Assert.Single(_saved);
        }

        /// <summary>
        /// A download that has only just finished downloading has no import behind it yet,
        /// and must be left for the import pipeline rather than hurried along.
        /// </summary>
        [Fact]
        public async Task ACompletedDownloadWithNoFinishedImportIsLeftAlone()
        {
            var download = Awaiting("fresh-completed", DownloadStatus.Completed);
            _jobs.Setup(s => s.GetJobsForDownloadAsync("fresh-completed")).ReturnsAsync([]);

            await Build(download).RunCycleAsync(CancellationToken.None);

            Assert.Equal(DownloadStatus.Completed, download.Status);
            Assert.Empty(_saved);
        }

        /// <summary>
        /// Nor is a completed download whose import job is still running touched, which is
        /// the ordinary case a moment after the client finishes.
        /// </summary>
        [Fact]
        public async Task ACompletedDownloadWhoseImportIsStillRunningIsLeftAlone()
        {
            var download = Awaiting("importing-now", DownloadStatus.Completed);
            JobsFor("importing-now", completed: false, committed: true);

            await Build(download).RunCycleAsync(CancellationToken.None);

            Assert.Equal(DownloadStatus.Completed, download.Status);
            Assert.Empty(_saved);
        }

        [Fact]
        public async Task ADownloadStillBeingImportedIsLeftAlone()
        {
            var download = Awaiting("running", DownloadStatus.ImportPending);
            // The checkpoint is written in the committing transaction, so a job carrying
            // it but not yet complete has not finished.
            JobsFor("running", completed: false, committed: true);

            await Build(download).RunCycleAsync(CancellationToken.None);

            Assert.Equal(DownloadStatus.ImportPending, download.Status);
            Assert.Empty(_saved);
        }

        [Fact]
        public async Task ADownloadWhoseJobFinishedWithoutCommittingIsLeftAlone()
        {
            var download = Awaiting("failed", DownloadStatus.ImportBlocked);
            JobsFor("failed", completed: true, committed: false);

            await Build(download).RunCycleAsync(CancellationToken.None);

            Assert.Equal(DownloadStatus.ImportBlocked, download.Status);
            Assert.Empty(_saved);
        }

        [Fact]
        public async Task ADownloadWithNoJobAtAllIsLeftAlone()
        {
            var download = Awaiting("orphan", DownloadStatus.ImportPending);
            _jobs.Setup(s => s.GetJobsForDownloadAsync("orphan")).ReturnsAsync([]);

            await Build(download).RunCycleAsync(CancellationToken.None);

            Assert.Equal(DownloadStatus.ImportPending, download.Status);
            Assert.Empty(_saved);
        }

        /// <summary>One row that cannot be put right must not strand the rest.</summary>
        [Fact]
        public async Task OneUnrecoverableRowDoesNotStopTheOthers()
        {
            var bad = Awaiting("bad", DownloadStatus.ImportPending);
            var good = Awaiting("good", DownloadStatus.ImportPending);
            _jobs.Setup(s => s.GetJobsForDownloadAsync("bad")).ThrowsAsync(new InvalidOperationException("boom"));
            JobsFor("good", completed: true, committed: true);

            await Build(bad, good).RunCycleAsync(CancellationToken.None);

            Assert.Equal(DownloadStatus.ImportPending, bad.Status);
            Assert.Equal(DownloadStatus.Moved, good.Status);
            Assert.Single(_saved);
        }

        [Fact]
        public async Task NothingAwaitingImportCostsNoWork()
        {
            await Build().RunCycleAsync(CancellationToken.None);

            Assert.Empty(_saved);
            _jobs.Verify(s => s.GetJobsForDownloadAsync(It.IsAny<string>()), Times.Never);
        }

        /// <summary>
        /// NZBGet holds par2 paused; once the content finishes, every file left in the
        /// group is paused, so the group reads as paused and is never post-processed. The
        /// download is done and nothing but a resume will let the client say so.
        /// </summary>
        [Fact]
        public async Task ADownloadLeftPausedAtTheClientIsResumed()
        {
            var download = Awaiting("paused", DownloadStatus.Paused);
            _gateway
                .Setup(g => g.ResumeAsync(It.IsAny<DownloadClientConfiguration>(), download, It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);

            await Build(download).RunCycleAsync(CancellationToken.None);

            _gateway.Verify(
                g => g.ResumeAsync(It.IsAny<DownloadClientConfiguration>(), download, It.IsAny<CancellationToken>()),
                Times.Once);
            // Nothing is claimed about the import here: resuming lets the client finish,
            // and the import follows on its own.
            Assert.Equal(DownloadStatus.Paused, download.Status);
        }

        [Fact]
        public async Task ADownloadThatOnlyJustPausedIsGivenTimeFirst()
        {
            var download = Awaiting("fresh", DownloadStatus.Paused, age: TimeSpan.FromMinutes(5));

            await Build(download).RunCycleAsync(CancellationToken.None);

            _gateway.Verify(
                g => g.ResumeAsync(It.IsAny<DownloadClientConfiguration>(), It.IsAny<Download>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        /// <summary>A client that ignores the nudge must not be asked on every cycle.</summary>
        [Fact]
        public async Task APausedDownloadIsNotNudgedAgainStraightAway()
        {
            var download = Awaiting("stubborn", DownloadStatus.Paused);
            _gateway
                .Setup(g => g.ResumeAsync(It.IsAny<DownloadClientConfiguration>(), download, It.IsAny<CancellationToken>()))
                .ReturnsAsync(false);

            var processor = Build(download);
            await processor.RunCycleAsync(CancellationToken.None);
            await processor.RunCycleAsync(CancellationToken.None);

            _gateway.Verify(
                g => g.ResumeAsync(It.IsAny<DownloadClientConfiguration>(), download, It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Fact]
        public async Task APausedDownloadWithNoClientIsLeftAlone()
        {
            var download = Awaiting("clientless", DownloadStatus.Paused);
            download.DownloadClientId = null;

            await Build(download).RunCycleAsync(CancellationToken.None);

            _gateway.Verify(
                g => g.ResumeAsync(It.IsAny<DownloadClientConfiguration>(), It.IsAny<Download>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        /// <summary>
        /// A job that has spent its retries is not pending anything, and a row that goes
        /// on saying "Importing" hides that from the operator. Two rows on this library
        /// sat like that from 2026-10-28 until it was noticed by eye.
        /// </summary>
        [Fact]
        public async Task ADownloadWhoseImportJobGaveUpIsBlockedWithItsReason()
        {
            var download = Awaiting("abandoned", DownloadStatus.ImportPending);
            AbandonedJobFor("abandoned", "No importable files found (max retries (3) exceeded)");

            await Build(download).RunCycleAsync(CancellationToken.None);

            Assert.Equal(DownloadStatus.ImportBlocked, download.Status);
            Assert.Equal("Unable to import the download", download.ImportBlockReason);
            Assert.Contains(
                "No importable files found",
                string.Join(" ", download.ImportBlockMessages ?? []));
            Assert.Single(_saved);
        }

        /// <summary>
        /// An import still running, or waiting out its backoff, is alive. Blocking it
        /// would take a download away from the pipeline that is still working on it.
        /// </summary>
        [Theory]
        [InlineData(ProcessingJobStatus.Pending)]
        [InlineData(ProcessingJobStatus.Processing)]
        [InlineData(ProcessingJobStatus.Retry)]
        public async Task ADownloadWhoseJobIsStillAliveIsLeftAlone(ProcessingJobStatus status)
        {
            var download = Awaiting("alive", DownloadStatus.ImportPending);
            LiveJobFor("alive", status);

            await Build(download).RunCycleAsync(CancellationToken.None);

            Assert.Equal(DownloadStatus.ImportPending, download.Status);
            Assert.Empty(_saved);
        }

        /// <summary>
        /// An import that is refused is refused on the first attempt: its job is marked
        /// failed with no retry spent, and nothing ever picks a failed job up again. This
        /// used to be read as "between attempts", which no refusal ever left.
        /// </summary>
        [Fact]
        public async Task ARefusedImportIsFinishedThoughItsRetriesWereNeverUsed()
        {
            var download = Awaiting("refused", DownloadStatus.ImportPending);
            var job = new DownloadProcessingJob { Id = "job-refused", DownloadId = "refused", MaxRetries = 3, RetryCount = 0 };
            job.MarkAsFailed("Unable to import 12 of 12 file(s): Incomplete: 4h 02m of the declared 9h 30m.");
            _jobs.Setup(s => s.GetJobsForDownloadAsync("refused")).ReturnsAsync([job]);

            await Build(download).RunCycleAsync(CancellationToken.None);

            Assert.Equal(DownloadStatus.ImportBlocked, download.Status);
            Assert.Contains("Incomplete", Assert.Single(download.ImportBlockMessages!));
        }

        /// <summary>
        /// Seventeen downloads on this library sat "Completed" for up to three days with
        /// their import refused: the write that should have blocked them was lost. They are
        /// blocked now, and one refused within the hour is still owed its search for
        /// another source - unless what arrived was a pack, or the refusal is old news.
        /// </summary>
        [Theory]
        [InlineData("Unable to import 12 of 12 file(s): Incomplete: 4h 02m of the declared 9h 30m.", 5, true)]
        [InlineData("Unable to import 141 of 141 file(s): Overrun: 412h against a declared 9h — 43x, so these files are more than one book.", 5, false)]
        [InlineData("Unable to import 12 of 12 file(s): Incomplete: 4h 02m of the declared 9h 30m.", 60 * 30, false)]
        public async Task ACompletedDownloadWhoseImportWasRefusedIsBlocked(string refusal, int minutesAgo, bool owedAFollowUp)
        {
            var download = Awaiting("left-completed", DownloadStatus.Completed);
            var job = new DownloadProcessingJob { Id = "job-left", DownloadId = "left-completed", MaxRetries = 3, RetryCount = 0 };
            job.MarkAsFailed(refusal);
            job.CompletedAt = DateTime.UtcNow.AddMinutes(-minutesAgo);
            _jobs.Setup(s => s.GetJobsForDownloadAsync("left-completed")).ReturnsAsync([job]);

            await Build(download).RunCycleAsync(CancellationToken.None);

            Assert.Equal(DownloadStatus.ImportBlocked, download.Status);
            Assert.Equal(
                owedAFollowUp ? SettledFailurePolicy.LookForAnotherSource : null,
                download.GetMetadataString(SettledFailurePolicy.FollowUpKey));
        }

        /// <summary>
        /// Finished jobs are cleared away in time. A download left "Completed" with none is
        /// blocked on the history's word - but only an old one, and only when failing is
        /// the last thing the history says of it.
        /// </summary>
        [Theory]
        [InlineData(72, HistoryEvents.ImportFailed, true)]
        [InlineData(2, HistoryEvents.ImportFailed, false)]
        [InlineData(72, HistoryEvents.DownloadCompleted, false)]
        public async Task ADownloadWithNoJobLeftIsBlockedWhenTheHistoryRemembersItsRefusal(int hoursOld, string lastEvent, bool blocked)
        {
            var download = Awaiting("no-job", DownloadStatus.Completed, TimeSpan.FromHours(hoursOld));
            download.AudiobookId = 7;
            _jobs.Setup(s => s.GetJobsForDownloadAsync("no-job")).ReturnsAsync([]);
            var history = new Mock<IHistoryRepository>();
            history.Setup(h => h.GetByAudiobookIdAsync(7, It.IsAny<CancellationToken>())).ReturnsAsync(
            [
                new History { AudiobookId = 7, DownloadId = "NO-JOB", EventType = HistoryEvents.Grabbed, Timestamp = DateTime.UtcNow.AddHours(-hoursOld) },
                new History { AudiobookId = 7, DownloadId = "NO-JOB", EventType = lastEvent, Message = "Unable to import 3 of 3 file(s): Incomplete.", Timestamp = DateTime.UtcNow.AddHours(-hoursOld + 1) },
                new History { AudiobookId = 7, DownloadId = "ANOTHER", EventType = HistoryEvents.ImportFailed, Timestamp = DateTime.UtcNow }
            ]);

            await Build(history.Object, download).RunCycleAsync(CancellationToken.None);

            Assert.Equal(blocked ? DownloadStatus.ImportBlocked : DownloadStatus.Completed, download.Status);
        }

        /// <summary>
        /// A download already blocked is where this rule would put it, so it must not be
        /// touched again - re-blocking would stack another copy of the reason onto it.
        /// </summary>
        [Fact]
        public async Task ADownloadAlreadyBlockedIsNotBlockedAgain()
        {
            var download = Awaiting("already", DownloadStatus.ImportBlocked);
            download.Blocked("Unable to import the download", "No importable files found");
            AbandonedJobFor("already", "No importable files found (max retries (3) exceeded)");

            await Build(download).RunCycleAsync(CancellationToken.None);

            Assert.Equal(DownloadStatus.ImportBlocked, download.Status);
            Assert.Single(download.ImportBlockMessages!);
            Assert.Empty(_saved);
        }

        /// <summary>A paused download never commits an import, so it must not be "recovered".</summary>
        [Fact]
        public async Task APausedDownloadIsNeverMarkedImported()
        {
            var download = Awaiting("paused-not-imported", DownloadStatus.Paused);
            JobsFor("paused-not-imported", completed: true, committed: true);
            _gateway
                .Setup(g => g.ResumeAsync(It.IsAny<DownloadClientConfiguration>(), download, It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);

            await Build(download).RunCycleAsync(CancellationToken.None);

            Assert.NotEqual(DownloadStatus.Moved, download.Status);
        }
    }
}
