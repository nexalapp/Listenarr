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

namespace Listenarr.Application.Search.Usenet
{
    /// <summary>
    /// What a search by title asks the index for: the words a subject has to carry.
    ///
    /// <para>
    /// The title's words and not the author's, because a poster writes a subject as
    /// they please and the author is the part most often left out or turned round. A
    /// title of one word is the exception - "It" is in a great many subjects - so the
    /// author's surname is asked for with it.
    /// </para>
    /// </summary>
    public static partial class UsenetTitleQuery
    {
        private static readonly HashSet<string> SaysNothing = new(StringComparer.OrdinalIgnoreCase)
        {
            "the", "a", "an", "of", "and", "in", "to",
        };

        [GeneratedRegex(@"[\p{L}\p{N}]+")]
        private static partial Regex WordRuns();

        public static IReadOnlyList<string> Words(string? query, string? title = null, string? author = null)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return Significant(query);
            }

            var words = Significant(title);
            return words.Count < 2 && Significant(author) is { Count: > 0 } names ? [.. words, names[^1]] : words;
        }

        /// <summary>The words as a locator carries them back: already chosen, only to be told apart.</summary>
        public static IReadOnlyList<string> Split(string? words) =>
            (words ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        /// <summary>
        /// Whether a subject carries every word. A long word may sit inside a longer one
        /// - "ender" in "Enders", which is how a subject without apostrophes spells it -
        /// and a short one has to stand alone, or "it" would be found in "with".
        /// </summary>
        public static bool Carries(string subject, IReadOnlyList<string> words)
        {
            ArgumentNullException.ThrowIfNull(subject);
            ArgumentNullException.ThrowIfNull(words);

            var runs = WordRuns().Matches(subject).Select(match => match.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return words.All(word => word.Length >= 4
                ? subject.Contains(word, StringComparison.OrdinalIgnoreCase)
                : runs.Contains(word));
        }

        private static List<string> Significant(string? text) =>
            [.. WordRuns().Matches(text ?? string.Empty)
                .Select(match => match.Value.ToLowerInvariant())
                .Where(word => word.Length >= 2 && !SaysNothing.Contains(word))
                .Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    /// A name for a release, from the subjects of its files.
    ///
    /// <para>
    /// A post has no title of its own: each of its files has a subject, and what they
    /// share is the nearest thing to one. So the counters and the encoding mark are
    /// taken off, what the files have in common is kept, and whatever the cut left
    /// dangling - half a part number, an opening quote - is trimmed away.
    /// </para>
    /// </summary>
    public static partial class UsenetReleaseName
    {
        private static readonly char[] Leading = [' ', '-', '_', '.', '"', '\''];
        private static readonly char[] Dangling = [' ', '-', '_', '.', '"', '\'', '[', '('];

        [GeneratedRegex(@"[\[(]\s*\d{1,5}\s*(?:/|of)\s*\d{1,5}\s*[\])]", RegexOptions.IgnoreCase)]
        private static partial Regex Counter();

        [GeneratedRegex(@"\byEnc\b", RegexOptions.IgnoreCase)]
        private static partial Regex EncodingMark();

        [GeneratedRegex(@"\s+")]
        private static partial Regex Spaces();

        [GeneratedRegex(@"\.(?:mp3|m4b|m4a|flac|opus|ogg|aac|rar|zip|nfo|par2)$", RegexOptions.IgnoreCase)]
        private static partial Regex FileExtension();

        [GeneratedRegex(@"\d+$")]
        private static partial Regex TrailingDigits();

        [GeneratedRegex(@"[\s._\-(\[]+(?:part|pt|vol|volume|cd|disc|disk|track|chapter|file)$", RegexOptions.IgnoreCase)]
        private static partial Regex PartWord();

        public static string Of(IReadOnlyList<string> subjects)
        {
            ArgumentNullException.ThrowIfNull(subjects);
            var tidy = subjects.Select(Tidy).Where(subject => subject.Length > 0).ToList();
            if (tidy.Count == 0)
            {
                return string.Empty;
            }

            var first = FileExtension().Replace(tidy[0], string.Empty).TrimEnd(Dangling);
            if (tidy.Count == 1)
            {
                return first;
            }

            var shared = tidy.Aggregate(Shared);

            // Cut in the middle of a number - "Part 0" from "Part 01" and "Part 02" -
            // the digits left behind belong to the part and not to the name, and so
            // does the word that introduced them.
            if (shared.Length < tidy[0].Length && char.IsDigit(tidy[0][shared.Length]))
            {
                shared = PartWord().Replace(TrailingDigits().Replace(shared, string.Empty).TrimEnd(Dangling), string.Empty);
            }

            var name = shared.TrimEnd(Dangling);
            return name.Length >= 8 ? name : first;
        }

        private static string Tidy(string subject) =>
            Spaces().Replace(EncodingMark().Replace(Counter().Replace(subject ?? string.Empty, " "), " "), " ")
                .TrimStart(Leading).TrimEnd(Leading);

        private static string Shared(string left, string right)
        {
            var length = 0;
            while (length < left.Length && length < right.Length && left[length] == right[length])
            {
                length++;
            }

            return left[..length];
        }
    }
}
