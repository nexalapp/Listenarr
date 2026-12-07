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
    /// <summary>A release whose subjects say what it is: the name they give it, and its files.</summary>
    public sealed record IndexedPost(string Name, IndexedRelease Release);

    /// <summary>
    /// Gathers a stretch of the index into the posts it is made of, with nothing to
    /// search for: what the Suggested tab lists.
    ///
    /// <para>
    /// A search knows which files it wants, so it can tell a post by its poster and by
    /// where it sits in the group. A listing cannot stop there. Of 7,008 posters across
    /// 11,397 kept NZBs, 290 account for two fifths of the releases, and such a poster's
    /// next book follows the last within ten minutes more often than not - so "one
    /// poster's neighbouring files" is frequently several books.
    /// </para>
    ///
    /// <para>
    /// What a post's files do share is their wording. Either the text in front of the
    /// quoted file name is the same on every one of them ("Author - Title (…) 3/7"), or
    /// the file names share a stem ("….part03.rar", "….vol00+01.par2"). Two files of one
    /// poster carrying either the same heading or the same stem are one post. Measured
    /// on those NZBs, each of which is one release: 77% name themselves this way, 89% of
    /// those come out in one piece, and 11 of 822 pairs of different books posted within
    /// the hour by one person would be joined.
    /// </para>
    ///
    /// <para>
    /// A post that does not name itself is left out. Its files are a string of
    /// characters chosen to say nothing, and it stays reachable the way it always was:
    /// by the search string a forum post gives for it.
    /// </para>
    /// </summary>
    public static partial class UsenetPosts
    {
        /// <summary>The same allowance the title search makes between one file's articles and the next's.</summary>
        private const long Adjacent = 5_000;

        /// <summary>
        /// Shorter than this, the text in front of a file name is a tag every post of
        /// that poster carries - "Audiobooks", a site's name - and joins all of them.
        /// </summary>
        private const int ShortestHeading = 12;
        private const int ShortestStem = 6;

        [GeneratedRegex(@"\s*\byEnc\b\s*", RegexOptions.IgnoreCase)]
        private static partial Regex Yenc();

        [GeneratedRegex(@"\(\d{1,6}/\d{1,6}\)\s*$")]
        private static partial Regex PartCounter();

        [GeneratedRegex("\"([^\"]+)\"")]
        private static partial Regex Quoted();

        /// <summary>A file's place in its post: "[03/12]", "(03/12)", "3/12", "file 3 of 12".</summary>
        [GeneratedRegex(@"[\[\(]\s*\d{1,4}\s*(?:/|of)\s*\d{1,4}\s*[\]\)]|\b(?:file\s+)?\d{1,4}\s*(?:/|\bof\b)\s*\d{1,4}\b", RegexOptions.IgnoreCase)]
        private static partial Regex FileCounter();

        [GeneratedRegex(@"\.(part\d+\.rar|vol\d+\+\d+\.par2|par2|rar|r\d\d|\d{3}|mp3|m4b|m4a|flac|opus|ogg|nfo|sfv|jpe?g|png|nzb|zip|7z|txt|cue|pdf|epub)$", RegexOptions.IgnoreCase)]
        private static partial Regex Extension();

        /// <summary>What is posted beside a release and is not it: repair sets, listings, covers.</summary>
        [GeneratedRegex(@"^(vol\d+\+\d+\.par2|par2|nfo|sfv|jpe?g|png|nzb|txt|cue)$", RegexOptions.IgnoreCase)]
        private static partial Regex Trimmings();

        [GeneratedRegex(@"[\s._\-]*\d{1,4}$")]
        private static partial Regex TrailingNumber();

        [GeneratedRegex(@"\s+")]
        private static partial Regex Whitespace();

        [GeneratedRegex(@"[A-Za-z']{3,}")]
        private static partial Regex Words();

        [GeneratedRegex(@"[A-Za-z0-9']+")]
        private static partial Regex Pieces();

        public static IReadOnlyList<IndexedPost> Gather(IEnumerable<IndexedFile> files)
        {
            ArgumentNullException.ThrowIfNull(files);

            var posts = new List<IndexedPost>();
            foreach (var poster in files.GroupBy(file => file.Poster, StringComparer.Ordinal))
            {
                var mine = poster.OrderBy(file => file.FirstArticle).ToList();
                var wording = mine.Select(file => Read(file.Subject)).ToList();

                // Joined by either key, so a post whose repair set is named differently
                // from its audio still comes out whole when the heading is shared.
                var parent = Enumerable.Range(0, mine.Count).ToArray();
                var firstWith = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (var index = 0; index < mine.Count; index++)
                {
                    foreach (var key in wording[index].Keys())
                    {
                        if (firstWith.TryGetValue(key, out var earlier))
                        {
                            parent[Find(parent, index)] = Find(parent, earlier);
                        }
                        else
                        {
                            firstWith[key] = index;
                        }
                    }
                }

                foreach (var piece in Enumerable.Range(0, mine.Count).GroupBy(index => Find(parent, index)))
                {
                    // The same name twice, far apart in the group, is the book posted
                    // twice: two releases, as the title search has it.
                    var run = new List<int>();
                    long reach = 0;
                    foreach (var index in piece)
                    {
                        if (run.Count > 0 && mine[index].FirstArticle > reach + Adjacent)
                        {
                            Add(posts, poster.Key, mine, wording, run);
                            run = [];
                        }

                        run.Add(index);
                        reach = run.Count == 1 ? mine[index].LastArticle : Math.Max(reach, mine[index].LastArticle);
                    }

                    Add(posts, poster.Key, mine, wording, run);
                }
            }

            return posts;
        }

        /// <summary>
        /// Whether a name was written to be read, as against generated. Measured on the
        /// group itself (2026-12-07, 11,320 posts of 20 MB or more): eighteen name
        /// themselves, and the rest are a run of letters and digits such as a forum
        /// post gives out as its search string. The first version of this rule counted
        /// runs of three letters anywhere and let 54% of those through as books.
        ///
        /// <para>
        /// So a name is taken apart at its punctuation, and a piece is a word only when
        /// it is letters alone and cased as a word is - which a piece of a generated
        /// name, carrying digits or switching case as it goes, is not. Two words at
        /// least, making up most of what is there, with the vowels speech has.
        /// </para>
        /// </summary>
        public static bool ReadsAsWords(string? text)
        {
            var pieces = Pieces().Matches(text ?? string.Empty).Select(match => match.Value.Trim('\'')).ToList();
            var words = pieces.Where(IsWord).ToList();
            if (words.Count < 2)
            {
                return false;
            }

            var letters = words.Sum(word => word.Length);
            var vowels = words.Sum(word => word.Count(character => "aeiouyAEIOUY".Contains(character, StringComparison.Ordinal)));
            return letters * 10 >= pieces.Sum(piece => piece.Length) * 6 && vowels * 4 >= letters;
        }

        /// <summary>
        /// Letters only, and no more than one place where a small letter is followed by
        /// a capital: "McFadden" and a scene tag's "AUDiOBOOK" have one, a generated
        /// run has several.
        /// </summary>
        private static bool IsWord(string piece) =>
            piece.Length >= 3
            && piece.All(character => char.IsAsciiLetter(character) || character == '\'')
            && Enumerable.Range(1, piece.Length - 1)
                .Count(index => char.IsAsciiLetterLower(piece[index - 1]) && char.IsAsciiLetterUpper(piece[index])) <= 1;

        private static void Add(
            List<IndexedPost> posts,
            string poster,
            List<IndexedFile> mine,
            List<Wording> wording,
            List<int> run)
        {
            // A repair set whose name matched nothing else is not a release.
            if (run.Count == 0 || run.All(index => wording[index].IsTrimming))
            {
                return;
            }

            var name = MostCommon(run.Select(index => wording[index].Heading)) is { } heading && ReadsAsWords(heading)
                ? heading
                : MostCommon(run.Select(index => wording[index].Stem)) is { } stem && ReadsAsWords(stem)
                    ? stem
                    : null;
            if (name is not null)
            {
                posts.Add(new IndexedPost(name, new IndexedRelease(poster, [.. run.Select(index => mine[index])])));
            }
        }

        private static string? MostCommon(IEnumerable<string> values) =>
            values
                .Where(value => value.Length > 0)
                .GroupBy(value => value, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(group => group.Count())
                .Select(group => group.Key)
                .FirstOrDefault();

        private static int Find(int[] parent, int index)
        {
            while (parent[index] != index)
            {
                parent[index] = parent[parent[index]];
                index = parent[index];
            }

            return index;
        }

        private static Wording Read(string? subject)
        {
            var text = PartCounter().Replace(Yenc().Replace(subject ?? string.Empty, " ").Trim(), string.Empty).Trim();
            var quote = Quoted().Match(text);
            var heading = Whitespace()
                .Replace(FileCounter().Replace(quote.Success ? text[..quote.Index] : text, " "), " ")
                .Trim(' ', '-', '_', ':', '|');

            var stem = quote.Success ? quote.Groups[1].Value.Trim() : string.Empty;
            var kind = Extension().Match(stem) is { Success: true } extension ? extension.Groups[1].Value : string.Empty;
            for (var shorter = Extension().Replace(stem, string.Empty); shorter != stem; shorter = Extension().Replace(stem, string.Empty))
            {
                stem = shorter;
            }

            stem = TrailingNumber().Replace(stem, string.Empty).Trim();
            return new Wording(
                heading.Length >= ShortestHeading && Words().Matches(heading).Count >= 2 ? heading : string.Empty,
                stem.Length >= ShortestStem ? stem : string.Empty,
                Trimmings().IsMatch(kind));
        }

        private readonly record struct Wording(string Heading, string Stem, bool IsTrimming)
        {
            public IEnumerable<string> Keys()
            {
                if (Heading.Length > 0)
                {
                    yield return "h:" + Heading;
                }

                if (Stem.Length > 0)
                {
                    yield return "s:" + Stem;
                }
            }
        }
    }
}
