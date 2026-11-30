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
using Listenarr.Application.Audiobooks.Conversion;
using Listenarr.Application.Audiobooks.Tagging;
using Listenarr.Domain.Audiobooks.Quality;
using Listenarr.Infrastructure.Library.Tagging;
using Listenarr.Tests.Builders;
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Infrastructure.Library.Tagging
{
    /// <summary>
    /// A job that rewrites a file re-measures the health facts it just invalidated.
    ///
    /// <para>
    /// The health page reads stored facts and nothing else recomputed them, so a write
    /// that corrected a book's tags left it still reporting that its files did not carry
    /// them. Measured on a 10,576-book library: 3,398 books in exactly that state after a
    /// successful write, which is why the score did not move for 137,409 written tags.
    /// </para>
    ///
    /// <para>
    /// The kind filter is asserted directly. Driving a <c>Tags</c> job to completion would
    /// need the whole publication stack — root folders, the mover, the journal — standing
    /// behind a decision that is one expression, so the wiring is covered by the negative
    /// case here and by the rename workflow's own tests.
    /// </para>
    /// </summary>
    [Trait("Name", "TagJobProcessorHealthFactsTests")]
    [Trait("Category", "Tagging")]
    public sealed class TagJobProcessorHealthFactsTests : BaseTests
    {
        private readonly Mock<ITagQueueService> _queue = new();
        private readonly Mock<ILibraryTagIndexService> _index = new();
        private readonly Mock<IAudioQualityService> _prober = new();
        private readonly Mock<IChapterRepairService> _chapters = new();
        private readonly ApplicationSettings _settings = new();
        private readonly Queue<TagJob> _pending = new();

        [Theory]
        [InlineData(TagJobKind.Tags, true)]
        [InlineData(TagJobKind.Chapters, true)]
        [InlineData(TagJobKind.Probe, false)]
        [InlineData(TagJobKind.Audit, false)]
        [InlineData(TagJobKind.AuditFurther, false)]
        [InlineData(TagJobKind.Plan, false)]
        public void OnlyTheKindsThatRewriteTheFile_InvalidateTheFacts(TagJobKind kind, bool rewrites) =>
            Assert.Equal(rewrites, TagJobProcessor.RewritesTheFile(kind));

        [Theory]
        [InlineData(TagJobKind.Probe)]
        [InlineData(TagJobKind.Plan)]
        public async Task AJobThatWritesNothingToTheFile_DoesNotReMeasure(TagJobKind kind)
        {
            // These store their own verdict, so a rebuild would read every file again to
            // learn nothing. Asserted through the processor because a completed job is
            // exactly where the rebuild now hangs.
            GivenJob(kind);

            await BuildProcessor().RunCycleAsync(CancellationToken.None);

            _queue.Verify(
                q => q.CompleteAsync(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<CancellationToken>()),
                Times.Once);
            _index.Verify(
                i => i.BuildAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<int[]>()),
                Times.Never);
        }

        private void GivenJob(TagJobKind kind) =>
            _pending.Enqueue(new TagJob
            {
                AudiobookId = 42,
                Kind = kind,
                Trigger = TagTrigger.Manual,
                FileCount = 1,
                SelectedFileIdsJson = "[1]",
            });

        private TagJobProcessor BuildProcessor()
        {
            var audiobooks = new Mock<IAudiobookRepository>();
            audiobooks
                .Setup(r => r.GetByIdAsync(It.IsAny<int>()))
                .ReturnsAsync((int id) => new AudiobookBuilder().WithId(id).WithTitle($"Book {id}").Build());
            var moves = new Mock<IMoveQueueService>();
            moves
                .Setup(m => m.EnsureFilesystemMutationAllowedAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);
            var paths = new Mock<IApplicationPathService>();
            paths
                .Setup(p => p.ResolveFromConfig(It.IsAny<string>()))
                .Returns(Path.Combine(Path.GetTempPath(), "listenarr-no-such-scratch"));
            var configuration = new Mock<IConfigurationService>();
            configuration.Setup(c => c.GetApplicationSettingsAsync()).ReturnsAsync(_settings);

            _queue.Setup(q => q.RecoverAbandonedJobsAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
            _queue
                .Setup(q => q.ClaimNextAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => _pending.Count > 0 ? _pending.Dequeue() : null);
            _queue
                .Setup(q => q.HeartbeatAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);
            _queue
                .Setup(q => q.ReportProgressAsync(It.IsAny<Guid>(), It.IsAny<TagJobPhase>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);
            _queue
                .Setup(q => q.CompleteAsync(It.IsAny<Guid>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            _prober
                .Setup(p => p.ProbeAsync(It.IsAny<int>(), It.IsAny<IProgress<double>?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AudioQualityReport(
                    AudioQuality.Clean,
                    "clean",
                    new AudioQualityMetrics(-70, 2, 8000, -25, 0, null, 10),
                    false,
                    false));
            _chapters
                .Setup(r => r.PlanAsync(
                    It.IsAny<int>(),
                    It.IsAny<IReadOnlyCollection<int>?>(),
                    It.IsAny<IProgress<double>?>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync((int id, IReadOnlyCollection<int>? _, IProgress<double>? _, CancellationToken _) =>
                    new ChapterRepairPreview(id, []));

            var services = new ServiceCollection();
            services.AddSingleton(_queue.Object);
            services.AddSingleton(_prober.Object);
            services.AddSingleton(_chapters.Object);
            services.AddSingleton(_index.Object);
            services.AddSingleton(new Mock<IConversionQueueService>().Object);
            services.AddSingleton(configuration.Object);
            services.AddSingleton(audiobooks.Object);
            services.AddSingleton(moves.Object);
            services.AddSingleton(paths.Object);
            services.AddSingleton(new Mock<IToastService>().Object);

            var scopes = services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
            return new TagJobProcessor(scopes, NullLogger<TagJobProcessor>.Instance);
        }
    }
}
