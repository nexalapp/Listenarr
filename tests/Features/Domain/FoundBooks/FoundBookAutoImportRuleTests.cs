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
    /// <summary>The two rules a found book can be imported without asking by, and the length that decides both.</summary>
    [Trait("Name", "FoundBookAutoImportRuleTests")]
    [Trait("Category", "Domain")]
    public sealed class FoundBookAutoImportRuleTests : BaseTests
    {
        private static readonly IReadOnlySet<string> All = FoundBookAutoImportGate.Required(null);

        private static FoundBook Row(FoundBookCompleteness completeness = FoundBookCompleteness.Complete) => new()
        {
            State = FoundBookState.Pending,
            LibraryStatus = FoundBookLibraryStatus.New,
            Completeness = completeness,
            IdentityStanding = "confirmed"
        };

        private static Dictionary<string, string> Outcomes(string names, string length, string heard, string narrator) => new()
        {
            [FoundBookCheckKeys.Names] = names,
            [FoundBookCheckKeys.Length] = length,
            [FoundBookCheckKeys.Heard] = heard,
            [FoundBookCheckKeys.Narrator] = narrator
        };

        [Theory]
        // Length plus two, and the fourth not checked.
        [InlineData("agrees", "agrees", "agrees", "unknown", true)]
        [InlineData("agrees", "agrees", "unknown", "agrees", true)]
        // The tags go by a label; the recording and the length settle it.
        [InlineData("disagrees", "agrees", "agrees", "agrees", true)]
        // The recording names another reader or another title: not this recording.
        [InlineData("agrees", "agrees", "agrees", "disagrees", false)]
        [InlineData("agrees", "agrees", "disagrees", "agrees", false)]
        // Length is the one that must agree, and to 2%.
        [InlineData("agrees", "partly", "agrees", "agrees", false)]
        [InlineData("agrees", "disagrees", "agrees", "agrees", false)]
        // Only two agreeing.
        [InlineData("unknown", "agrees", "agrees", "unknown", false)]
        [InlineData("agrees", "agrees", "partly", "unknown", false)]
        public void LengthPlusTwo(string names, string length, string heard, string narrator, bool imported) =>
            Assert.Equal(imported, FoundBookAutoImportGate.WhyNot(Row(), Outcomes(names, length, heard, narrator), All, FoundBookAutoImportGate.LengthPlusTwo) == null);

        [Fact]
        public void EveryNamedCheck_StillWantsAllFour()
        {
            Assert.Null(FoundBookAutoImportGate.WhyNot(Row(), Outcomes("agrees", "agrees", "agrees", "agrees"), All));
            Assert.NotNull(FoundBookAutoImportGate.WhyNot(Row(), Outcomes("agrees", "agrees", "agrees", "unknown"), All));
        }

        [Theory]
        [InlineData(FoundBookAutoImportGate.EveryNamedCheck)]
        [InlineData(FoundBookAutoImportGate.LengthPlusTwo)]
        public void FilesRunningToTheEditionsLength_AreComplete_ThoughTheirNumberingCouldNotSaySo(string rule)
        {
            var outcomes = Outcomes("agrees", "agrees", "agrees", "agrees");

            Assert.Null(FoundBookAutoImportGate.WhyNot(Row(FoundBookCompleteness.Unknown), outcomes, All, rule));
            Assert.NotNull(FoundBookAutoImportGate.WhyNot(Row(FoundBookCompleteness.Incomplete), outcomes, All, rule));
            Assert.NotNull(FoundBookAutoImportGate.WhyNot(Row(FoundBookCompleteness.Unknown), Outcomes("agrees", "partly", "agrees", "agrees"), All, FoundBookAutoImportGate.LengthPlusTwo));
        }

        [Theory]
        [InlineData(FoundBookAutoImportGate.EveryNamedCheck)]
        [InlineData(FoundBookAutoImportGate.LengthPlusTwo)]
        public void ABookWithAnotherRecordingOnOffer_WaitsForAPerson(string rule) =>
            Assert.NotNull(FoundBookAutoImportGate.WhyNot(Row(), Outcomes("agrees", "agrees", "agrees", "agrees"), All, rule, otherRecordingOnOffer: true));

        [Theory]
        // Row 5219: Nigel Planer's Reaper Man, 502 minutes, against the full-cast edition's 534 - 6% off.
        [InlineData(502 * 60, 534 * 60, FoundBookCheckOutcome.Partly)]
        [InlineData(530 * 60, 534 * 60, FoundBookCheckOutcome.Agrees)]
        [InlineData(400 * 60, 534 * 60, FoundBookCheckOutcome.Disagrees)]
        public void LengthAgreesToTwoPercent_IsTheBookToEight_AndBeyondThatAnotherEdition(int files, int edition, FoundBookCheckOutcome expected)
        {
            var verdict = FoundBookIdentityJudge.Judge(
                new FoundBookEvidence("Reaper Man", "Terry Pratchett", null, files, null),
                new FoundBookClaim("B09LZ43N8W", "Reaper Man", ["Terry Pratchett"], ["Bill Nighy"], edition));

            Assert.Equal(expected, verdict.Checks.Single(c => c.Key == FoundBookCheckKeys.Length).Outcome);
        }
    }
}
