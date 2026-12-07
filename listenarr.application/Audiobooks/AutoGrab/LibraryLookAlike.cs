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

using System.Globalization;
using Listenarr.Application.Audiobooks.Suggestions;
using Listenarr.Domain.Audiobooks.Catalog;

namespace Listenarr.Application.Audiobooks.AutoGrab
{
    /// <summary>
    /// Whether a book a list offers is one the library already has a record for under
    /// another identifier.
    ///
    /// <para>
    /// The library add knows an edition by its ASIN or ISBN and nothing else, which is
    /// right for a person adding a second edition on purpose and wrong for a list:
    /// Audible issues one book a different ASIN per region and per re-release, so a
    /// followed series offered "King of Ashes" as B0799P1PDL to a library that had
    /// wanted it as B079T7V4BT for a month. Measured 2026-12-06, seven of thirty-three
    /// books about to be grabbed were that - and each would have been added as a second
    /// record, five of them to fetch the very release that had already failed for the
    /// first, because the blocklist is kept per record.
    /// </para>
    ///
    /// <para>
    /// The same title is not the same book, so three things have to agree or be silent.
    /// An author in common, because "Invasion" is two books. Narrators, where both
    /// records name some: a different reader is a different recording. And the place in
    /// a series, where both give a number - which is what tells the Animus "Invasion",
    /// book ten, from the Ascension Myth one, book eleven, when they share an author.
    /// Missing data is never a difference: the library's own records are often the
    /// barest, and a rule that needed them complete would match nothing.
    /// </para>
    /// </summary>
    public static class LibraryLookAlike
    {
        private static readonly string[] BetweenNames = [",", "&", " and ", ";"];

        /// <summary>
        /// The opening of a title that a record of the same book must share: everything
        /// before the subtitle. Narrow enough to ask the database for a handful of rows
        /// rather than the library.
        /// </summary>
        public static string TitleStart(string? title) =>
            (title ?? string.Empty).Split([':', '–', '—'], 2)[0].Trim();

        public static bool IsSameBook(Audiobook held, AudibleBookMetadata offered)
        {
            ArgumentNullException.ThrowIfNull(held);
            ArgumentNullException.ThrowIfNull(offered);

            var title = StoryIdentity.TitleKey(offered.Title);
            if (title.Length == 0 || !string.Equals(title, StoryIdentity.TitleKey(held.Title), StringComparison.Ordinal))
            {
                return false;
            }

            if (!People(held.Authors).Overlaps(People(offered.Authors)))
            {
                return false;
            }

            var heldNarrators = People(held.Narrators);
            var offeredNarrators = People(offered.Narrators);
            if (heldNarrators.Count > 0 && offeredNarrators.Count > 0 && !heldNarrators.Overlaps(offeredNarrators))
            {
                return false;
            }

            return Place(held.SeriesNumber) is not { } heldPlace
                || Place(offered.SeriesNumber) is not { } offeredPlace
                || heldPlace == offeredPlace;
        }

        /// <summary>
        /// The people credited, each as a comparable name. One field can hold several -
        /// a record made from a file's tags credits "Joshua Anderle, Michael T Anderle"
        /// as a single author - and a role tacked on after a dash is not part of the name.
        /// </summary>
        private static HashSet<string> People(IEnumerable<string>? credits)
        {
            var people = new HashSet<string>(StringComparer.Ordinal);
            foreach (var credit in credits ?? [])
            {
                foreach (var name in (credit ?? string.Empty).Split(BetweenNames, StringSplitOptions.RemoveEmptyEntries))
                {
                    var key = SuggestionNames.AuthorMatchKey(name.Split([" - ", " – ", " — "], 2, StringSplitOptions.None)[0]);
                    if (key.Length > 0)
                    {
                        people.Add(key);
                    }
                }
            }

            return people;
        }

        private static decimal? Place(string? seriesNumber) =>
            decimal.TryParse(seriesNumber?.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var place)
                ? place
                : null;
    }
}
