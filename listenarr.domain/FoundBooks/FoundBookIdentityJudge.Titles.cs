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
using System.Text.RegularExpressions;
using Listenarr.Domain.Audiobooks.Audit;

namespace Listenarr.Domain.FoundBooks
{
    /// <summary>
    /// How a claimed title is put into the shape it is compared in. Tags, catalogues and
    /// narrators each write the same title differently, and none of the differences is
    /// the title.
    /// </summary>
    public static partial class FoundBookIdentityJudge
    {
        /// <summary>
        /// The names a claimed title goes by: the whole of it first, then the part in front
        /// of its own subtitle, then the part after a prefix and a colon.
        /// </summary>
        internal static IReadOnlyList<string> TitleNames(FoundBookClaim claim)
        {
            var whole = ComparableTitle(claim.Title, claim.Authors);
            var names = new List<string> { whole };
            var cut = whole.IndexOfAny([':', '(']);
            var dash = whole.IndexOf(" - ", StringComparison.Ordinal);
            if (dash > 0 && (cut < 0 || dash < cut))
            {
                cut = dash;
            }

            // Not when what is being dropped says the entry is several books: "Astral
            // Odyssey: The Complete Omnibus" does not go by the name of its first volume,
            // and a file of that volume announcing itself is not the omnibus confirmed.
            if (cut > 0 && !SaysSeveralBooks().IsMatch(whole[cut..]))
            {
                names.Add(whole[..cut]);
            }

            var colon = whole.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0 && colon < whole.Length - 1)
            {
                names.Add(whole[(colon + 1)..]);
            }

            return names.Where(name => AudioIdentityMatcher.Tokens(name).Length > 0).ToList();
        }

        [GeneratedRegex(@"\b(?:omnibus|collection|collected|complete|box\s*set|boxed|trilogy|duology|anthology|books?\s+\d+\s*(?:[-–&]|to|and)\s*\d+|volumes?\s+\d+\s*(?:[-–&]|to|and)\s*\d+)\b", RegexOptions.IgnoreCase)]
        private static partial Regex SaysSeveralBooks();

        /// <summary>
        /// Whether the files go by the claimed title: the two as they stand, either holding
        /// every word of the other, or - once a shelf label is off the one and a subtitle
        /// off the other - the same words exactly. "Jack Reacher 16.5 - Deep Down" and
        /// "Deep Down (A Jack Reacher short story)" are one title and share neither end.
        /// </summary>
        internal static bool GoesBy(string? filed, string? filedAuthor, FoundBookClaim claim)
        {
            var whole = ComparableTitle(filed, []);
            var claimed = TitleNames(claim);
            if (claimed.Count == 0 || whole.Length == 0)
            {
                return false;
            }

            if (AudioIdentityMatcher.SameTitle(claimed[0], whole, WholeTitle) || AudioIdentityMatcher.SameTitle(whole, claimed[0], WholeTitle))
            {
                return true;
            }

            var tidy = FoundBookSearchTerms.Tidy(filed);
            var filedNames = new[] { whole, ComparableTitle(FoundBookSearchTerms.WithoutLabel(tidy, filedAuthor), []), ComparableTitle(FoundBookSearchTerms.MainTitle(tidy), []) }
                .Where(name => name.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase);
            return filedNames.Any(name => claimed.Any(other => SameWords(name, other)));
        }

        /// <summary>The same words, neither with any the other lacks.</summary>
        private static bool SameWords(string one, string other) =>
            AudioIdentityMatcher.SameTitle(one, other, WholeTitle) && AudioIdentityMatcher.SameTitle(other, one, WholeTitle);

        /// <summary>
        /// A title with what is not the title taken off before it is compared: the
        /// narrators this library's own naming writes in braces, a ripper's bracketed
        /// notes, the author's name a catalogue puts in front ("Terry Pratchett: BBC
        /// Radio Drama Collection"), and the nought in "Gate Lord 03".
        /// </summary>
        internal static string ComparableTitle(string? title, IReadOnlyList<string> authors)
        {
            var text = BracedOrBracketed().Replace(title ?? string.Empty, " ");
            foreach (var author in authors.Where(name => !string.IsNullOrWhiteSpace(name)))
            {
                var trimmed = text.TrimStart();
                if (trimmed.StartsWith(author, StringComparison.OrdinalIgnoreCase)
                    && trimmed.Length > author.Length
                    && trimmed[author.Length..].TrimStart() is { Length: > 1 } rest
                    && rest[0] is ':' or '-' or '–')
                {
                    text = rest[1..];
                    break;
                }
            }

            text = EditionNote().Replace(text, " ");
            return PaddedNumber().Replace(text, "$1").Trim();
        }

        [GeneratedRegex(@"\{[^}]*\}|\[[^\]]*\]")]
        private static partial Regex BracedOrBracketed();

        // "(2nd Edition)", "(Unabridged)", "(Dramatized Adaptation)"
        [GeneratedRegex(
            @"\((?:[^)]*\b(?:edition|unabridged|abridged|adaptation|dramati[sz]ed|remastered|anniversary|version)\b[^)]*)\)",
            RegexOptions.IgnoreCase)]
        private static partial Regex EditionNote();

        [GeneratedRegex(@"\b0+(\d)")]
        private static partial Regex PaddedNumber();
    }
}
