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

namespace Listenarr.Application.Audiobooks.AutoGrab
{
    /// <summary>
    /// What auto-grab does about a book the library already has a record for under
    /// another identifier. Beside the service rather than in it for the room.
    /// </summary>
    public sealed partial class AutoGrabService
    {
        /// <summary>
        /// The library's record of the book a list is offering, where it has one the
        /// add would not recognise. A record sharing the offered ASIN is left to the
        /// add, which has its own answer for those: one ASIN can stand for a whole
        /// collection of separate stories.
        ///
        /// A record holding the audio is preferred over an empty one, because that
        /// answers the larger question - there is nothing to fetch at all.
        /// </summary>
        private async Task<Audiobook?> FindLookAlikeAsync(
            AudibleBookMetadata offered, CancellationToken cancellationToken)
        {
            var start = LibraryLookAlike.TitleStart(offered.Title);
            if (start.Length == 0)
            {
                return null;
            }

            Audiobook? empty = null;
            foreach (var namesake in await audiobooks.GetByTitleStartAsync(start, cancellationToken) ?? [])
            {
                if (SharesAsin(namesake, offered) || !LibraryLookAlike.IsSameBook(namesake, offered))
                {
                    continue;
                }

                var record = await audiobooks.GetByIdAsync(namesake.Id) ?? namesake;
                if (HoldsAudio(record))
                {
                    return record;
                }

                empty ??= record;
            }

            return empty;
        }

        private static bool SharesAsin(Audiobook held, AudibleBookMetadata offered) =>
            !string.IsNullOrWhiteSpace(offered.Asin)
            && string.Equals(held.Asin?.Trim(), offered.Asin.Trim(), StringComparison.OrdinalIgnoreCase);

        private static bool HoldsAudio(Audiobook record) =>
            record.Files is { Count: > 0 } || !string.IsNullOrWhiteSpace(record.FilePath);

        /// <summary>
        /// Ends the offer without making a second record.
        ///
        /// <para>
        /// An empty record is given what was found, through the same door as any wanted
        /// book - so its own blocklist decides, and a release that already failed for it
        /// is not fetched again under a new name. Either way the offer is then retired:
        /// left ready it would come round on every pass, as a book already in the
        /// library did before it was settled the same way.
        /// </para>
        /// </summary>
        private async Task SettleLookAlikeAsync(
            AutoGrabCandidate candidate, Audiobook record, CancellationToken cancellationToken)
        {
            var owned = HoldsAudio(record);
            if (!owned)
            {
                await backfill.SendForAsync(record.Id, cancellationToken, releaseKey: candidate.Asin);
            }

            logger.LogInformation(
                "Not adding '{Title}' ({Key}): the library already has it as record {AudiobookId} under another identifier ({State}).",
                candidate.Title,
                candidate.Asin,
                record.Id,
                owned ? "holding its audio" : "still wanted");

            var release = await releases.GetAsync(candidate.Asin, cancellationToken);
            if (release is null || release.Preparation == ReleasePreparationState.Unresolvable)
            {
                return;
            }

            release.Preparation = ReleasePreparationState.Unresolvable;
            release.PreparationDetail = owned
                ? $"The library already holds this book, as record {record.Id} under another edition's identifier, so there is nothing to fetch."
                : $"The library already has a record for this book ({record.Id}) under another edition's identifier. "
                  + "What was found was offered to that record; a second record is not made.";
            await releases.SaveAsync(release, cancellationToken);
        }
    }
}
