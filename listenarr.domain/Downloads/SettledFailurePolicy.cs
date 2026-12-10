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

namespace Listenarr.Domain.Downloads
{
    /// <summary>Where a failed download stands once the failure itself has been dealt with.</summary>
    public enum SettledFailure
    {
        /// <summary>Not a finished failure at all: still downloading, importing or imported.</summary>
        NotAFailure,

        /// <summary>Another source is still to be looked for; the row is the note that says so.</summary>
        AwaitingFollowUp,

        /// <summary>Somebody grabbed this by hand, or only a person can fix it. It stays until they clear it.</summary>
        KeptForAPerson,

        /// <summary>Nothing is left to try and nobody is waiting on it: it comes out of Activity.</summary>
        Retired
    }

    /// <summary>
    /// What becomes of a download that has failed for good.
    ///
    /// <para>
    /// Activity is for work in hand. A failure is work in hand for as long as something is
    /// still to be done about it - another source looked for, or a person to look at it -
    /// and after that it is history, which has its own page. On 2026-12-10 the page held
    /// 195 failed downloads and 195 refused imports, all but forty of them grabs no person
    /// had made, most of them days old with nothing left that anything would ever do.
    /// </para>
    /// <para>
    /// So a failure gets its follow-up - the release is set aside and another is looked
    /// for - and then an automatic grab is taken off the page. Two kinds stay. A grab
    /// somebody made by hand, because they are tracking that book and the row is how they
    /// hear about it; and a failure of this machine's own - no disk space, a move that
    /// could not be made - because the next release would stop in the same place and only
    /// a person can clear it. A row from before provenance was recorded reads as made by
    /// hand, which is the safe way to be wrong.
    /// </para>
    /// </summary>
    public static class SettledFailurePolicy
    {
        /// <summary>The metadata key that says a follow-up is still owed for this failure.</summary>
        public const string FollowUpKey = "FailureFollowUp";

        /// <summary>The follow-up: look for another release of the book.</summary>
        public const string LookForAnotherSource = "search";

        /// <param name="download">The download.</param>
        /// <param name="automatic">Whether a timer made the grab rather than a person.</param>
        public static SettledFailure Judge(Download download, bool automatic)
        {
            ArgumentNullException.ThrowIfNull(download);
            if (download.Status is not (DownloadStatus.Failed or DownloadStatus.ImportBlocked))
            {
                return SettledFailure.NotAFailure;
            }

            if (string.Equals(download.GetMetadataString(FollowUpKey), LookForAnotherSource, StringComparison.Ordinal))
            {
                return SettledFailure.AwaitingFollowUp;
            }

            if (!automatic)
            {
                return SettledFailure.KeptForAPerson;
            }

            // The machine's own failure: nothing about another release would help.
            if (download.Status == DownloadStatus.Failed
                && download.FailureReason is { } reason
                && !DownloadFailurePolicy.For(reason).SearchAgain)
            {
                return SettledFailure.KeptForAPerson;
            }

            return SettledFailure.Retired;
        }

        /// <summary>
        /// Whether an import that was refused should send the book looking for another
        /// release. Every refusal does but one: files that are more than one book are a
        /// pack, the book asked for is in it, and it is taken apart in Found on disk -
        /// fetching the book again would only bring a second copy of what is already here.
        /// </summary>
        public static bool WantsAnotherSource(string? refusal) =>
            refusal == null || !refusal.Contains("Overrun:", StringComparison.Ordinal);
    }
}
