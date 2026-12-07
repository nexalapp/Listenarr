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
using Listenarr.Application.Search.Nzb;

namespace Listenarr.Application.Search.Usenet
{
    /// <summary>The files of one post that answer a search string: a release.</summary>
    public sealed record IndexedRelease(string Poster, IReadOnlyList<IndexedFile> Files)
    {
        public long Bytes => Files.Sum(file => file.Bytes);

        /// <summary>
        /// Whether enough of it is there to be worth fetching. Not every part: a post
        /// loses the odd article on any server and carries a recovery set for exactly
        /// that, so a release short by a part in fifty is whole in every way that
        /// matters, while one the read has only half reached is plainly not.
        /// </summary>
        public bool Complete =>
            Files.Sum(file => (long)Math.Min(file.PartsSeen, file.PartsTotal)) * 50
            >= Files.Sum(file => (long)file.PartsTotal) * 49;

        public DateTime PostedUtc => Files.Min(file => file.PostedUtc);
    }

    /// <summary>
    /// Finds a release in the index by the string a forum post gives for it, and writes
    /// its NZB.
    ///
    /// <para>
    /// Whether a subject carries a search string is decided by the rule every other
    /// index's answers go through (<see cref="NzbSearchStringMatch"/>): the index is
    /// only asked to narrow millions of files down to the few worth putting to it.
    /// Files are then gathered by who posted them, because one post has one poster
    /// (9,069 of 9,118 kept NZBs) and two posts sharing a string are two releases.
    /// </para>
    /// </summary>
    public sealed partial class UsenetIndexSearch(IUsenetIndexStore store)
    {
        /// <summary>
        /// How close two files' runs of articles must be to be read in one request.
        /// A release's files are posted one after another, so their runs touch; the
        /// allowance is for whatever else arrived in the group meanwhile.
        /// </summary>
        private const long Adjacent = 5_000;

        private const int MostFiles = 5_000;

        /// <summary>
        /// More article numbers than one posting of one file spans, with room to spare:
        /// the largest file in 9,118 kept NZBs was 62,631 articles for a whole release.
        /// </summary>
        private const long LongestOnePosting = 200_000;

        [GeneratedRegex(@"[\p{L}\p{N}]+")]
        private static partial Regex WordRuns();

        public async Task<IReadOnlyList<IndexedRelease>> FindAsync(string searchString, CancellationToken ct = default)
        {
            // What narrows the search is whatever the matching rule will insist on. A
            // string of several words needs every one of them, so all of them narrow it;
            // a single code needs only its distinguishing run - the longest - because a
            // poster decides how much of the rest to put in the subject.
            var identifier = NzbSearchStringMatch.Identifier(searchString);
            var runs = WordRuns().Matches(identifier)
                .Select(match => match.Value)
                .OrderByDescending(value => value.Length)
                .ToList();
            if (runs.Count == 0 || runs[0].Length < 3)
            {
                return [];
            }

            IReadOnlyList<string> words = identifier.Any(char.IsWhiteSpace) ? runs : [runs[0]];
            var files = await store.FindAsync(words, MostFiles, ct);
            return [.. files
                .Where(file => NzbSearchStringMatch.Matches(searchString, file.Subject))
                .GroupBy(file => file.Poster, StringComparer.Ordinal)
                .Select(group => new IndexedRelease(group.Key, [.. group.OrderBy(file => file.FirstArticle)]))];
        }

        /// <summary>
        /// Finds releases by the words of a title: every file whose subject carries all
        /// of them, gathered into the posts they came in.
        ///
        /// <para>
        /// A search string names one post, so its files are told apart by poster alone.
        /// A title does not: the same person may have posted the book twice, or every
        /// book of a series whose name is in the title. What separates those is where
        /// they sit in the group - a post's files arrive one after another - so a
        /// poster's files are split wherever the run of article numbers breaks.
        /// </para>
        /// </summary>
        public async Task<IReadOnlyList<IndexedRelease>> FindByWordsAsync(
            IReadOnlyList<string> words, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(words);
            if (words.Count == 0)
            {
                return [];
            }

            var files = await store.FindAsync(words, MostFiles, ct);
            var releases = new List<IndexedRelease>();
            foreach (var poster in files
                         .Where(file => UsenetTitleQuery.Carries(file.Subject, words))
                         .GroupBy(file => file.Poster, StringComparer.Ordinal))
            {
                var post = new List<IndexedFile>();
                long reach = 0;
                foreach (var file in poster.OrderBy(file => file.FirstArticle))
                {
                    if (post.Count > 0 && file.FirstArticle > reach + Adjacent)
                    {
                        releases.Add(new IndexedRelease(poster.Key, [.. post]));
                        post = [];
                    }

                    post.Add(file);
                    reach = post.Count == 1 ? file.LastArticle : Math.Max(reach, file.LastArticle);
                }

                releases.Add(new IndexedRelease(poster.Key, [.. post]));
            }

            return releases;
        }

        /// <summary>
        /// Writes the release's NZB, reading each article's address back from the
        /// provider for the runs of numbers the index kept.
        /// </summary>
        public static async Task<byte[]> WriteNzbAsync(
            INewsSession session, string group, IndexedRelease release, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(session);
            ArgumentNullException.ThrowIfNull(release);

            await session.SelectGroupAsync(group, ct);

            var segments = release.Files.ToDictionary(
                file => (file.Subject, file.Poster),
                _ => new SortedDictionary<int, NzbSegment>());

            foreach (var (first, last) in Runs(release.Files))
            {
                await session.ReadOverviewAsync(
                    first,
                    last,
                    line =>
                    {
                        var subject = UsenetSubject.Parse(line.Subject);
                        if (segments.TryGetValue((subject.FileSubject, line.Poster), out var parts))
                        {
                            // The first copy of a part is kept: a file posted twice has
                            // two of each, and a client wants one.
                            parts.TryAdd(subject.Part, new NzbSegment(subject.Part, line.MessageId, line.Bytes));
                        }
                    },
                    ct);
            }

            var files = release.Files
                .Select(file => new NzbFile(
                    file.Subject, file.Poster, file.PostedUtc, [.. segments[(file.Subject, file.Poster)].Values]))
                .ToList();
            if (files.All(file => file.Segments.Count == 0))
            {
                throw new NewsServerException(
                    "The provider no longer lists any article of this release, so no NZB could be written for it.");
            }

            return NzbDocument.Write(group, files);
        }

        internal static IReadOnlyList<(long First, long Last)> Runs(IReadOnlyList<IndexedFile> files)
        {
            // A file's parts arrive together, so its run is about as long as it has
            // parts. One far longer than that was posted twice under the same subject,
            // and the stretch between the two postings is other people's articles -
            // months of them, possibly. Each end is read and the middle is not.
            var spans = files
                .SelectMany(file => file.LastArticle - file.FirstArticle > LongestOnePosting
                    ? new[]
                    {
                        (First: file.FirstArticle, Last: file.FirstArticle + (LongestOnePosting / 2)),
                        (First: file.LastArticle - (LongestOnePosting / 2), Last: file.LastArticle),
                    }
                    : [(First: file.FirstArticle, Last: file.LastArticle)])
                .OrderBy(span => span.First);

            var runs = new List<(long First, long Last)>();
            foreach (var span in spans)
            {
                if (runs.Count > 0 && span.First <= runs[^1].Last + Adjacent)
                {
                    runs[^1] = (runs[^1].First, Math.Max(runs[^1].Last, span.Last));
                }
                else
                {
                    runs.Add(span);
                }
            }

            return runs;
        }
    }
}
