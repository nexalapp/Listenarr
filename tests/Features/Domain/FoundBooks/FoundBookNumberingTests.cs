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
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Domain.FoundBooks
{
    /// <summary>
    /// Which number a file carries is a question about the set it sits in. Every name
    /// here is one the watch folder held on 2026-12-08, with the order hints the import
    /// planner really gives it.
    /// </summary>
    [Trait("Name", "FoundBookNumberingTests")]
    [Trait("Category", "Domain")]
    public sealed class FoundBookNumberingTests : BaseTests
    {
        private static FoundBookCompletenessVerdict Judge(IEnumerable<string> names, Func<string, int, (int? Track, int? Total)>? tags = null)
        {
            var plans = MultiFileImportPlanner.BuildPlans(
                names.Select(name => (Path.Join("/watch/book", name), (string?)name)),
                StringComparer.Ordinal);
            var files = plans
                .Select((plan, index) =>
                {
                    var name = Path.GetFileName(plan.FullPath);
                    var (track, total) = tags?.Invoke(name, index) ?? (null, null);
                    return new FoundBookAudioObservation(name, false, 1200, 0, track, total, plan.ChapterNumberHint);
                })
                .ToList();
            return FoundBookCompletenessAnalyzer.Analyze(files, null);
        }

        private static IEnumerable<string> Marker() =>
            new[] { "01 - Intro.mp3", "02 - Prologue.mp3" }
                .Concat(Enumerable.Range(1, 25).Select(chapter => $"{chapter + 2:00} - Chapter {chapter:00}.mp3"))
                .Concat(["28 - Epilogue.mp3", "29 - The End.mp3"]);

        [Fact]
        public void ATrackNumberAndAChapterNumberInOneName_AreReadByTheTrack()
        {
            // Read name by name this was parts 1 and 2, chapters 1 to 25, then 28 and
            // 29: a complete book reported as missing parts 26 and 27.
            var verdict = Judge(Marker());

            Assert.Equal(FoundBookCompleteness.Unknown, verdict.Completeness);
            Assert.Equal("Numbered 1–29 with no total declared.", verdict.Reason);
        }

        [Fact]
        public void ChaptersAloneUnderALeadingTrackNumber_AreStillReadByTheChapter()
        {
            // Nothing contradicts itself here, so nothing changes: "101 - Chapter 01"
            // is chapter one, not part one hundred and one.
            var verdict = Judge(Enumerable.Range(1, 25).Select(chapter => $"{chapter + 100} - Chapter {chapter:00}.mp3"));

            Assert.Equal("Numbered 1–25 with no total declared.", verdict.Reason);
        }

        [Theory]
        // The book's number, a dash, the track: not "part 4 of 45". Every one of these
        // was called incomplete - "Parts 1–4 of 45; missing 5–45." - with all its files there.
        [InlineData("Castle Town 4 - {0:00}.m4b", 45)]
        [InlineData("The Returned Book 02 -  {0:00}- Chapter.mp3", 35)]
        [InlineData("Gate Lord Book 01 -{0:00} - Chapter.mp3", 30)]
        [InlineData("Lost Hills Eve Ronin, Book 1 - {0:00}.mp3", 43)]
        public void ABookNumberBeforeTheTrackNumber_IsNotAPartOfATotal(string name, int count)
        {
            var verdict = Judge(
                Enumerable.Range(1, count).Select(track => string.Format(name, track)),
                (_, index) => (index + 1, count));

            Assert.Equal(FoundBookCompleteness.Complete, verdict.Completeness);
            Assert.Equal($"Parts 1–{count} of {count}.", verdict.Reason);
        }

        [Theory]
        // The same names with no tags to settle it: past what they all begin with, each
        // opens on its own track number.
        [InlineData("Castle Town 4 - {0:00}.m4b")]
        [InlineData("The Returned Book 02 -  {0:00}- {1}.mp3")]
        [InlineData("Gate Lord Book 01 -{0:00} - {1}.mp3")]
        public void WithNoTags_TheTrackIsReadPastWhatEveryNameBeginsWith(string name)
        {
            string Label(int track) => track switch { 1 => "Book 2", 14 => "Epilogue", 15 => "End Credits", _ => $"Chapter {track - 1}" };

            var verdict = Judge(Enumerable.Range(1, 15).Select(track => string.Format(name, track, Label(track))));

            Assert.Equal("Numbered 1–15 with no total declared.", verdict.Reason);
        }

        [Fact]
        public void ABookCutFromASeriesPack_IsReadByItsTags_NotByThePacksNumbering()
        {
            // One book of "[Philip Mercer 1] Vulcan's Forge", a folder holding seven:
            // its files keep their place in the pack, 020 to 119, and one of them has
            // lost its tags, so its name's number collides with another part's track.
            // The names are not a run from the start, so they are not taken.
            var verdict = Judge(
                Enumerable.Range(20, 100).Select(place => $"Jack Du Brul - [Philip Mercer 1] Vulcan's Forge - {place:000}.mp3"),
                (_, index) => index == 50 ? (null, null) : (index < 50 ? index + 1 : index, null));

            Assert.NotEqual(FoundBookCompleteness.Incomplete, verdict.Completeness);
            Assert.Equal("Numbered 1–99 with no total declared.", verdict.Reason);
        }

        [Fact]
        public void PartAndTotalWithADashBetween_StillCountWhenEveryFileNamesTheSameTotal()
        {
            var verdict = Judge(Enumerable.Range(1, 32).Select(part => $"Birthright  {part:00}--33.mp3"));

            Assert.Equal(FoundBookCompleteness.Incomplete, verdict.Completeness);
            Assert.Contains("missing 33", verdict.Reason);
        }

        [Fact]
        public void FilesWithNoNumberOfTheirOwn_AreNotCountedIntoTheRun()
        {
            // "Final Fury": sorted, "Ending" and "Outro" fall twenty-first and
            // twenty-second, and as part numbers those left 19 and 20 missing.
            var names = new[] { "00a.mp3", "00b.mp3", "Ending.mp3", "Outro.mp3" }
                .Concat(Enumerable.Range(1, 18).Select(chapter => $"Chapter {chapter:00}.mp3"));

            var verdict = Judge(names);

            Assert.Equal(FoundBookCompleteness.Unknown, verdict.Completeness);
            Assert.Equal("Numbered 1–18 with no total declared.", verdict.Reason);
        }

        [Fact]
        public void AnUnnumberedFileMayBeTheOneMissingNumber_ButNotTwo()
        {
            var chapters = Enumerable.Range(1, 12).Select(chapter => $"Chapter {chapter:00}.mp3").ToList();

            var oneGap = Judge(chapters.Where(name => name != "Chapter 07.mp3").Append("Interlude.mp3"));
            var twoGaps = Judge(chapters.Where(name => name is not ("Chapter 07.mp3" or "Chapter 09.mp3")).Append("Interlude.mp3"));

            Assert.NotEqual(FoundBookCompleteness.Incomplete, oneGap.Completeness);
            Assert.Equal(FoundBookCompleteness.Incomplete, twoGaps.Completeness);
            Assert.Contains("missing 7, 9", twoGaps.Reason);
        }
    }
}
