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
