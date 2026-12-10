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
    /// Whether the files on a row are the edition they were matched to. The transcripts
    /// are what whisper returned for rows in the watch folder on 2026-12-09, verbatim,
    /// and the matches beside them are the ones those rows carried.
    /// </summary>
    [Trait("Name", "FoundBookIdentityJudgeTests")]
    [Trait("Category", "Domain")]
    public sealed class FoundBookIdentityJudgeTests : BaseTests
    {
        private const string ZeroNight =
            "Blackstone presents The Zero Night,\na Jonathan Stride novel by Brian Freeman.\nThis book is read by Joe Barrett.\n"
            + "For Marsha,\nwhich came out of the open door, the lady or the tiger?\nFrank Stockton.\n"
            + "One, the man with the briefcase sat on a bench in the drowning rain.";

        private const string SecondSon =
            "Random House Audio presents Second Son by Lee Child, read for you by Dick Hill.\n[BLANK_AUDIO]";

        private const string PlanetOfExile =
            "\"Planet of Exile\" by Ursula K. Le Guin.\nCopyright 1966 by Ursula K. Le Guin.\nNarrated by Patricia Redding LeClair.\n"
            + "This book was originally created for audio cassette playback.\nAny announcements concerning cassettes do not apply to this recording.";

        private static readonly FoundBookClaim TheZeroNight =
            new("B0BSNZZG2V", "The Zero Night", ["Brian Freeman"], ["Joe Barrett"], 37395);

        private static FoundBookEvidence Files(string? title, string? author, double seconds, string? transcript = null, string? asin = null) =>
            new(title, author, asin, seconds, transcript);

        private static FoundBookCheck Check(FoundBookIdentityVerdict verdict, string key) =>
            Assert.Single(verdict.Checks, check => check.Key == key);

        [Fact]
        public void NamesAlone_AreAMatchNobodyHasConfirmed()
        {
            var verdict = FoundBookIdentityJudge.Judge(
                Files("The Zero Night: A Jonathan Stride Novel, Book 11", "Brian Freeman", 37395),
                TheZeroNight with { RuntimeSeconds = null });

            Assert.Equal(FoundBookStanding.Unconfirmed, verdict.Standing);
            Assert.InRange(verdict.Confidence, 0.5, 0.6);
            Assert.Equal(FoundBookCheckOutcome.Agrees, Check(verdict, FoundBookCheckKeys.Names).Outcome);
            Assert.Equal("Not listened to yet.", Check(verdict, FoundBookCheckKeys.Heard).Detail);
        }

        [Fact]
        public void NamesAndLengthTogether_AreLikely_AndTheRecordingSayingSoConfirmsIt()
        {
            var unheard = FoundBookIdentityJudge.Judge(
                Files("The Zero Night: A Jonathan Stride Novel, Book 11", "Brian Freeman", 37395), TheZeroNight);
            var heard = FoundBookIdentityJudge.Judge(
                Files("The Zero Night: A Jonathan Stride Novel, Book 11", "Brian Freeman", 37395, ZeroNight), TheZeroNight);

            Assert.Equal(FoundBookStanding.Likely, unheard.Standing);
            Assert.InRange(unheard.Confidence, 0.75, 0.8);

            Assert.Equal(FoundBookStanding.Confirmed, heard.Standing);
            Assert.True(heard.Confidence >= 0.95, $"confidence {heard.Confidence}");
            Assert.All(heard.Checks, check => Assert.Equal(FoundBookCheckOutcome.Agrees, check.Outcome));
            Assert.Contains("Joe Barrett", Check(heard, FoundBookCheckKeys.Narrator).Detail);
        }

        [Fact]
        public void TheRecordingNamingTheBook_CarriesARowWhoseFolderSaysNothing()
        {
            var verdict = FoundBookIdentityJudge.Judge(Files("a3f9c2d17b", null, 37395, ZeroNight), TheZeroNight);

            Assert.Equal(FoundBookStanding.Confirmed, verdict.Standing);
            Assert.True(verdict.Confidence >= 0.9, $"confidence {verdict.Confidence}");
            Assert.Equal(FoundBookCheckOutcome.Disagrees, Check(verdict, FoundBookCheckKeys.Names).Outcome);
        }

        [Fact]
        public void ARecordingThatNamesAnotherBook_IsAnotherBook_WhateverTheNamesSay()
        {
            // The right names and the right length, and the audio is something else.
            var verdict = FoundBookIdentityJudge.Judge(
                Files("Marker", "Robin Cook", 58080, ZeroNight),
                new FoundBookClaim("B002V0POTO", "Marker", ["Robin Cook"], ["George Guidall"], 58080));

            Assert.Equal(FoundBookStanding.DifferentBook, verdict.Standing);
            Assert.True(verdict.Confidence <= FoundBookIdentityJudge.DifferentBookCeiling);
            // The audit's own sentence: what the recording called itself, and whose it said it was.
            Assert.Contains("Brian Freeman", Check(verdict, FoundBookCheckKeys.Heard).Detail);
            Assert.Contains("not as", Check(verdict, FoundBookCheckKeys.Heard).Detail);
        }

        [Theory]
        // Matched to the collection the piece appears in: the author is heard, the title is another.
        [InlineData(SecondSon, "Second Son", "Lee Child", 5270, "Three Jack Reacher Novellas (with Bonus Jack Reacher's Rules)", 21600, "Second Son")]
        [InlineData(PlanetOfExile, "Planet of Exile", "Ursula K. Le Guin", 17757, "Worlds of Exile and Illusion", 61200, "Planet of Exile")]
        public void TheAuthorHeardUnderAnotherTitle_IsNotConfirmation(
            string transcript, string title, string author, double seconds, string matchedTitle, double matchedSeconds, string announced)
        {
            var verdict = FoundBookIdentityJudge.Judge(
                Files(title, author, seconds, transcript),
                new FoundBookClaim("B000000000", matchedTitle, [author], [], matchedSeconds));

            Assert.NotEqual(FoundBookStanding.Confirmed, verdict.Standing);
            Assert.NotEqual(FoundBookStanding.Likely, verdict.Standing);
            var heard = Check(verdict, FoundBookCheckKeys.Heard);
            Assert.Equal(FoundBookCheckOutcome.Disagrees, heard.Outcome);
            Assert.Contains(announced, heard.Detail);
            Assert.Equal(FoundBookCheckOutcome.Disagrees, Check(verdict, FoundBookCheckKeys.Length).Outcome);
        }

        [Fact]
        public void MostOfATitleReadAloud_DoesNotConfirmAnotherWritersBook()
        {
            // Row 5397, verbatim: a cassette side of Christie's "Ten Little Indians", for
            // which the catalogue's nearest guess was "Five Little Indians" by Michelle
            // Good. Two words of three were heard, and the row read "Confirmed".
            const string heard =
                "Side Eight. Ten Little Indians.\nThe hall was dim in the dying light. Ferer, the little Indian clasped in her hand began\n"
                + "to mount the stairs. Slowly, because her legs were suddenly very tired, one little Indian\nboy left all alone. How did it end?";

            var verdict = FoundBookIdentityJudge.Judge(
                Files("Ten Little Indians", "Agatha Christie", 2725, heard),
                new FoundBookClaim("1443462446", "Five Little Indians", ["Michelle Good"], ["Kyla Garcia"], 38040));

            Assert.Equal(FoundBookStanding.Unconfirmed, verdict.Standing);
            Assert.True(verdict.Confidence < 0.3, $"confidence {verdict.Confidence}");
            Assert.Equal(FoundBookCheckOutcome.Disagrees, Check(verdict, FoundBookCheckKeys.Names).Outcome);
            Assert.NotEqual(FoundBookCheckOutcome.Agrees, Check(verdict, FoundBookCheckKeys.Heard).Outcome);
        }

        [Fact]
        public void ARecordingThatCreditsSomeoneElse_CountsAgainstTheMatch()
        {
            var verdict = FoundBookIdentityJudge.Judge(
                Files("Fire Season", "David Weber", 34065, "Fire Season, by Sara Driscoll. Read by Meghan Kelly."),
                new FoundBookClaim("B009K8SEHO", "Fire Season at Dawn", ["Jane Lindskold"], [], 34020));

            var heard = Check(verdict, FoundBookCheckKeys.Heard);
            Assert.Equal(FoundBookCheckOutcome.Disagrees, heard.Outcome);
            Assert.Contains("Sara Driscoll", heard.Detail);
            Assert.NotEqual(FoundBookStanding.Confirmed, verdict.Standing);
        }

        [Fact]
        public void ABookByTwoPeople_AgreesWithFilesTaggedWithEitherOfThem()
        {
            // Row 5461: "Star Kingdom 2 - Fire Season" by David Weber; the catalogue lists Jane Lindskold first.
            var verdict = FoundBookIdentityJudge.Judge(
                Files("Star Kingdom 2 - Fire Season", "David Weber", 34065),
                new FoundBookClaim("B009K8SEHO", "Fire Season", ["Jane Lindskold", "David Weber"], ["Khristine Hvam"], 34020));

            Assert.Equal(FoundBookCheckOutcome.Agrees, Check(verdict, FoundBookCheckKeys.Names).Outcome);
            Assert.Equal(FoundBookStanding.Likely, verdict.Standing);
        }

        [Theory]
        // Rows whose names are the edition's once what is not the title is set aside.
        [InlineData("Gate Lord 03", "Gate Lord 3: Reborn Elemental God", "Dante King")]
        [InlineData("BBC Radio Drama Collection {Alex Jennings, Anton Lesser, Full Cast}", "Terry Pratchett: BBC Radio Drama Collection", "Terry Pratchett")]
        [InlineData("The Lost Power [MP3]", "VanOps: The Lost Power", "Avanti Centrae")]
        [InlineData("Hells Faire", "Hell's Faire", "John Ringo")]
        [InlineData("DW07 - Pyramids", "Pyramids", "Terry Pratchett")]
        // A shelf label on one end and the catalogue's own subtitle on the other.
        [InlineData("Jack Reacher 16.5 - Deep Down", "Deep Down (A Jack Reacher short story)", "Lee Child")]
        [InlineData("Jack Reacher Short Story #05 - High Heat (2013)", "High Heat: (A Jack Reacher Novella)", "Lee Child")]
        public void TheSameTitleWrittenAnotherWay_Agrees(string filed, string catalogued, string author)
        {
            var verdict = FoundBookIdentityJudge.Judge(Files(filed, author, 36000), new FoundBookClaim("B000000000", catalogued, [author], [], null));

            Assert.Equal(FoundBookCheckOutcome.Agrees, Check(verdict, FoundBookCheckKeys.Names).Outcome);
        }

        [Fact]
        public void AnAuthorWrittenDownBySound_IsStillHeard_AndAnEditionNoteIsNotListenedFor()
        {
            // Row 5867, verbatim. The book is "Titan (2nd Edition)" by Jez Cajiao: the
            // transcriber wrote "Cagio", and nobody reads "(2nd Edition)" aloud. The row
            // read "Unconfirmed" with the title half heard and the author not at all.
            const string heard = "Titan, by Jez Cagio.\nNarrated by Wayne Mitchell.\nPrologue\n\"What?\" Snarlbarbaratus, Lord of Hemnal, as he spun on the unfortunate victim of his\neye on the world.";

            var verdict = FoundBookIdentityJudge.Judge(
                Files("Underverse 03", "Jez Cajiao", 79149, heard),
                new FoundBookClaim("B0C5S7XKDP", "Titan (2nd Edition)", ["Jez Cajiao"], ["Wayne Mitchell"], 79380));

            Assert.Equal(FoundBookStanding.Confirmed, verdict.Standing);
            Assert.Equal("The recording names the title and the author.", Check(verdict, FoundBookCheckKeys.Heard).Detail);
            Assert.Equal(FoundBookCheckOutcome.Agrees, Check(verdict, FoundBookCheckKeys.Narrator).Outcome);
        }

        [Theory]
        // Row 5365, verbatim: every other check agreed and the row read "Matched, 93%",
        // because the catalogue's title carries a series nobody reads aloud.
        [InlineData(
            "\"Blood Money, a Novel\" by Thomas Perry\nNarrated by Joyce Bean\nCopyright 1999 by Thomas Perry",
            "Blood Money", "Blood Money: Jane Whitefield, Book 5", "Thomas Perry", "Joyce Bean")]
        // Row 6413, verbatim.
        [InlineData(
            "Royal Guard Publishing presents, Gate Lord 3, written by Dante King and Ryan Vermont,\nnarrated by Lucas Troy and Eliza Nix.\nThanks.",
            "Gate Lord 03", "Gate Lord 3: Reborn Elemental God", "Dante King", "Lucas Troy")]
        public void ATitleAnnouncedUnderTheNameItGoesBy_IsHeard_WhateverTheCatalogueHangsOnIt(
            string heard, string filed, string catalogued, string author, string narrator)
        {
            var verdict = FoundBookIdentityJudge.Judge(
                Files(filed, author, 36000, heard), new FoundBookClaim("B000000000", catalogued, [author], [narrator], 36000));

            Assert.Equal(FoundBookStanding.Confirmed, verdict.Standing);
            Assert.True(verdict.Confidence >= 0.97, $"confidence {verdict.Confidence}");
            Assert.All(verdict.Checks, check => Assert.Equal(FoundBookCheckOutcome.Agrees, check.Outcome));
        }

        [Fact]
        public void TheNameItGoesBy_AnnouncedWithoutItsAuthor_IsNotCalledAnotherBook()
        {
            // The author's name mangled past recognising, and the title plain as day.
            var verdict = FoundBookIdentityJudge.Judge(
                Files("Blood Money", "Thomas Perry", 36000, "Blood Money, by Tomas Peary. Narrated by Joyce Bean. Chapter one. The house on the hill had been empty since March."),
                new FoundBookClaim("B000000000", "Blood Money: Jane Whitefield, Book 5", ["Thomas Perry"], ["Joyce Bean"], 36000));

            Assert.NotEqual(FoundBookStanding.DifferentBook, verdict.Standing);
            Assert.Equal(FoundBookCheckOutcome.Agrees, Check(verdict, FoundBookCheckKeys.Heard).Outcome);
        }

        [Theory]
        // Row 5703, verbatim: the authors and the reader, and never the title.
        [InlineData("James Patterson and Maxine Petro. Read by Peter Herman.\n[Music]\nThis is Audible.\nTo Suzy and John, Brendan and Jack.\nPrologue.\nYou're dead, Jack.", "Private")]
        // A one-word name is in the prose of half the books ever written; said in passing is not announced.
        [InlineData("By James Patterson and Maxine Paetro. Read by Peter Hermann.\nJack Morgan ran the best private investigation firm in Los Angeles.", "Private: #1 Suspect")]
        public void TheAuthorAlone_IsHalfAHearing_AndIsNotShownAsATick(string heard, string catalogued)
        {
            var verdict = FoundBookIdentityJudge.Judge(
                Files("Private", "James Patterson", 36000, heard),
                new FoundBookClaim("B000000000", catalogued, ["James Patterson", "Maxine Paetro"], ["Peter Hermann"], 36000));

            Assert.Equal(FoundBookCheckOutcome.Partly, Check(verdict, FoundBookCheckKeys.Heard).Outcome);
            Assert.Equal(FoundBookStanding.Likely, verdict.Standing);
        }

        [Fact]
        public void TheFirstVolumeAnnouncingItself_DoesNotConfirmTheOmnibus()
        {
            // Row 7687: files called "Astral Odyssey", matched to the omnibus of the series.
            var verdict = FoundBookIdentityJudge.Judge(
                Files("Astral Odyssey", "Nick Adams", 9 * 3600, "Astral Odyssey, by Nick Adams. Narrated by Luke Daniels."),
                new FoundBookClaim("B000000000", "Astral Odyssey: The Complete Omnibus", ["Nick Adams"], ["Luke Daniels"], 40 * 3600));

            Assert.NotEqual(FoundBookStanding.Confirmed, verdict.Standing);
            Assert.Equal(FoundBookCheckOutcome.Disagrees, Check(verdict, FoundBookCheckKeys.Length).Outcome);
        }

        [Theory]
        // Whisper's marks for a window with no speech in it.
        [InlineData("[BLANK_AUDIO]")]
        [InlineData("(music)")]
        [InlineData(" [Music]\n [Music]")]
        public void HearingNothing_IsNotAStrike(string transcript)
        {
            var unheard = FoundBookIdentityJudge.Judge(Files("The Zero Night", "Brian Freeman", 37395), TheZeroNight);
            var silent = FoundBookIdentityJudge.Judge(Files("The Zero Night", "Brian Freeman", 37395, transcript), TheZeroNight);

            Assert.Equal(unheard.Confidence, silent.Confidence);
            Assert.Equal(FoundBookStanding.Likely, silent.Standing);
            Assert.Equal(FoundBookCheckOutcome.Unknown, Check(silent, FoundBookCheckKeys.Heard).Outcome);
        }

        [Fact]
        public void AnotherLengthOrAnotherReader_IsTheBookInAnotherEdition()
        {
            var abridged = FoundBookIdentityJudge.Judge(
                Files("The Zero Night", "Brian Freeman", 37395 / 2.0, ZeroNight), TheZeroNight);
            var otherReader = FoundBookIdentityJudge.Judge(
                Files("The Zero Night", "Brian Freeman", 37395, ZeroNight), TheZeroNight with { Narrators = ["Scott Brick"] });

            Assert.Equal(FoundBookCheckOutcome.Disagrees, Check(abridged, FoundBookCheckKeys.Length).Outcome);
            Assert.Contains("another edition", Check(abridged, FoundBookCheckKeys.Length).Detail);
            Assert.InRange(abridged.Confidence, 0.7, 0.8);

            Assert.Equal(FoundBookCheckOutcome.Disagrees, Check(otherReader, FoundBookCheckKeys.Narrator).Outcome);
            Assert.Contains("Scott Brick", Check(otherReader, FoundBookCheckKeys.Narrator).Detail);
            Assert.InRange(otherReader.Confidence, 0.7, 0.8);
        }

        [Fact]
        public void ALabelInFrontOfTheTitle_AndTheReaderInTheAuthorsPlace_AreNotHeldAgainstTheMatch()
        {
            // "NYPD Negotiators #03 - Lockdown (2024)", author tag "Read by Meghan Kelly".
            var verdict = FoundBookIdentityJudge.Judge(
                Files("NYPD Negotiators #03 - Lockdown (2024)", "Read by Meghan Kelly", 36000),
                new FoundBookClaim("B0CXLOCKDN", "Lockdown", ["Sara Driscoll"], ["Meghan Kelly"], 36000));

            var names = Check(verdict, FoundBookCheckKeys.Names);
            Assert.Equal(FoundBookCheckOutcome.Agrees, names.Outcome);
            Assert.DoesNotContain("Read by", names.Detail);
        }

        [Fact]
        public void TheEditionsNarratorInTheAuthorTag_IsNotADisagreementAboutWhoWroteIt()
        {
            // Row 5338 once matched to the UK edition: author tag "Kerry Shale", who reads it.
            var verdict = FoundBookIdentityJudge.Judge(
                Files("Deep Down", "Kerry Shale", 79 * 60),
                new FoundBookClaim("B008MMBTEY", "Deep Down (A Jack Reacher short story)", ["Lee Child"], ["Kerry Shale"], 79 * 60));

            var names = Check(verdict, FoundBookCheckKeys.Names);
            Assert.Equal(FoundBookCheckOutcome.Agrees, names.Outcome);
            Assert.DoesNotContain("Kerry Shale", names.Detail);
        }

        [Fact]
        public void AnAuthorWhoReadsTheirOwnBook_IsStillItsAuthor()
        {
            var verdict = FoundBookIdentityJudge.Judge(
                Files("Wool", "Hugh Howey", 36000), new FoundBookClaim("B00ABCDEF1", "Wool", ["Hugh Howey"], ["Hugh Howey"], 36000));

            Assert.Contains("by Hugh Howey", Check(verdict, FoundBookCheckKeys.Names).Detail);
        }

        [Fact]
        public void TheEditionsOwnAsinInTheTags_IsNearlyEnoughByItself()
        {
            var verdict = FoundBookIdentityJudge.Judge(
                Files("zn11", null, 0, asin: "b0bsnzzg2v"), TheZeroNight);

            Assert.Equal(FoundBookStanding.Likely, verdict.Standing);
            Assert.Equal(0.9, verdict.Confidence);
            Assert.Contains("ASIN", Check(verdict, FoundBookCheckKeys.Names).Detail);
        }
    }
}
