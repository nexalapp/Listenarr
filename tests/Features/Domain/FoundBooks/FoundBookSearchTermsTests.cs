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
    /// What the catalogue is asked for a found book. Every tag here is one a row in the
    /// watch folder carried on 2026-12-09, when the automatic match considered 122 rows
    /// and matched none.
    /// </summary>
    [Trait("Name", "FoundBookSearchTermsTests")]
    [Trait("Category", "Domain")]
    public sealed class FoundBookSearchTermsTests : BaseTests
    {
        private static IEnumerable<string> Titles(string title, string? author = "Terry Pratchett", string? heard = null) =>
            FoundBookSearchTerms.For(title, author, heard).Select(term => term.Title);

        [Theory]
        // A shelf code or a series and its number, then the title.
        [InlineData("DW07 - Pyramids", "Pyramids")]
        [InlineData("DW15 - Men at Arms", "Men at Arms")]
        [InlineData("SF-06 The Doomsday Key", "The Doomsday Key")]
        [InlineData("Jack Reacher #18.5 - Not a Drill (2014)", "Not a Drill")]
        [InlineData("Jack Reacher Short Story #05 - High Heat (2013)", "High Heat")]
        [InlineData("Empire of Man 3 - March to the Sea", "March to the Sea")]
        [InlineData("NYPD Negotiators #03 - Lockdown (2024)", "Lockdown")]
        [InlineData("Evan Smoak 02 - The Nowhere Man", "The Nowhere Man")]
        [InlineData("Mercer 2 - Charon's Landing", "Charon's Landing")]
        public void ALabelInFrontOfTheTitle_IsAskedWith_AndThenWithout(string tag, string title)
        {
            var asked = Titles(tag).ToList();

            Assert.Contains(title, asked);
            // The tag as it stands is still asked first: it is sometimes the title.
            Assert.NotEqual(title, asked[0]);
        }

        [Theory]
        [InlineData("The Lost Power [MP3]", "The Lost Power")]
        [InlineData("Marker (Unabridged)", "Marker")]
        [InlineData("A Hymn Before Battle {Marc Vietor}", "A Hymn Before Battle")]
        [InlineData("Robert.Crais.-.The.Sentry", "Robert Crais - The Sentry")]
        public void ARippersNotes_AreNeverAskedFor(string tag, string first) =>
            Assert.Equal(first, Titles(tag, "Robert Crais").First());

        [Fact]
        public void TheAuthorsOwnNameInFrontOfTheTitle_ComesOff()
        {
            Assert.Contains("The Sentry", Titles("Robert.Crais.-.The.Sentry", "Robert Crais"));
        }

        [Fact]
        public void ASubtitle_IsLeftOffTheLastQuestion()
        {
            Assert.Contains(
                "The Ghost and the Poltergeist",
                Titles("The Ghost and the Poltergeist: Haunting Danielle, Book 3", "Bobbi Holmes, Anna J. McIntyre"));
        }

        [Theory]
        // Titles that open on a number, or on a word and a number, are titles.
        [InlineData("Fahrenheit 451")]
        [InlineData("MI5 and Me")]
        [InlineData("B52 Bomber Down")]
        [InlineData("Bedlam's Bard 01")]
        [InlineData("Catch-22")]
        public void ATitleThatMerelyHoldsANumber_IsAskedAsItIs(string title)
        {
            Assert.Equal([title], Titles(title));
        }

        [Theory]
        [InlineData("Read by Dick Hill", null)]
        [InlineData("Narrated by Meghan Kelly", null)]
        [InlineData("David Weber & John Ringo", "David Weber")]
        [InlineData("Bobbi Holmes, Anna J. McIntyre", "Bobbi Holmes")]
        [InlineData("Lee Child and Andrew Child", "Lee Child")]
        [InlineData("Terry Pratchett", "Terry Pratchett")]
        public void TheAuthorAskedBy_IsOneName_AndNeverTheReader(string tag, string? asked) =>
            Assert.Equal(asked, FoundBookSearchTerms.Author(tag));

        [Fact]
        public void WhatTheRecordingSaid_IsAskedAfterTheTags_UnderTheAuthorItNamed()
        {
            var terms = FoundBookSearchTerms.For("Jack Reacher #18.5 - Not a Drill (2014)", "Read by Dick Hill", "Not a Drill, a Jack Reacher Story", "Lee Child");

            // The reader's credit is no author, so the one the recording named is asked by.
            Assert.All(terms, term => Assert.Equal("Lee Child", term.Author));
            var heard = terms.Where(term => term.FromCredits).Select(term => term.Title).ToList();
            Assert.Equal(["Not a Drill, a Jack Reacher Story"], heard);
            Assert.False(terms[0].FromCredits);
        }

        [Fact]
        public void WhatWasHeard_IsAskedUnderTheAuthorTheTagsSpell_NotTheOneTheTranscriberDid()
        {
            // "Revenger Book 2" by Alastair Reynolds; whisper heard "Alistair Reynolds".
            var heard = FoundBookSearchTerms.For("Revenger Book 2", "Alastair Reynolds", "Shadow Captain, The Second Book of Revenger", "Alistair Reynolds")
                .Where(term => term.FromCredits)
                .ToList();

            Assert.Contains(heard, term => term.Title == "Shadow Captain");
            Assert.All(heard, term => Assert.Equal("Alastair Reynolds", term.Author));
        }

        [Fact]
        public void TheNarratorInTheAuthorTag_Unlabelled_IsNotAskedByAsTheAuthor()
        {
            // Row 5325: "Jack Reacher Short Story #01", author tag "Kerry Shale", and the
            // recording says "Second Son by Lee Child, read by Kerry Shale".
            var terms = FoundBookSearchTerms.For("Jack Reacher Short Story #01", "Kerry Shale", "Second Son", "Lee Child", "Kerry Shale");

            Assert.All(terms, term => Assert.Equal("Lee Child", term.Author));
            Assert.Contains(terms, term => term.FromCredits && term.Title == "Second Son");
        }

        [Fact]
        public void WhenTheTagAndTheRecordingNameDifferentPeople_BothAreAskedBy()
        {
            // Row 5200: tagged "Mercedes Lackey, Ellen Guon"; the recording credits the co-author.
            var heard = FoundBookSearchTerms.For("Bedlam's Bard 03", "Mercedes Lackey, Ellen Guon", "Bedlam Boys", "Ellen Guan", "Angela Dawe")
                .Where(term => term.FromCredits)
                .ToList();

            Assert.Equal(["Mercedes Lackey", "Ellen Guan"], heard.Select(term => term.Author));
            Assert.All(heard, term => Assert.Equal("Bedlam Boys", term.Title));
        }

        [Theory]
        // What the credits parser returned for a title on three rows: an ident, and half a sentence.
        [InlineData("re Audio, a division of Recorded Books")]
        [InlineData(">> Blackstone Audio presents")]
        [InlineData("book one of the Van Ops series")]
        public void AnIdentOrHalfASentence_IsNotAskedFor(string heard) =>
            Assert.DoesNotContain(FoundBookSearchTerms.For("The Lost Power [MP3]", "Avanti Centrae", heard), term => term.FromCredits);

        [Fact]
        public void NoBookIsAskedAboutMoreThanAFewTimes()
        {
            var terms = FoundBookSearchTerms.For(
                "Jack Reacher #18.5 - Not a Drill: A Short Story (2014)", "Lee Child", "Not a Drill, a Jack Reacher Story", "Lee Child");

            Assert.True(terms.Count <= FoundBookSearchTerms.Most);
            Assert.Equal(terms.Count, terms.Select(term => term.Title).Distinct().Count());
        }
    }
}
