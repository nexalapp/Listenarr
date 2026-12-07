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
using Listenarr.Application.Audiobooks.Suggestions;
using Listenarr.Tests.Builders;
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Infrastructure.Downloads.Monitoring
{
    /// <summary>
    /// What setting a release aside for a book leaves behind, whoever asks for it: the
    /// download monitor when a client reports a failure, the import when it refuses
    /// what arrived.
    /// </summary>
    [Trait("Name", "ReleaseBlockRecorderTests")]
    [Trait("Category", "DownloadFailures")]
    public sealed class ReleaseBlockRecorderTests : BaseTests
    {
        private async Task<Download> ADownloadForAsync(string? asin)
        {
            var book = new AudiobookBuilder().WithBasePath(FileService.GetTempPath()).Build();
            book.Asin = asin;
            book = await _audiobookRepository.AddAsync(book);

            return await _downloadRepository.AddAsync(new DownloadBuilder()
                .WithAudiobook(book)
                .WithTitle("Tunnels of Blood")
                .WithCompletedStatus(at: DateTime.UtcNow)
                .Build());
        }

        [Fact]
        public async Task TheReleaseIsBlockedForTheBook_UnderTheReasonAndInTheWordsGiven()
        {
            var download = await ADownloadForAsync("B00TESTBLK");

            await ReleaseBlockRecorder.BlockAsync(
                _provider,
                download,
                DownloadFailureReason.ImportRefused,
                "The download holds 1h 52m of a book that runs 4h 31m.",
                NullLogger.Instance,
                CancellationToken.None);

            var block = Assert.Single(await _provider.GetRequiredService<IReleaseBlocklistRepository>()
                .GetForAudiobookAsync(download.AudiobookId!.Value));
            Assert.Equal(DownloadFailureReason.ImportRefused, block.Reason);
            Assert.Equal("The download holds 1h 52m of a book that runs 4h 31m.", block.Detail);
            Assert.Equal("Tunnels of Blood", block.ReleaseTitle);
            Assert.Equal(download.Id, block.DownloadId);
        }

        [Fact]
        public async Task TheStoredReleaseIsMadeDueAgain_SoTheBookIsLookedForAfresh()
        {
            // The stored answer is the release that was just refused. Left dated as fresh,
            // it is what the queue would offer the book next.
            var download = await ADownloadForAsync("B00TESTDUE");
            var store = _provider.GetRequiredService<ISuggestionReleaseRepository>();
            await store.SaveAsync(new SuggestionRelease
            {
                Asin = "B00TESTDUE",
                Status = SuggestionReleaseStatus.Found,
                Preparation = ReleasePreparationState.Ready,
                CheckedAt = DateTime.UtcNow,
            });

            await ReleaseBlockRecorder.BlockAsync(
                _provider, download, DownloadFailureReason.ImportRefused, "refused", NullLogger.Instance, CancellationToken.None);

            var stored = await store.GetAsync("B00TESTDUE");
            Assert.Equal(DateTime.MinValue, stored!.CheckedAt);
        }

        [Fact]
        public async Task ADownloadThatBelongsToNoBookBlocksNothing()
        {
            var download = await _downloadRepository.AddAsync(new DownloadBuilder()
                .WithTitle("Nobody's")
                .WithCompletedStatus(at: DateTime.UtcNow)
                .Build());
            Assert.Null(download.AudiobookId);

            await ReleaseBlockRecorder.BlockAsync(
                _provider, download, DownloadFailureReason.ImportRefused, "refused", NullLogger.Instance, CancellationToken.None);

            Assert.Empty(await _provider.GetRequiredService<IReleaseBlocklistRepository>().GetRecentAsync(10));
        }
    }
}
