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

using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.Downloads.Import
{
    /// <summary>What one pass over the finished failures did.</summary>
    public sealed record SettledFailureSummary(int FollowedUp, int Retired, int Kept);

    /// <summary>
    /// Sees every finished failure through: the follow-up it is owed, and then off the
    /// Activity page if nobody is waiting on it.
    ///
    /// <para>
    /// A download the client lost already had its follow-up - the monitor sets the release
    /// aside and searches again on the spot. An import that was refused had none: the
    /// release was blocked and the row left to say why, for ever, and by 2026-12-10 there
    /// were 195 of them. So a refusal now leaves a note on its row that another source is
    /// owed, and this is what pays it - a couple a pass, away from the import lane, under
    /// the same switch and the same daily allowance as any other search after a failure.
    /// </para>
    /// <para>
    /// What is left after that is decided by <see cref="SettledFailurePolicy"/>. Removing
    /// a row removes nothing else: the reason is in the history, the release is on the
    /// blocklist, and whatever the client left in the download folder stays there - where,
    /// no longer owned by a download, it turns up in Found on disk to be looked at.
    /// </para>
    /// </summary>
    public sealed class SettledFailureSweeper(
        IDownloadRepository downloads,
        IAudiobookRepository audiobooks,
        IConfigurationService configuration,
        IDownloadService downloadService,
        IHistoryRepository history,
        Func<Audiobook, CancellationToken, Task> recordUnobtainable,
        ILogger logger)
    {
        /// <summary>
        /// Searches made in one pass. A pass runs every five minutes, so this is two dozen
        /// an hour at most, behind whatever the search itself is rationed by.
        /// </summary>
        public const int MaxFollowUpsPerPass = 2;

        public async Task<SettledFailureSummary> SweepAsync(CancellationToken cancellationToken)
        {
            var rows = await downloads.GetSettledFailuresAsync(cancellationToken);
            var followedUp = 0;
            var retired = 0;
            var kept = 0;
            foreach (var row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var automatic = row.GetMetadataBool(DownloadMetadataKeys.AutomaticGrab);
                    var standing = SettledFailurePolicy.Judge(row, automatic);
                    if (standing == SettledFailure.AwaitingFollowUp)
                    {
                        if (followedUp >= MaxFollowUpsPerPass)
                        {
                            continue;
                        }

                        followedUp++;
                        await FollowUpAsync(row, cancellationToken);

                        // Paid, whatever came of it. The row is read again because a
                        // replacement that was grabbed has already cleared it away.
                        var current = await downloads.GetByIdAsync(row.Id);
                        if (current == null)
                        {
                            continue;
                        }

                        current.Metadata.Remove(SettledFailurePolicy.FollowUpKey);
                        await downloads.UpdateAsync(current);
                        standing = SettledFailurePolicy.Judge(current, automatic);
                    }

                    if (standing == SettledFailure.Retired)
                    {
                        await downloads.RemoveAsync(row.Id);
                        retired++;
                    }
                    else if (standing == SettledFailure.KeptForAPerson)
                    {
                        kept++;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException && ex is not OutOfMemoryException && ex is not StackOverflowException)
                {
                    // One row that cannot be dealt with must not strand the rest.
                    logger.LogWarning(ex, "Could not see the failure of download {DownloadId} through", row.Id);
                }
            }

            if (followedUp > 0 || retired > 0)
            {
                logger.LogInformation(
                    "Finished failures: looked for another source for {FollowedUp}, took {Retired} automatic grab(s) with nothing left to try off Activity, left {Kept} for a person",
                    followedUp,
                    retired,
                    kept);
            }

            return new SettledFailureSummary(followedUp, retired, kept);
        }

        /// <summary>
        /// Looks for another release of the book a refused import was for - if searching
        /// after a failure is switched on, the book is still wanted, and it has not
        /// already lost its allowance for the day.
        /// </summary>
        private async Task FollowUpAsync(Download row, CancellationToken cancellationToken)
        {
            var settings = await configuration.GetApplicationSettingsAsync();
            if (!settings.FailedDownloadHandlingEnabled || !settings.FailedDownloadAutoSearch || row.AudiobookId is not { } audiobookId)
            {
                return;
            }

            var audiobook = await audiobooks.GetByIdAsync(audiobookId);
            if (audiobook == null || !audiobook.Monitored || (audiobook.Files?.Count ?? 0) > 0)
            {
                return;
            }

            if (await FailureAllowance.ExhaustedAsync(history, audiobookId, DateTime.UtcNow, cancellationToken))
            {
                logger.LogInformation(
                    "Not looking for another source for '{Title}': {Limit} grabs have already been lost for it today",
                    LogRedaction.SanitizeText(audiobook.Title),
                    DownloadFailurePolicy.MaxAutomaticAttemptsPerDay);
                return;
            }

            var replacement = await downloadService.SearchAndDownloadAsync(audiobookId);
            if (replacement.NothingObtainable)
            {
                await recordUnobtainable(audiobook, cancellationToken);
            }

            logger.LogInformation(
                "Looked for another source for '{Title}' after its import was refused: {Outcome}",
                LogRedaction.SanitizeText(audiobook.Title),
                replacement.Success ? "another release was sent" : replacement.NothingObtainable ? "nothing else is on offer" : "nothing could be sent");
        }
    }
}
