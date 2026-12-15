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

namespace Listenarr.Domain.Configuration
{
    /// <summary>The Found on disk settings.</summary>
    public partial class ApplicationSettings
    {
        // Folders scanned for complete books that are not in the library: a pack that
        // arrived with more than was asked for, a manual download, an import that was
        // left behind. Empty means every enabled download client's completed path,
        // translated through its remote path mappings.
        public List<string> FoundBooksWatchFolders { get; set; } = new();

        // How often the watch folders are scanned. Zero turns the periodic scan off;
        // the Found tab's own scan button still works.
        public int FoundBooksScanIntervalMinutes { get; set; } = 60;

        // Whether a found book is imported without asking once it is complete, not
        // already held, and every check named below agrees with its match.
        public bool FoundBooksAutoAdd { get; set; } = false;

        // Which of a found book's checks must agree before it is imported without
        // asking: any of names, length, heard, narrator, comma-separated. All four to
        // start with. Length stays in until the matcher finds the edition the files are,
        // rather than one that merely shares the title - a length gap today means another
        // edition as often as a missing part.
        public string FoundBooksAutoAddChecks { get; set; } = FoundBookAutoImportGate.AllChecks;

        // Which rule decides: every check named above, or the length plus any two others
        // with nothing disagreeing (FoundBookAutoImportGate).
        public string FoundBooksAutoAddRule { get; set; } = FoundBookAutoImportGate.EveryNamedCheck;
    }
}
