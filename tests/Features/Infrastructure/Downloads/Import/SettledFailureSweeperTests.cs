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
    /// A failure is seen through - another source looked for where one is owed - and then
    /// an automatic grab with nothing left to try comes off the Activity page.
    /// </summary>
    [Trait("Name", "SettledFailureSweeperTests")]
    [Trait("Category", "Downloads")]
    public sealed class SettledFailureSweeperTests : BaseTests
    {
        private readonly Mock<IDownloadRepository> _downloads = new();
        private readonly Mock<IAudiobookRepository> _audiobooks = new();
        private readonly Mock<IConfigurationService> _configuration = new();
        private readonly Mock<IDownloadService> _downloadService = new();
        private readonly Mock<IHistoryRepository> _history = new();
        private readonly ApplicationSettings _settings = new() { FailedDownloadHandlingEnabled = true, FailedDownloadAutoSearch = true };
        private readonly List<string> _removed = [];
        private readonly List<int> _unobtainable = [];
        private readonly Dictionary<string, Download> _rows = [];

        private SettledFailureSweeper Build(params Download[] rows)
        {
            foreach (var row in rows)
            {
                _rows[row.Id] = row;
            }

            _downloads.Setup(r => r.GetSettledFailuresAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => [.. _rows.Values]);
            _downloads.Setup(r => r.GetByIdAsync(It.IsAny<string>())).ReturnsAsync((string id) => _rows.GetValueOrDefault(id));
            _downloads.Setup(r => r.RemoveAsync(It.IsAny<string>())).Callback<string>(id => { _removed.Add(id); _rows.Remove(id); }).Returns(Task.CompletedTask);
            _configuration.Setup(c => c.GetApplicationSettingsAsync()).ReturnsAsync(_settings);
            _audiobooks.Setup(a => a.GetByIdAsync(It.IsAny<int>())).ReturnsAsync((int id) => new Audiobook { Id = id, Title = $"Book {id}", Asin = $"B00000{id:0000}", Monitored = true });
            _history.Setup(h => h.GetByAudiobookIdAsync(It.IsAny<int>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
            _downloadService.Setup(s => s.SearchAndDownloadAsync(It.IsAny<int>())).ReturnsAsync(new SearchAndDownloadResult { Success = false });
            return new SettledFailureSweeper(
                _downloads.Object,
                _audiobooks.Object,
                _configuration.Object,
                _downloadService.Object,
                _history.Object,
                (audiobook, _) => { _unobtainable.Add(audiobook.Id); return Task.CompletedTask; },
                NullLogger.Instance);
        }

        private static Download Row(string id, DownloadStatus status, bool automatic, bool followUp = false, int audiobookId = 7, DownloadFailureReason? reason = DownloadFailureReason.Health)
        {
            var download = new Download { Id = id, Title = id, Status = status, AudiobookId = audiobookId, FailureReason = status == DownloadStatus.Failed ? reason : null };
            download.SetMetadata(DownloadMetadataKeys.AutomaticGrab, automatic);
            if (followUp)
            {
                download.SetMetadata(SettledFailurePolicy.FollowUpKey, SettledFailurePolicy.LookForAnotherSource);
            }

            return download;
        }

        [Fact]
        public async Task AutomaticGrabsWithNothingLeftToTry_ComeOffActivity_AndASomebodysGrabStays()
        {
            var sweeper = Build(
                Row("auto-failed", DownloadStatus.Failed, automatic: true),
                Row("auto-refused", DownloadStatus.ImportBlocked, automatic: true),
                Row("by-hand", DownloadStatus.Failed, automatic: false),
                Row("disk-full", DownloadStatus.Failed, automatic: true, reason: DownloadFailureReason.DiskSpace));

            var summary = await sweeper.SweepAsync(CancellationToken.None);

            Assert.Equal(["auto-failed", "auto-refused"], _removed);
            Assert.Equal(new SettledFailureSummary(0, 2, 2), summary);
            _downloadService.Verify(s => s.SearchAndDownloadAsync(It.IsAny<int>()), Times.Never);
        }

        [Fact]
        public async Task ARefusedImport_GetsItsSearchForAnotherSource_BeforeItGoes()
        {
            var sweeper = Build(Row("refused", DownloadStatus.ImportBlocked, automatic: true, followUp: true));

            var summary = await sweeper.SweepAsync(CancellationToken.None);

            _downloadService.Verify(s => s.SearchAndDownloadAsync(7), Times.Once);
            Assert.Equal(1, summary.FollowedUp);
            // Nothing could be sent, so nothing is left to try and nobody is waiting on it.
            Assert.Equal(["refused"], _removed);
        }

        [Fact]
        public async Task ASomebodysRefusedImport_IsSearchedForToo_AndThenKeptWithItsNoteCleared()
        {
            var row = Row("by-hand", DownloadStatus.ImportBlocked, automatic: false, followUp: true);
            var sweeper = Build(row);

            await sweeper.SweepAsync(CancellationToken.None);
            await sweeper.SweepAsync(CancellationToken.None);

            _downloadService.Verify(s => s.SearchAndDownloadAsync(7), Times.Once);
            Assert.Empty(_removed);
            Assert.Null(row.GetMetadataString(SettledFailurePolicy.FollowUpKey));
        }

        [Fact]
        public async Task WhenTheSearchFindsNothingAtAll_TheBookIsRecordedAsUnobtainableForNow()
        {
            var sweeper = Build(Row("refused", DownloadStatus.ImportBlocked, automatic: true, followUp: true));
            _downloadService.Setup(s => s.SearchAndDownloadAsync(7)).ReturnsAsync(new SearchAndDownloadResult { NothingObtainable = true });

            await sweeper.SweepAsync(CancellationToken.None);

            Assert.Equal([7], _unobtainable);
        }

        [Fact]
        public async Task AReplacementThatWasGrabbed_HasAlreadyClearedTheRow_AndThatIsNotAnError()
        {
            var sweeper = Build(Row("refused", DownloadStatus.ImportBlocked, automatic: true, followUp: true));
            _downloadService
                .Setup(s => s.SearchAndDownloadAsync(7))
                .Callback(() => _rows.Remove("refused"))
                .ReturnsAsync(new SearchAndDownloadResult { Success = true, DownloadId = "replacement" });

            var summary = await sweeper.SweepAsync(CancellationToken.None);

            Assert.Empty(_removed);
            Assert.Equal(new SettledFailureSummary(1, 0, 0), summary);
        }

        [Theory]
        [InlineData("switched off")]
        [InlineData("not monitored")]
        [InlineData("has files")]
        [InlineData("allowance spent")]
        public async Task NoSearchIsMade_WhenOneWouldBeWrong_AndTheNoteIsStillPaidOff(string why)
        {
            var sweeper = Build(Row("refused", DownloadStatus.ImportBlocked, automatic: true, followUp: true));
            switch (why)
            {
                case "switched off":
                    _settings.FailedDownloadAutoSearch = false;
                    break;
                case "not monitored":
                    _audiobooks.Setup(a => a.GetByIdAsync(7)).ReturnsAsync(new Audiobook { Id = 7, Title = "Book", Monitored = false });
                    break;
                case "has files":
                    _audiobooks.Setup(a => a.GetByIdAsync(7)).ReturnsAsync(new Audiobook { Id = 7, Title = "Book", Monitored = true, Files = [new AudiobookFile { Path = "a.m4b" }] });
                    break;
                default:
                    _history.Setup(h => h.GetByAudiobookIdAsync(7, It.IsAny<CancellationToken>())).ReturnsAsync(
                        [.. Enumerable.Range(0, DownloadFailurePolicy.MaxAutomaticAttemptsPerDay).Select(i => new History { AudiobookId = 7, EventType = i % 2 == 0 ? HistoryEvents.ImportFailed : HistoryEvents.DownloadFailed, Timestamp = DateTime.UtcNow.AddHours(-i) })]);
                    break;
            }

            await sweeper.SweepAsync(CancellationToken.None);

            _downloadService.Verify(s => s.SearchAndDownloadAsync(It.IsAny<int>()), Times.Never);
            Assert.Equal(["refused"], _removed);
        }

        [Fact]
        public async Task OnlyACoupleOfSearchesAreMadeAPass_AndTheRestKeepTheirNote()
        {
            var rows = Enumerable.Range(1, 5).Select(i => Row($"refused-{i}", DownloadStatus.ImportBlocked, automatic: true, followUp: true, audiobookId: i)).ToArray();
            var sweeper = Build(rows);

            var summary = await sweeper.SweepAsync(CancellationToken.None);

            Assert.Equal(SettledFailureSweeper.MaxFollowUpsPerPass, summary.FollowedUp);
            _downloadService.Verify(s => s.SearchAndDownloadAsync(It.IsAny<int>()), Times.Exactly(SettledFailureSweeper.MaxFollowUpsPerPass));
            Assert.Equal(3, _rows.Values.Count(row => row.GetMetadataString(SettledFailurePolicy.FollowUpKey) != null));
        }

        [Fact]
        public async Task TheDaysAllowance_IsCountedFromHistory_SoClearingRowsDoesNotResetIt()
        {
            var now = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);
            List<History> Events(int count, TimeSpan age) =>
                [.. Enumerable.Range(0, count).Select(_ => new History { AudiobookId = 7, EventType = HistoryEvents.ImportFailed, Timestamp = now - age })];

            _history.Setup(h => h.GetByAudiobookIdAsync(7, It.IsAny<CancellationToken>())).ReturnsAsync(Events(5, TimeSpan.FromHours(3)));
            Assert.True(await FailureAllowance.ExhaustedAsync(_history.Object, 7, now, CancellationToken.None));

            _history.Setup(h => h.GetByAudiobookIdAsync(7, It.IsAny<CancellationToken>())).ReturnsAsync(Events(4, TimeSpan.FromHours(3)));
            Assert.False(await FailureAllowance.ExhaustedAsync(_history.Object, 7, now, CancellationToken.None));

            // Yesterday's losses are yesterday's, and an import that succeeded is not a loss.
            _history.Setup(h => h.GetByAudiobookIdAsync(7, It.IsAny<CancellationToken>())).ReturnsAsync(
                [.. Events(5, TimeSpan.FromHours(30)), new History { AudiobookId = 7, EventType = HistoryEvents.Imported, Timestamp = now }]);
            Assert.False(await FailureAllowance.ExhaustedAsync(_history.Object, 7, now, CancellationToken.None));
        }
    }
}
