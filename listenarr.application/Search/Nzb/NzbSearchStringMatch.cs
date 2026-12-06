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

namespace Listenarr.Application.Search.Nzb
{
    /// <summary>
    /// Decides whether an index hit is the release a search string names.
    ///
    /// A posted search string is an identifier, not a query: "abook.link - fm8lssqHWLW7Bownef"
    /// names one upload. Indexes treat it as words, though, and answer with whatever
    /// shares the common ones - every recent "abook.link - …" upload - newest first.
    /// Taking the top hit downloaded someone else's book, whose archives the post's
    /// password then could not open. So a hit is only accepted when the distinguishing
    /// code is in its subject.
    ///
    /// The code is all that can be required. A search string names where the post was
    /// found as well as what it is - "abook.link - zMswqAtzJMwDHhpiScwGt" - and a Usenet
    /// subject carries only the upload: "zMswqAtzJMwDHhpiScwGt [01/10]". Requiring every
    /// word meant requiring "abook" and "link" of a subject that can never hold them, so
    /// every correct hit was discarded after the token had been spent. Measured on 32
    /// releases this installation had written off, 18 were on NZBKing, none of their
    /// subjects held either word, and the rule accepted none of them.
    /// </summary>
    public static partial class NzbSearchStringMatch
    {
        [GeneratedRegex(@"[^\p{L}\p{N}]+")]
        private static partial Regex Separators();

        // A hostname prefix, e.g. "abook.link - CODE" or the glued "abook.ws-CODE".
        [GeneratedRegex(@"^\s*[\p{L}\p{N}][\p{L}\p{N}.-]*\.[\p{L}]{2,}\s*-\s*")]
        private static partial Regex SitePrefix();

        // The same markers without a domain. Measured on this library: "abook - CODE" and
        // "PW - CODE" (a password warning, not part of the name). Enumerated rather than
        // generalised to "anything before a dash", which would eat the first words of a
        // title - "Harry Potter 01 - Philosopher's Stone" names a book, not a source.
        [GeneratedRegex(@"^\s*(?:abook|pw)\s*-\s*", RegexOptions.IgnoreCase)]
        private static partial Regex BareSourcePrefix();

        [GeneratedRegex(@"\s")]
        private static partial Regex AnyWhitespace();

        [GeneratedRegex(@"[\p{L}\p{N}]+")]
        private static partial Regex WordRuns();

        /// <summary>
        /// The part of a search string that names the upload, with any leading site prefix
        /// removed: "abook.link - CODE" gives "CODE".
        ///
        /// <para>
        /// Only a leading hostname followed by a dash is taken off, so an identifier that
        /// is merely hyphenated - "ERB-TN19-TRZQST", whose subject really is
        /// "ERB-TN19-TRZQST.part02.rar" - is left whole and still has to appear in full.
        /// </para>
        /// </summary>
        public static string Identifier(string? searchString)
        {
            if (string.IsNullOrWhiteSpace(searchString))
            {
                return string.Empty;
            }

            var stripped = SitePrefix().Replace(searchString, string.Empty);
            stripped = BareSourcePrefix().Replace(stripped, string.Empty);
            return stripped.Length > 0 ? stripped : searchString;
        }

        /// <summary>
        /// True when every word of the search string's identifier appears as a word of
        /// <paramref name="subject"/>, ignoring case and punctuation. The site prefix is
        /// not required, because a Usenet subject never carries it.
        /// </summary>
        public static bool Matches(string? searchString, string? subject)
        {
            var identifier = Identifier(searchString);
            var wanted = Words(identifier);
            if (wanted.Count == 0)
            {
                return false;
            }

            var present = Words(subject);

            // Anything with a space in it is words of a name, and all of them are still
            // required: "Invasion" alone would otherwise accept any release sharing the
            // word.
            if (AnyWhitespace().IsMatch(identifier))
            {
                return wanted.All(present.Contains);
            }

            // Written out whole, in order, it is this release and nothing more need be asked.
            if (CarriesWhole(identifier, subject))
            {
                return true;
            }

            // A hyphenated code is one name, and the poster decides how much of it to put
            // in the subject: RH-RH10-SNDSLP was posted as "SNDSLP.par2 [01/14]", while
            // ERB-TN19-TRZQST was posted whole. Requiring every segment threw the first
            // kind away, so the distinguishing segment - the one the index was asked for -
            // is what must be there.
            var distinguishing = Longest(identifier);
            if (!present.Contains(distinguishing))
            {
                return false;
            }

            // A subject laid out like the code, with something else where the rest of it
            // goes, is another book of the same upload. A series is posted under one code
            // and a number - "kQzRt7mnBxcv_02" - and its subjects are "kQzRt7mnBxcv_01.7z",
            // "kQzRt7mnBxcv_02.7z" and so on: every one carries the distinguishing segment.
            // Measured on Miss Fortune, 2026-12-06: thirteen subjects passed for each of
            // twelve posts, the largest was taken every time, and one NZB went to NZBGet
            // under twenty titles. In November the same thing put book two of Animus and
            // book four of Hybrid Helix in the library as book one of each.
            if (IsSibling(identifier, distinguishing, subject))
            {
                return false;
            }

            // And where the subject carries any *other* segment of the code, it is written
            // in the same scheme, and then a segment that disagrees is a different book:
            // ERB-TN18-TRZQST must not be accepted by book nineteen's subject, which it
            // would be on the shared TRZQST alone. So the whole code is required again.
            var others = wanted.Where(word => !word.Equals(distinguishing, StringComparison.OrdinalIgnoreCase));
            return !others.Any(present.Contains) || wanted.All(present.Contains);
        }

