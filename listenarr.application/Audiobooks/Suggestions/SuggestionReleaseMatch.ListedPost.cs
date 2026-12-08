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

namespace Listenarr.Application.Audiobooks.Suggestions
{
    public static partial class SuggestionReleaseMatch
    {
        /// <summary>
        /// Whether a post, by what it says of itself, is some other book than this one.
        ///
        /// <para>
        /// This is not "is the post this book" asked the other way round. That question
        /// is for a search hit, which could be anything, and it wants proof. This one is
        /// for a post already tied to the book - the book was listed from it - and it
        /// may only object on evidence: a title that is a different title, an author
        /// with no name in common, or a series-named post whose number is another
        /// volume's. Anything the post leaves unsaid contradicts nothing.
        /// </para>
        ///
        /// <para>
        /// What does not count as a different title, each from a post that was wrongly
        /// turned away on 2026-12-08: the catalogue's subtitle ("Veho: A Backstory" for
        /// "Veho"), its series in brackets ("Buff of Madness (Warp World Book 1)"), and
        /// an omnibus the catalogue numbers as a range ("Books 1-3") where the post gives
        /// one number. Nor is a first author the post does not name a different author
        /// ("MC Gallup, Plum Parrot" posted as Plum Parrot), nor a surname spelt
        /// differently ("Annie Harnett"): one word of any name in common is agreement.
        /// </para>
        /// </summary>
        public static bool PostNamesAnotherBook(
            string? postTitle,
            string? postAuthor,
            string? postSeries,
            string? postSeriesPosition,
            string? bookTitle,
            IReadOnlyList<string>? authors,
            string? bookSeriesNumber = null)
        {
            // A bracket is an aside - the series, a role, a co-writer - and never the title.
            var postBare = RoleInBrackets().Replace(postTitle ?? string.Empty, " ").Trim();
            var bookBare = RoleInBrackets().Replace(bookTitle ?? string.Empty, " ").Trim();
            if (Normalize(postBare).Length == 0 || Normalize(bookBare).Length == 0)
            {
                return false;
            }

            // The same title, the same title with one side's subtitle left off, or the
            // catalogue's branding of it ("Tom Clancy Red Winter" for "Red Winter").
            // Where both carry a subtitle the subtitles are the titles: "Star Wars:
            // Thrawn" and "Star Wars: Kenobi" share everything before the colon.
            var sameTitle = Normalize(postBare) == Normalize(bookBare)
                || ((!HasSubtitle(postBare) || !HasSubtitle(bookBare))
                    && Normalize(MainTitle(postBare)) == Normalize(MainTitle(bookBare)))
                || AbookPostMatchesAllowingBranding(
                    null, postTitle, postAuthor, postSeries, postSeriesPosition, null, bookTitle, authors, bookSeriesNumber);
            if (!sameTitle)
            {
                return true;
            }

            // A co-writer is as often in a bracket in the title as in the author field.
            var named = NameWords(postAuthor + " " + string.Join(' ', RoleInBrackets()
                .Matches(postTitle ?? string.Empty).Select(match => match.Value)));
            var known = NameWords(string.Join(' ', authors ?? []));
            if (named.Count > 0 && known.Count > 0 && !named.Overlaps(known))
            {
                return true;
            }

            // A title that is only its series' name says which series and not which
            // book, so there the number has to.
            return Normalize(postTitle) == Normalize(postSeries)
                && Volumes(postSeriesPosition) is { } posted
                && Volumes(bookSeriesNumber) is { } catalogued
                && (posted.Last < catalogued.First || catalogued.Last < posted.First);
        }

        /// <summary>The words of a name long enough to be one: not an initial, not "MC".</summary>
        private static HashSet<string> NameWords(string? names) =>
            [.. Words(names).Where(word => word.Length >= 3)];

        /// <summary>The volumes a position covers: "04" is four, "1-3" is one to three.</summary>
        private static (decimal First, decimal Last)? Volumes(string? position)
        {
            var numbers = PositionNumber().Matches(position ?? string.Empty)
                .Select(match => decimal.TryParse(
                    match.Value,
                    System.Globalization.NumberStyles.Number,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var number) ? number : (decimal?)null)
                .Where(number => number is not null)
                .Select(number => number!.Value)
                .ToList();
            return numbers.Count == 0 ? null : (numbers.Min(), numbers.Max());
        }
    }
}
