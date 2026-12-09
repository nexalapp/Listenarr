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
using Listenarr.Application.FoundBooks.Contracts;
using Listenarr.Application.FoundBooks.Models;
using Listenarr.Domain.FoundBooks;
using Listenarr.Infrastructure.FoundBooks.Scanning;
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Infrastructure.FoundBooks
{
    /// <summary>
    /// One book in one folder is one row. The folders here are named and filled as
    /// they sat in the watch folder on 2026-12-08, when 97 of its 559 rows were pieces
    /// of 13 books; the cases that must stay apart sit beside them.
    /// </summary>
    [Trait("Name", "FoundBookOneBookTests")]
    [Trait("Category", "FoundBooks")]
    public sealed class FoundBookOneBookTests : BaseTests
    {
        private readonly FakeProbe _probe = new();
        private string _watch = null!;

        public override async Task InitializeAsync()
        {
            await base.InitializeAsync();
            _watch = FileService.GetTempDirectory("watch");
        }

        private async Task<IReadOnlyList<FoundBookCandidate>> Scan()
        {
            var scanner = new FoundBookScanner(
                _provider.GetRequiredService<IFileSystem>(),
                _probe,
                _provider.GetRequiredService<IConfigurationService>(),
                NullLogger<FoundBookScanner>.Instance);
            var report = await scanner.ScanAsync(
                new FoundBookWatchFolder(_watch, FileSystemPathSemantics.CurrentHostDefault),
                new Dictionary<string, FoundBookKnownFile>());
            return report.Candidates;
        }

        private async Task Audio(string relative, double seconds, string? album = null, string? artist = null, int? track = null, bool readable = true)
        {
            var directory = Path.GetDirectoryName(Path.Join(_watch, relative))!;
            Directory.CreateDirectory(directory);
            var path = await FileService.GetFileAsync(directory, Path.GetFileName(relative), "audio");
            if (readable)
            {
                _probe.Tags[path] = new FoundBookProbeSnapshot(
                    true, null, seconds, 0, track, null, null, album, artist, artist, null, null, null, null, null, null);
            }
        }

        private const string Marker = "Robin Cook - Jack Stapleton & Laurie Montgomery #05 - Marker (2005)";

        private async Task GivenMarker()
        {
            await Audio($"{Marker}/01 - Intro.mp3", 34.8);
            await Audio($"{Marker}/02 - Prologue.mp3", 427.0);
            for (var chapter = 1; chapter <= 25; chapter++)
            {
                await Audio($"{Marker}/{chapter + 2:00} - Chapter {chapter:00}.mp3", chapter == 16 ? 4679.0 : 2200.0);
            }

            await Audio($"{Marker}/28 - Epilogue.mp3", 828.1);
            await Audio($"{Marker}/29 - The End.mp3", 129.4);
        }

        [Fact]
        public async Task ChaptersWithTheirIntroPrologueEpilogueAndEnd_AreOneBook()
        {
            // Five rows, every one named "Marker": the chapters, and four of one file.
            await GivenMarker();

            var book = Assert.Single(await Scan());

            Assert.Equal(29, book.AudioFileCount);
            Assert.Equal("Marker", book.Title);
            Assert.Equal("Robin Cook", book.Author);
            Assert.NotEqual(FoundBookCompleteness.Incomplete, book.Completeness);
            Assert.NotEqual(FoundBookCompleteness.Corrupt, book.Completeness);
        }

        [Theory]
        // The pieces carry whatever the rip called them, and no list of words holds all of these.
        [InlineData("Dante King - The Returned 2", "The Returned Book 02 -  {0:00}- {1}.mp3", "Book 2", "Epilogue", "End Credits")]
        [InlineData("Dante King, Ryan Vermont - Gate Lord 01", "Gate Lord Book 01 -{0:00} - {1}.mp3", "Intro Credits", "Epilogue", "Outro Credits")]
        [InlineData("Dante King, Ryan Vermont - Gate Lord 02", "Gate Lord Book 02- {0:00} - {1}.mp3", "Gate Lord 2_ Reborn Elemental God", "Epilogue", "End Credits")]
        [InlineData("Annabel Chase - Federal Bureau of Magic 14 - Final Fury", "{1}.mp3", "00a", "Ending", "Outro")]
        public async Task ARunOfChapters_TakesInTheLoneFilesBesideIt(string folder, string name, string first, string second, string third)
        {
            await Audio($"{folder}/{string.Format(name, 1, first)}", 15.9);
            for (var chapter = 1; chapter <= 12; chapter++)
            {
                await Audio($"{folder}/{string.Format(name, chapter + 1, $"Chapter {chapter:00}")}", 1100 + chapter);
            }

            await Audio($"{folder}/{string.Format(name, 14, second)}", 939.8);
            await Audio($"{folder}/{string.Format(name, 15, third)}", 56.0);

            var book = Assert.Single(await Scan());

            Assert.Equal(15, book.AudioFileCount);
            Assert.NotEqual(FoundBookCompleteness.Incomplete, book.Completeness);
        }

        [Fact]
        public async Task AnUntaggedIntroBesideATaggedBook_IsPartOfIt()
        {
            // "Kevin Tinto - Ice 01 - Ice": 132 tagged chapters and one file with no tags.
            const string folder = "Kevin Tinto - Ice 01 - Ice";
            for (var chapter = 1; chapter <= 20; chapter++)
            {
                await Audio($"{folder}/Chapter {chapter:000}.mp3", 500 + chapter, "Ice: The Ice Trilogy, Book 1", "Kevin Tinto", chapter + 2);
            }

            await Audio($"{folder}/000 Intro & Prologue.mp3", 496.8);

            var book = Assert.Single(await Scan());

            Assert.Equal(21, book.AudioFileCount);
            Assert.Equal("Ice: The Ice Trilogy, Book 1", book.Title);
        }

        [Fact]
        public async Task AnAnthologyCreditedStoryByStory_IsOneBook_UnderWhoeverMostOfItIsBy()
        {
            // "The Best Horror of the Year v5": 30 tracks, 28 artists, offered as 28 books.
            const string folder = "2015 - The Best Horror of the Year v5 - [Datlow]";
            const string album = "The Best Horror of the Year Volume 5";
            await Audio($"{folder}/01 Intro.mp3", 22.4, album, "Ellen Datlow", 1);
            await Audio($"{folder}/02 Nikishi.mp3", 2272.3, album, "Lucy Taylor", 2);
            await Audio($"{folder}/03 Little America.mp3", 2291.5, album, "Dan Chaon", 3);
            await Audio($"{folder}/04 A Natural History of Autumn.mp3", 2191.5, album, "Jeffrey Ford", 4);
            await Audio($"{folder}/12 Kill All Monsters.mp3", 1310.3, album, "Gary McMahon", 5);
            await Audio($"{folder}/20 Some Pictures in an Album.mp3", 1108.6, album, "Gary McMahon", 6);
            await Audio($"{folder}/29 Frontier Death Song.mp3", 4276.9, album, "Laird Barron", 7);
            await Audio($"{folder}/30 End.mp3", 41.6, album, "Ellen Datlow", 8);
            await Audio($"{folder}/31 Afterword.mp3", 141.6, album, "Ellen Datlow", 9);

            var book = Assert.Single(await Scan());

            Assert.Equal(9, book.AudioFileCount);
            Assert.Equal(album, book.Title);
            Assert.Equal("Ellen Datlow", book.Author);
        }

        [Fact]
        public async Task AForewordBySomeoneElse_StaysWithItsBook()
        {
            // "No Time to Spare": Le Guin's essays, introduced by Karen Joy Fowler.
            const string folder = "Ursula K. Le Guin - 2017 - No Time To Spare (Caruso) 64k";
            const string album = "No Time to Spare: Thinking About What Matters";
            await Audio($"{folder}/01 Intro.mp3", 14.4, album, "Ursula K. Le Guin", 1);
            await Audio($"{folder}/02 Introduction.mp3", 520.3, album, "Karen Joy Fowler", 2);
            await Audio($"{folder}/03 A Note at the Beginning.mp3", 141.3, album, "Ursula K. Le Guin", 3);
            await Audio($"{folder}/05 In Your Spare Time.mp3", 652.2, album, "Ursula K. Le Guin", 4);

            var book = Assert.Single(await Scan());

            Assert.Equal(4, book.AudioFileCount);
            Assert.Equal("Ursula K. Le Guin", book.Author);
        }

        [Fact]
        public async Task AlbumsThatDifferOnlyByTheirDisc_AreOneBook_UnderTheNameTheyShare()
        {
            // "The Light Fantastic": six rows of twelve tracks, each offered as the book.
            const string folder = "Terry Pratchett - BBC Radio Drama Collection (2018)";
            for (var track = 1; track <= 3; track++)
            {
                await Audio($"{folder}/Pratchett - {track:000}.mp3", 290, "The Light Fantastic", "Terry Pratchett", track);
                for (var disc = 2; disc <= 4; disc++)
                {
                    await Audio($"{folder}/Pratchett - {disc * 100 + track}.mp3", 290, $"The Light Fantastic disc {disc}", "Terry Pratchett", track);
                }
            }

            // Another book in the same folder, and two copies of one disc of a third.
            for (var track = 1; track <= 3; track++)
            {
                await Audio($"{folder}/Pratchett - {900 + track}.mp3", 290, "Mort", "Terry Pratchett", track);
                await Audio($"{folder}/A/Sourcery {track:00}.mp3", 290, "Sourcery [Disc 1]", "Terry Pratchett", track);
            }

            var books = await Scan();

            var whole = Assert.Single(books, book => book.Title == "The Light Fantastic");
            Assert.Equal(12, whole.AudioFileCount);
            Assert.Contains(books, book => book.Title == "Mort" && book.AudioFileCount == 3);
            Assert.Contains(books, book => book.Title == "Sourcery [Disc 1]" && book.AudioFileCount == 3);
            Assert.Equal(3, books.Count);
        }

        [Fact]
        public async Task TwoBooksThatShareAnAlbumName_EachCountingFromOne_StayTwo()
        {
            for (var track = 1; track <= 3; track++)
            {
                await Audio($"Collected Stories/Chekhov {track:00}.mp3", 1800, "Collected Stories", "Anton Chekhov", track);
                await Audio($"Collected Stories/Carver {track:00}.mp3", 1800, "Collected Stories", "Raymond Carver", track);
            }

            var books = await Scan();

            Assert.Equal(2, books.Count);
            Assert.All(books, book => Assert.Equal(3, book.AudioFileCount));
        }

        [Fact]
        public async Task OneAlbumUnderTwoArtists_WithNoTrackNumbersToCount_IsLeftAsItWas()
        {
            for (var part = 1; part <= 3; part++)
            {
                await Audio($"Collected Stories/Chekhov {part:00}.mp3", 1800, "Collected Stories", "Anton Chekhov");
                await Audio($"Collected Stories/Carver {part:00}.mp3", 1800, "Collected Stories", "Raymond Carver");
            }

            Assert.Equal(2, (await Scan()).Count);
        }

        [Fact]
        public async Task ALoneFileLongerThanAnyPart_IsAnotherBook()
        {
            await GivenMarker();
            await Audio($"{Marker}/Seizure.mp3", 11 * 3600.0);

            var books = await Scan();

            Assert.Equal(2, books.Count);
            Assert.Contains(books, book => book.AudioFileCount == 29);
            Assert.Contains(books, book => book.AudioFileCount == 1);
        }

        [Fact]
        public async Task AFileThatCouldNotBeRead_IsNotFoldedIntoTheGoodBookBesideIt()
        {
            // "[Mega 05] Murder Island": eleven good parts and an empty file under an older name.
            await GivenMarker();
            await Audio($"{Marker}/Robin Cook - Marker (2) - 12.mp3", 0, readable: false);

            var books = await Scan();

            Assert.Equal(2, books.Count);
            Assert.Equal(29, books.Max(book => book.AudioFileCount));
            Assert.Contains(books, book => book.AudioFileCount == 1 && book.Completeness == FoundBookCompleteness.Corrupt);
        }

        [Fact]
        public async Task BesideTwoRuns_ALoneFileBelongsToNeither()
        {
            const string folder = "Robin Cook - Jack Stapleton & Laurie Montgomery";
            for (var part = 1; part <= 3; part++)
            {
                await Audio($"{folder}/Marker {part:00}.mp3", 2200);
                await Audio($"{folder}/Crisis {part:00}.mp3", 2200);
            }

            await Audio($"{folder}/Epilogue.mp3", 600);

            Assert.Equal(3, (await Scan()).Count);
        }

        [Fact]
        public async Task ALoneFileWhoseOwnNameSaysMoreThanTheFolder_NamesItself()
        {
            for (var part = 1; part <= 3; part++)
            {
                await Audio($"Pack 2020/Brandon Sanderson - Elantris {part:00}.mp3", 2200);
            }

            await Audio("Pack 2020/Brandon Sanderson - The Hope of Elantris.mp3", 1500);

            var books = await Scan();

            Assert.Equal(2, books.Count);
            Assert.Contains(books, book => book.Title == "The Hope of Elantris");
        }

        [Fact]
        public async Task LooseFilesInTheWatchFolderItself_AreNeverPiecesOfTheRunBesideThem()
        {
            for (var part = 1; part <= 3; part++)
            {
                await Audio($"Marker {part:00}.mp3", 2200);
            }

            await Audio("Epilogue.mp3", 600);

            Assert.Equal(2, (await Scan()).Count);
        }

        private sealed class FakeProbe : IFoundBookProbe
        {
            public Dictionary<string, FoundBookProbeSnapshot> Tags { get; } = new(StringComparer.Ordinal);

            public Task<FoundBookProbeSnapshot> ProbeAsync(string path, CancellationToken cancellationToken = default) =>
                Task.FromResult(Tags.TryGetValue(path, out var snapshot) ? snapshot : FfprobeFoundBookProbe.Failed("not a real file"));
        }
    }
}
