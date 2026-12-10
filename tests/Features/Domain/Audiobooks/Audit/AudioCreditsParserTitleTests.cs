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
using Listenarr.Domain.Audiobooks.Audit;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Domain.Audiobooks.Audit
{
    /// <summary>
    /// Which words of an opening are the title. Every opening here is whisper's own,
    /// verbatim, from a row on the Found tab on 2026-12-10 whose title the parser had
    /// taken from the wrong phrase - "A novel", "Written", "18 Unabridged Stories",
    /// a publisher's whole flourish.
    /// </summary>
    [Trait("Name", "AudioCreditsParserTitleTests")]
    [Trait("Category", "Domain")]
    public sealed class AudioCreditsParserTitleTests : BaseTests
    {
        [Theory]
        // The kind of book stands between the title and "by".
        [InlineData("This is Audible.\nStrip. A novel. By Thomas Perry.\nNarrated by Michael Kremer.\nCopyright 2010 by Thomas Perry.", "Strip", "Thomas Perry")]
        [InlineData("Penguin Random House Audio presents The Sentinel,\na Jack Reacher novel by Lee Child and Andrew Child.\nRead for you by Scott Brick.", "The Sentinel", "Lee Child and Andrew Child")]
        [InlineData("This is Audible.\nPenguin Random House Audio presents\nNot a Drill, a Jack Reacher short story by Lee Child\nRead for you by Dick Hill", "Not a Drill", "Lee Child")]
        [InlineData("\"Hercule Poirot's Flat\" was a set of four-part books. The first one was a\nThe Labours of Hercules. Twelve Hercule Poirot Mysteries by Agatha Christie. Read by Hugh\nFraser. This is complete and unabridged.", "The Labours of Hercules", "Agatha Christie")]
        // A publisher's flourish in front, and the kind of book behind.
        [InlineData("The Audio Partners Publishing Corporation is pleased to present Dead Man's Mirror by Agatha Christie, read by Hugh Fraser.\nThis is Complete and Unabridged, an Audio Editions Mystery Master.", "Dead Man's Mirror", "Agatha Christie")]
        [InlineData("The Audio Partners Publishing Corporation is pleased to present \"The Clocks, a Hercule Poirot Mystery\" by Agatha Christie.\nRead by Robin Bailey.", "The Clocks", "Agatha Christie")]
        [InlineData("The Audio Partners Publishing Corporation is pleased to present Poirot's Early Cases,\n18 Unabridged Stories, by Agatha Christie. Read by David Suchet and Hugh Fraser. This\ncollection is complete and unabridged.", "Poirot's Early Cases", "Agatha Christie")]
        [InlineData("William Morrow and Harper Audio present 'Murder in Paradise - 13 Mysteries from the Travels of Hercule Poirot' by Agatha Christie, performed by David Suchet, with stories taken from Poirot's early cases.", "Murder in Paradise", "Agatha Christie")]
        [InlineData(">> Blackstone Audio presents March to the Sea by David Webber and John Ringo.\n>> For Uncle Steve Griswold, USMC.", "March to the Sea", "David Webber and John Ringo")]
        // "Written by" on a line of its own, with the series on the line above it.
        [InlineData("\"The Enlightened.\"\nMind Dimensions Book III.\nWritten by Dima Zales.\nNarrated by Roberto Scarlato.\n[BLANK_AUDIO]", "The Enlightened", "Dima Zales")]
        [InlineData("This is Audible.\nPodium Publishing presents Meltdown, Book 2 of the Breakers series.\nWritten by Edward W. Robertson. Read by Ray Chase.\nPart 1. Panhandler Redux", "Meltdown", "Edward W. Robertson")]
        [InlineData("This is Audible.\nPodium Publishing Presents Knife Point, Book 3 of the Breakers Series\nWritten by Edward W. Robertson Read by Ray Chase\nPart 1 Feral", "Knife Point", "Edward W. Robertson")]
        [InlineData("This is Nowhere Like This A Harley Cole Mystery, Book 4.\nWritten by Kate Bold.\nNarrated by Reagan Tankersley.\n[BLANK_AUDIO]", "Nowhere Like This", "Kate Bold")]
        [InlineData("Podium Publishing Presents Star Shroud Book 1 of the Ascension Series\nWritten by Ken Lozito Performed by Jeff Hays\nChapter 1 Fort Meade, Maryland, 1986", "Star Shroud", "Ken Lozito")]
        [InlineData("(soft music)\nHachette Audio presents,\n\"After the Crown, The Andranon Wars Book Two,\"\nwritten by K.B. Wagers, read by Angell Masters.\nTo mom and dad.", "After the Crown", "K.B. Wagers")]
        // A cassette rip.
        [InlineData("This book contains up to four sides per cassette.\nSide one, Guardians of the West, book one of the Malorian by David Eddings.\nCopyright 1987 by David Eddings.", "Guardians of the West", "David Eddings")]
        public void TheTitleIsTheBooksName_NotWhatKindOfBookItIs(string opening, string title, string author)
        {
            var credits = AudioCreditsParser.Parse(opening);

            Assert.Equal(title, credits.Title);
            Assert.Equal(author, credits.Author);
        }

        [Theory]
        [InlineData("The Labours of Hercules. Twelve Hercule Poirot Mysteries by Agatha Christie. Read by Hugh\nFraser. This is complete and unabridged.", "Hugh Fraser")]
        [InlineData("Harper Audio presents The Doomsday Key,\na Sigma Force novel by James Rollins performed by Peter J.\nFernandez, copyright 2009 by James Czajkowski.", "Peter J. Fernandez")]
        // Two whole words before the break are a whole name; the next line is the story.
        [InlineData("The Midwich Cuckoos by John Wyndham. Read by Garrick Hagon\nThey looked out across the green.", "Garrick Hagon")]
        public void ANarratorsNameBrokenAcrossTwoLines_IsOneName_AndTheStoryIsNotPartOfIt(string opening, string narrator) =>
            Assert.Equal(narrator, AudioCreditsParser.Parse(opening).Narrator);

        [Fact]
        public void TheDoomsdayKey_IsCalledThat()
        {
            var credits = AudioCreditsParser.Parse(
                "Harper Audio presents The Doomsday Key,\na Sigma Force novel by James Rollins performed by Peter J.\nFernandez, copyright 2009 by James Czajkowski.");

            Assert.Equal("The Doomsday Key", credits.Title);
            Assert.Equal("James Rollins", credits.Author);
        }

        [Fact]
        public void PublishedByArrangement_CreditsNobody()
        {
            // Row 5381: no opening credits at all, and this in the closing. It went on the
            // row as a book called "This unabridged recording was published" by "Arrangement",
            // which the judge then read as the recording naming a different book.
            var credits = AudioCreditsParser.Parse(
                "1. Daniel Milliken looked down at the thirteenth corpse."
                + AudioAuditTranscript.ClosingMarker
                + "This unabridged recording was published by Arrangement with the author.");

            Assert.Null(credits.Author);
            Assert.Null(credits.Title);
        }

        [Theory]
        // Titles that end in a word the rules above look for, and are still titles.
        [InlineData("Hachette Audio presents A Christmas Story by Jean Shepherd, read by Dick Cavett.", "A Christmas Story")]
        [InlineData("This is Audible. The Graveyard Book by Neil Gaiman. Read by the author.", "The Graveyard Book")]
        [InlineData("Random House Audio presents Twelve Stories and a Dream by H. G. Wells.", "Twelve Stories and a Dream")]
        public void ATitleThatIsItselfAKindOfBook_IsLeftAlone(string opening, string title) =>
            Assert.Equal(title, AudioCreditsParser.Parse(opening).Title);
    }
}
