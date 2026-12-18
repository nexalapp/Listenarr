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
    [Trait("Name", "RecordingAdoptionTests")]
    [Trait("Category", "Domain")]
    public sealed class RecordingAdoptionTests : BaseTests
    {
        // Verbatim closings from this library's transcripts.
        private const string SeaOfSilverLight =
            "Opening words.\n\n[closing]\nHer face suddenly seemed that of a young girl.\nSea of Silver Light, Otherland Volume 4, by Tad Williams. Read by Eric Sandvold, in the studios of Talking Book Publishers, Incorporated.";

        private const string Rimrunners =
            "Rim Runners by C.J. Cherry.\n\n[closing]\nHe said, shaking his head, \"Bernie outbid them.\"\nEnd of Rim Runners by C.J. Cherry.\nNarrated by Madeline Bezard in the studios of the American Printing House for the Blind,";

        // Huckleberry Finn: a whole sentence, but no credits, and the file holds the book twice.
        private const string ProseOnly =
            "Adventures of Huckleberry Finn.\n\n[closing]\nAnd so there ain't nothin' more to write about, and I am rotten glad of it.";

        [Fact]
        public void AnotherReadingOfTheBook_TakesTheNarratorHeardAndTheLengthMeasured()
        {
            // Sea of Silver Light: the record is George Newbern's 37.5h edition; the files are
            // Eric Sandvold's 46.1h reading for Talking Book Publishers.
            var plan = RecordingAdoption.Plan(
                AudioAuditVerdict.NarratorMismatch, "Eric Sandvold", SeaOfSilverLight, 46.1 * 3600, 2250);

            Assert.True(plan.Offered);
            Assert.Equal(["Eric Sandvold"], plan.Narrators);
            Assert.Equal(2766, plan.RuntimeMinutes);
        }

        [Fact]
        public void RightNarratorWrongEdition_TakesOnlyTheLength()
        {
            // Rimrunners: the full reading, filed under the 5.7h dramatized adaptation.
            var plan = RecordingAdoption.Plan(AudioAuditVerdict.Match, "Madeline Bezard", Rimrunners, 9.9 * 3600, 341);

            Assert.True(plan.Offered);
            Assert.Null(plan.Narrators);
            Assert.Equal(594, plan.RuntimeMinutes);
        }

        [Fact]
        public void ABookRecordedTwice_IsNotOffered()
        {
            // Dogs of War: credits at the end, but 35.5h against 17.8h - the book twice.
            var plan = RecordingAdoption.Plan(AudioAuditVerdict.Match, null, Rimrunners, 35.5 * 3600, 1068);

            Assert.False(plan.Offered);
            Assert.Contains("more than one book", plan.Reason);
        }

        [Fact]
        public void NoClosingCredits_IsNotOffered()
        {
            var plan = RecordingAdoption.Plan(AudioAuditVerdict.NarratorMismatch, "Patrick Fraley", ProseOnly, 12 * 3600, 600);

            Assert.False(plan.Offered);
            Assert.Contains("credits were not heard", plan.Reason);
        }

        [Theory]
        [InlineData(AudioAuditVerdict.Mismatch)]
        [InlineData(AudioAuditVerdict.Inconclusive)]
        [InlineData(AudioAuditVerdict.Incomplete)]
        [InlineData(AudioAuditVerdict.NotAudited)]
        public void ARecordingNotKnownToBeThisBook_IsNotOffered(AudioAuditVerdict verdict)
            => Assert.False(RecordingAdoption.Plan(verdict, "Eric Sandvold", SeaOfSilverLight, 46.1 * 3600, 2250).Offered);

        [Fact]
        public void ARecordAlreadyDescribingTheFiles_HasNothingToAdopt()
        {
            var plan = RecordingAdoption.Plan(AudioAuditVerdict.Match, "Madeline Bezard", Rimrunners, 9.9 * 3600, 600);

            Assert.False(plan.Offered);
            Assert.Contains("already describes", plan.Reason);
        }

        [Fact]
        public void ANarratorTheCreditsSpellOtherwise_IsLeftAlone()
        {
            // Girl, Taken: the opening heard "Valarie Falken", the credits say "Valerie Falcon".
            const string transcript =
                "Girl Taken, an Ella Dark Mystery Book 2.\n\n[closing]\nThis has been Girl Taken, an Ella Dark Mystery book two. Written by Blake Pierce, narrated by Valerie Falcon.";

            var plan = RecordingAdoption.Plan(AudioAuditVerdict.NarratorMismatch, "Valarie Falken", transcript, 9.7 * 3600, 456);

            Assert.True(plan.Offered);
            Assert.Null(plan.Narrators);
            Assert.Equal(582, plan.RuntimeMinutes);
            Assert.Contains("set the narrator by hand", plan.Reason);
        }

        [Fact]
        public void HeardNames_SplitsEveryWayReadersArrive()
            => Assert.Equal(
                ["Alex Perone", "Marissa Parness", "Ray Porter"],
                RecordingAdoption.HeardNames("Alex Perone, Marissa Parness and Ray Porter"));
    }
}
