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
using Listenarr.Application.FoundBooks.Services;
using Listenarr.Domain.Audiobooks.Audit;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Application.FoundBooks
{
    /// <summary>
    /// Which of several catalogue entries with one title and one author the files are.
    /// The lengths are the catalogue's for Ender's Shadow, the book the audit's own
    /// edition rule was measured on: the library's copy runs 386 minutes.
    /// </summary>
    [Trait("Name", "FoundBookEditionChoiceTests")]
    [Trait("Category", "FoundBooks")]
    public sealed class FoundBookEditionChoiceTests : BaseTests
    {
        private static EditionCandidate Edition(string asin, int minutes, params string[] narrators) =>
            new(asin, "Ender's Shadow", narrators, null, minutes);

        private static readonly EditionCandidate Unabridged = Edition("B002V5CVQW", 942, "Scott Brick", "Gabrielle de Cuir");
        private static readonly EditionCandidate Abridged = Edition("B0000547HR", 374, "Michael Gross");

        [Fact]
        public void TheEditionTheFilesRunTo_IsChosen_NotTheFirstThatAgreesOnTheTitle()
        {
            var chosen = FoundBookCatalogueMatcher.ChooseEdition([Unabridged, Abridged], 386 * 60, null);

            Assert.Equal(Abridged.Id, chosen);
        }

        [Fact]
        public void TwoEditionsThatRunAlike_AreToldApartByTheNarratorHeard_AndNotAtAllWithoutOne()
        {
            var another = Edition("B00ANOTHER1", 380, "Stefan Rudnicki");

            Assert.Equal(another.Id, FoundBookCatalogueMatcher.ChooseEdition([Unabridged, Abridged, another], 386 * 60, "Stefan Rudnicki"));
            Assert.Null(FoundBookCatalogueMatcher.ChooseEdition([Unabridged, Abridged, another], 386 * 60, null));
        }

        [Fact]
        public void LengthAndVoicePointingAtDifferentEditions_ChooseNeither()
        {
            // The files run to the abridgement, and the narrator heard reads the other.
            Assert.Null(FoundBookCatalogueMatcher.ChooseEdition([Unabridged, Abridged], 386 * 60, "Scott Brick"));
        }

        [Theory]
        // Tags drop the apostrophe the catalogue keeps; they are one title.
        [InlineData("Hells Faire", "Hell's Faire")]
        [InlineData("Callys War", "Cally’s War")]
        [InlineData("Enders Shadow (Unabridged)", "Ender's Shadow")]
        public void AnApostropheIsPartOfItsWord_WhenTitlesAreCompared(string tagged, string catalogued) =>
            Assert.Equal(FoundBookLibraryMatcher.TitleKey(catalogued), FoundBookLibraryMatcher.TitleKey(tagged));

        [Fact]
        public void NothingNearTheFilesLength_ChoosesNothing_AndNeitherDoesALoneEntry()
        {
            // A cassette-era rip no catalogue lists must not be snapped onto the nearest.
            Assert.Null(FoundBookCatalogueMatcher.ChooseEdition([Unabridged, Abridged], 610 * 60, null));
            Assert.Null(FoundBookCatalogueMatcher.ChooseEdition([Abridged], 386 * 60, null));
            Assert.Null(FoundBookCatalogueMatcher.ChooseEdition([Unabridged, Abridged], 0, null));
        }
    }
}
