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

namespace Listenarr.Domain.FoundBooks
{
    /// <summary>
    /// Which number each file of a set carries. A set is numbered one way, so this is
    /// decided for the set rather than file by file: reading each name on its own took
    /// "03 - Chapter 01" for part 1 and "28 - Epilogue" for part 28 in the same folder,
    /// and then reported parts 26 and 27 of a complete book as missing.
    /// </summary>
    public static partial class FoundBookCompletenessAnalyzer
    {
        // "01 - Intro", "Track 03 Chapter 01", "000 Intro & Prologue"; and, past the
        // opening a whole set shares, the "34- Epilogue" of "The Returned Book 02 -  34- Epilogue".
        [GeneratedRegex(@"^\s*(?:track\s*)?(\d{1,4})(?!\d)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex LeadingPattern();

        private static List<int?> Numbers(IReadOnlyList<FoundBookAudioObservation> files)
        {
            // "02 - 34" is part 2 of 34 only when every file that reads that way names
            // the same total. In "The Returned Book 02 -  34- Epilogue" the 02 is the
            // book and the 34 the track, each file "of" a different number, and taking
            // the first for the part made every file of the book part 2.
            var dashTotalsAgree = files.Select(DashTotal).Where(t => t.HasValue).Distinct().Count() == 1;
            var stated = files.Select(f => Stated(f, dashTotalsAgree) ?? f.TrackNumber).ToList();
            if (stated.All(n => n.HasValue))
            {
                return stated;
            }

            // A hint is where the file falls when the names are sorted. For a name with
            // a number in it that is the number; for "Ending" it is only a position, and
            // a position is not a part number.
            var read = files
                .Select((f, i) => stated[i] ?? (HoldsANumber(f) ? f.SequenceHint : null))
                .ToList();
            var carried = read.Where(n => n.HasValue).ToList();
            if (carried.Distinct().Count() == carried.Count)
            {
                return read;
            }

            // Two files claiming one number is two schemes read as one: "01 - Intro"
            // by its track, "03 - Chapter 01" by its chapter. When every name, past
            // whatever they all begin with, opens on a number of its own and those
            // count up from the start without a break, that is the listing the set was
            // cut to, whatever follows it.
            //
            // Only a whole run is taken, because only a whole run cannot be an accident.
            // A book cut out of a series pack keeps the pack's numbering - its files
            // are 063 to 162 - and its track tags are right apart from one doubled
            // part; reading the names there called 62 parts missing from a whole book.
            var shared = SharedOpening(files);
            var leading = files.Select(f => Leading(f, shared)).ToList();
            return IsAWholeRun(leading) ? leading : read;
        }

        private static bool IsAWholeRun(List<int?> numbers)
        {
            if (numbers.Any(n => n is null))
            {
                return false;
            }

            var ordered = numbers.Select(n => n!.Value).OrderBy(n => n).ToList();
            return ordered[0] is 0 or 1 && ordered.Zip(ordered.Skip(1), (a, b) => b - a).All(step => step == 1);
        }

        private static int? Stated(FoundBookAudioObservation file, bool dashTotalsAgree)
        {
            var name = Path.GetFileNameWithoutExtension(file.FileName);
            var of = OfPattern().Match(name);
            if (of.Success)
            {
                return Int(of.Groups[1]);
            }

            var dash = DashPattern().Match(name);
            return dashTotalsAgree && dash.Success && Int(dash.Groups[2]) >= Int(dash.Groups[1]) && Int(dash.Groups[2]) >= 2
                ? Int(dash.Groups[1])
                : null;
        }

        private static int? DashTotal(FoundBookAudioObservation file)
        {
            var name = Path.GetFileNameWithoutExtension(file.FileName);
            if (OfPattern().IsMatch(name))
            {
                return null;
            }

            var dash = DashPattern().Match(name);
            return dash.Success && Int(dash.Groups[2]) >= Int(dash.Groups[1]) && Int(dash.Groups[2]) >= 2
                ? Int(dash.Groups[2])
                : null;
        }

        private static int? Leading(FoundBookAudioObservation file, int shared)
        {
            var match = LeadingPattern().Match(Path.GetFileNameWithoutExtension(file.FileName)[shared..]);
            return match.Success ? Int(match.Groups[1]) : null;
        }

        /// <summary>
        /// How many characters every name begins with in common - "The Returned Book
        /// 02 -  " - stopping short of a number the names only partly share, so that
        /// "01" and "02" are not read as "1" and "2" after a shared nought.
        /// </summary>
        private static int SharedOpening(IReadOnlyList<FoundBookAudioObservation> files)
        {
            var names = files.Select(f => Path.GetFileNameWithoutExtension(f.FileName)).ToList();
            var first = names[0];
            var shared = names.Min(name => name.Length);
            foreach (var name in names)
            {
                var same = 0;
                while (same < shared && name[same] == first[same])
                {
                    same++;
                }

                shared = same;
            }

            while (shared > 0 && char.IsAsciiDigit(first[shared - 1]))
            {
                shared--;
            }

            return shared;
        }

        private static bool HoldsANumber(FoundBookAudioObservation file) =>
            Path.GetFileNameWithoutExtension(file.FileName).Any(char.IsAsciiDigit);
    }
}
