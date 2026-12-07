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
using Listenarr.Application.Search.AbookLink;

namespace Listenarr.Application.Search.Usenet
{
    /// <summary>
    /// Who wrote a post's book and what it is called, as far as its name says.
    ///
    /// <para>
    /// Enough to look the book up, and no more is asked of it: the catalogue's answer
    /// replaces all of this, and a name read wrongly finds nothing there, which lists
    /// the post as not in the catalogue instead of as the wrong book. Measured on 8,727
    /// named releases: 54% are written "Author - Title", the form the forum's own
    /// topics take and whose parser is used for them; 26% are one unbroken run of dots
    /// and dashes, "Author.Name-The.Title-2019-AUDiOBOOK-…", read here; the rest are
    /// taken whole as a title.
    /// </para>
    /// </summary>
    public readonly partial record struct UsenetPostTitle(
        string Title,
        string? Author = null,
        string? Narrator = null,
        string? Series = null,
        string? SeriesNumber = null,
        int? Year = null)
    {
        [GeneratedRegex(@"^(19|20)\d{2}$")]
        private static partial Regex YearRun();

        /// <summary>Where a run-together name stops being about the book.</summary>
        [GeneratedRegex(@"^(audiobook|audio|abook|mp3|m4b|m4a|flac|opus|unabridged|abridged|retail|read|web|cd|\d{2,3}k(bps)?|\d+cd)$", RegexOptions.IgnoreCase)]
        private static partial Regex Tag();

        [GeneratedRegex(@"[._]+")]
        private static partial Regex Joiners();

        [GeneratedRegex(@"\s+")]
        private static partial Regex Whitespace();

        public static UsenetPostTitle Parse(string? name)
        {
            var text = Whitespace().Replace(name ?? string.Empty, " ").Trim();
            if (text.Contains(" - ", StringComparison.Ordinal))
            {
                var parts = AbookTopicTitle.Parse(text);
                if (!parts.IsNotARelease && !string.IsNullOrWhiteSpace(parts.Title))
                {
                    return new UsenetPostTitle(
                        parts.Title!.Trim(),
                        Clean(parts.Author),
                        Clean(parts.Narrator),
                        Clean(parts.SeriesName),
                        Clean(parts.SeriesPosition),
                        parts.Year);
                }
            }

            if (!text.Contains(' ', StringComparison.Ordinal) && text.Contains('-', StringComparison.Ordinal))
            {
                var runs = text.Split('-', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var about = runs.TakeWhile(run => !YearRun().IsMatch(run) && !Tag().IsMatch(run)).Select(Spaced).ToList();
                var year = runs.FirstOrDefault(run => YearRun().IsMatch(run));
                if (about.Count >= 2)
                {
                    return new UsenetPostTitle(
                        string.Join(" - ", about.Skip(1)),
                        about[0],
                        Year: year is null ? null : int.Parse(year, System.Globalization.CultureInfo.InvariantCulture));
                }

                if (about.Count == 1)
                {
                    return new UsenetPostTitle(about[0]);
                }
            }

            return new UsenetPostTitle(text.Contains(' ', StringComparison.Ordinal) ? text : Spaced(text));
        }

        private static string Spaced(string run) => Whitespace().Replace(Joiners().Replace(run, " "), " ").Trim();

        private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
