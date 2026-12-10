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

using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Domain.Downloads
{
    /// <summary>
    /// What becomes of a download that has failed for good: a follow-up while one is owed,
    /// then off the Activity page unless a person is waiting on it.
    /// </summary>
    [Trait("Name", "SettledFailurePolicyTests")]
    [Trait("Category", "Domain")]
    public sealed class SettledFailurePolicyTests : BaseTests
    {
        private static Download Row(DownloadStatus status, DownloadFailureReason? reason = null, bool followUp = false)
        {
            var download = new Download { Id = "d", Status = status, FailureReason = reason };
            if (followUp)
            {
                download.SetMetadata(SettledFailurePolicy.FollowUpKey, SettledFailurePolicy.LookForAnotherSource);
            }

            return download;
        }

        [Theory]
        [InlineData(DownloadStatus.Failed)]
        [InlineData(DownloadStatus.ImportBlocked)]
        public void AnAutomaticGrabWithNothingLeftToTry_ComesOffActivity(DownloadStatus status) =>
            Assert.Equal(SettledFailure.Retired, SettledFailurePolicy.Judge(Row(status, DownloadFailureReason.Health), automatic: true));

        [Theory]
        [InlineData(DownloadStatus.Failed)]
        [InlineData(DownloadStatus.ImportBlocked)]
        public void AGrabSomebodyMadeByHand_StaysUntilTheyClearIt(DownloadStatus status) =>
            Assert.Equal(SettledFailure.KeptForAPerson, SettledFailurePolicy.Judge(Row(status, DownloadFailureReason.Health), automatic: false));

        [Theory]
        // The machine's own failures: another release would stop in the same place.
        [InlineData(DownloadFailureReason.DiskSpace)]
        [InlineData(DownloadFailureReason.PostProcessing)]
        public void AFailureOnlyAPersonCanFix_Stays_EvenForAnAutomaticGrab(DownloadFailureReason reason) =>
            Assert.Equal(SettledFailure.KeptForAPerson, SettledFailurePolicy.Judge(Row(DownloadStatus.Failed, reason), automatic: true));

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void WhileAnotherSourceIsOwed_TheRowIsTheNoteThatSaysSo(bool automatic) =>
            Assert.Equal(SettledFailure.AwaitingFollowUp, SettledFailurePolicy.Judge(Row(DownloadStatus.ImportBlocked, followUp: true), automatic));

        [Theory]
        [InlineData(DownloadStatus.Downloading)]
        [InlineData(DownloadStatus.Completed)]
        [InlineData(DownloadStatus.ImportPending)]
        [InlineData(DownloadStatus.Moved)]
        public void WorkStillInHand_OrDone_IsNotAFailure(DownloadStatus status) =>
            Assert.Equal(SettledFailure.NotAFailure, SettledFailurePolicy.Judge(Row(status), automatic: true));

        [Theory]
        // The refusals this library's imports actually gave on 2026-12-10.
        [InlineData("Unable to import 12 of 12 file(s): Incomplete: 4h 02m of the declared 9h 30m. Left in the download directory for a manual import.", true)]
        [InlineData("Unable to import 3 of 3 file(s): Corrupt: 1 file unreadable: 02.mp3 Left in the download directory for a manual import.", true)]
        [InlineData("No importable files found (max retries (3) exceeded)", true)]
        [InlineData(null, true)]
        // A pack holds the book asked for and more; it is taken apart in Found on disk.
        [InlineData("Unable to import 141 of 141 file(s): Overrun: 412h 10m against a declared 9h 30m — 43x, so these files are more than one book. Left in the download directory for a manual import.", false)]
        public void ARefusedImportSendsTheBookLookingAgain_UnlessWhatArrivedIsAPack(string? refusal, bool expected) =>
            Assert.Equal(expected, SettledFailurePolicy.WantsAnotherSource(refusal));
    }
}
