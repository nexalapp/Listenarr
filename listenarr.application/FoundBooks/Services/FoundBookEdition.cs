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
using Listenarr.Domain.FoundBooks;

namespace Listenarr.Application.FoundBooks.Services
{
    /// <summary>
    /// Files that are a recording of the matched book, and not the recording the
    /// catalogue lists.
    ///
    /// <para>
    /// A catalogue keeps the editions on sale. The Nigel Planer readings of Discworld
    /// were withdrawn when the full-cast ones replaced them, so "Reaper Man" on disk -
    /// eight hours twenty-two, and the recording says "read by Nigel Planer" - can only
    /// be matched to the 2022 edition read by Bill Nighy and others, in any region. The
    /// book is right and the recording is another one. Imported as matched, the record
    /// said Bill Nighy read it, the folder was named for him, and the audit that
    /// followed reported the narrator as wrong.
    /// </para>
    /// <para>
    /// So the catalogue supplies what belongs to the book - title, author, series,
    /// description, cover - and the files supply what belongs to the recording: who
    /// reads it, which was heard, and how long it runs, which was measured. Only when
    /// the narrator heard is somebody else: a different length under the same reader is
    /// as likely a book with parts missing, and the record's runtime is what would say so.
    /// </para>
    /// </summary>
    public static class FoundBookEdition
    {
        /// <summary>
        /// Make the edition's record describe these files where they are another
        /// recording. Returns whether they are; a catalogue entry naming no narrator at
        /// all is simply given the one heard, which is not that.
        /// </summary>
        public static bool DescribeTheFiles(FoundBook row, AudibleBookMetadata metadata)
        {
            ArgumentNullException.ThrowIfNull(row);
            ArgumentNullException.ThrowIfNull(metadata);

            var heard = FoundBookCatalogueMatcher.HeardNames(row.HeardNarrator);
            if (heard.Count == 0)
            {
                return false;
            }

            var sameReader = FoundBookCatalogueMatcher.ReadByTheNarratorHeard(metadata.Narrators, row.HeardNarrator);
            if (sameReader == true)
            {
                return false;
            }

            metadata.Narrators = heard;
            if (sameReader == null)
            {
                return false;
            }

            if (row.TotalDurationSeconds > 0)
            {
                metadata.Runtime = (int)Math.Round(row.TotalDurationSeconds / 60.0);
            }

            return true;
        }
    }
}