        /// <summary>
        /// True when the identifier's words stand in the subject one after another, in
        /// order, with only punctuation between them. Stricter than finding each word
        /// somewhere: a part counter - "[02/13]" - holds numbers of its own, and book
        /// three's second file would otherwise pass for book two.
        /// </summary>
        internal static bool CarriesWhole(string identifier, string? subject)
        {
            var words = Separators().Split(identifier).Where(word => word.Length > 0).ToList();
            return words.Count > 0
                && !string.IsNullOrEmpty(subject)
                && Regex.IsMatch(
                    subject,
                    Bounded(string.Join(Gap, words.Select(Regex.Escape))),
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                    MatchTimeout);
        }

        /// <summary>
        /// True when the subject has the identifier's layout around its distinguishing
        /// segment - the same number of letters and digits in the same places - and is
        /// not the identifier itself. One segment alone has no layout to compare, so a
        /// code that is all there is cannot have a sibling by this test.
        /// </summary>
        private static bool IsSibling(string identifier, string distinguishing, string? subject)
        {
            var words = Separators().Split(identifier).Where(word => word.Length > 0).ToList();
            if (words.Count < 2 || string.IsNullOrEmpty(subject))
            {
                return false;
            }

            var layout = string.Join(Gap, words.Select(word =>
                word.Equals(distinguishing, StringComparison.OrdinalIgnoreCase)
                    ? Regex.Escape(word)
                    : string.Concat(word.Select(c => char.IsDigit(c) ? @"\p{N}" : @"\p{L}"))));
            return Regex.IsMatch(
                subject, Bounded(layout), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout);
        }

        private const string Gap = @"[^\p{L}\p{N}]+";

        // Nothing here can backtrack far - a run of punctuation, then a literal - so this is a
        // ceiling that is never reached, not a budget.
        private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);

        private static string Bounded(string pattern) => @"(?<![\p{L}\p{N}])" + pattern + @"(?![\p{L}\p{N}])";

        /// <summary>
        /// What to ask an index for: the search string's longest word, which is the
        /// upload's code.
        ///
        /// Asked for the whole string, indexes rank by the shared words and list the newest
        /// "abook.link - …" uploads first, so an older release falls off the page entirely:
        /// Solaris, posted 2033 days earlier, was missing from all 25 hits NZBKing returned
        /// for "abook.link - fm8lssqHWLW7Bownef" and was its only hit for "fm8lssqHWLW7Bownef".
        /// The hits still have to carry the whole string; see <see cref="Matches"/>.
        /// </summary>
        public static string QueryFor(string searchString)
        {
            var longest = Longest(Identifier(searchString));
            return longest.Length > 0 ? longest : searchString;
        }

        /// <summary>The longest run of letters and digits in a value: its distinguishing part.</summary>
        private static string Longest(string value) =>
            Separators()
                .Split(value)
                .Aggregate(string.Empty, (best, word) => word.Length > best.Length ? word : best);

        /// <summary>
        /// A subject with what it says taken out, so the hits an index returned can be
        /// shown without repeating a search string, which is what fetches the release.
        /// A word of the identifier becomes its position in it, any other letter "a" or
        /// "A", any digit "9", and punctuation is kept: "MF02-LTHLBB.part01.rar" against
        /// "JD-MF02-LTHLBB" reads "‹2›-‹3›.aaaa99.aaa".
        ///
        /// <para>
        /// That is enough to see what matters when several hits pass for one post:
        /// which parts of the code each subject carries, and whether the subjects are
        /// laid out alike.
        /// </para>
        /// </summary>
        public static string Outline(string? searchString, string? subject, int limit = 120)
        {
            if (string.IsNullOrEmpty(subject))
            {
                return string.Empty;
            }

            var wanted = Separators().Split(Identifier(searchString)).Where(word => word.Length > 0).ToList();
            var outline = new System.Text.StringBuilder();
            var position = 0;
            foreach (Match word in WordRuns().Matches(subject))
            {
                outline.Append(subject, position, word.Index - position);
                var index = wanted.FindIndex(w => w.Equals(word.Value, StringComparison.OrdinalIgnoreCase));
                outline.Append(index >= 0 ? $"‹{index + 1}›" : Shape(word.Value));
                position = word.Index + word.Length;
            }

            outline.Append(subject, position, subject.Length - position);
            return outline.Length > limit ? outline.ToString(0, limit) : outline.ToString();
        }

        /// <summary>A value's letters and digits replaced by "a", "A" and "9".</summary>
        public static string Shape(string? value) =>
            string.Concat((value ?? string.Empty).Select(c =>
                char.IsDigit(c) ? '9' : char.IsLetter(c) ? (char.IsUpper(c) ? 'A' : 'a') : c));

        /// <summary>The hits that are the named release, in their original order.</summary>
        public static IReadOnlyList<NzbCandidate> Filter(
            string? searchString,
            IReadOnlyList<NzbCandidate> candidates)
        {
            // A hit that writes the code out whole is the release, and where there is
            // one, a hit that carries only part of the code is something else under the
            // same name - not a second chance at the same book.
            var identifier = Identifier(searchString);
            if (!AnyWhitespace().IsMatch(identifier))
            {
                var whole = candidates.Where(candidate => CarriesWhole(identifier, candidate.Subject)).ToList();
                if (whole.Count > 0)
                {
                    return whole;
                }
            }

            return candidates.Where(candidate => Matches(searchString, candidate.Subject)).ToList();
        }

        private static HashSet<string> Words(string? value) =>
            string.IsNullOrWhiteSpace(value)
                ? []
                : Separators()
                    .Split(value)
                    .Where(word => word.Length > 0)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }
}
