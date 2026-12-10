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
using Listenarr.Application.FoundBooks.Services;
using Listenarr.Domain.Audiobooks.Audit;
using Listenarr.Domain.FoundBooks;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Application.FoundBooks
{
    /// <summary>What a row's match is taken to claim, and how the verdict on it is kept.</summary>
    [Trait("Name", "FoundBookIdentityServiceTests")]
    [Trait("Category", "FoundBooks")]
    public sealed class FoundBookIdentityServiceTests : BaseTests
    {
        private static Audiobook Record(string asin = "B002V0POTO") => new()
        {
            Id = 14678,
            Asin = asin,
            Title = "Marker",
            Authors = ["Robin Cook"],
            Narrators = ["George Guidall"],
            Runtime = 968
        };

        [Fact]
        public void ARowWithNoMatchAndNoRecord_ClaimsNothing_AndIsNotJudged()
        {
            var row = new FoundBook { DetectedTitle = "Marker", TotalDurationSeconds = 58080 };

            Assert.Null(FoundBookIdentityService.ClaimFor(row, null));
            Assert.Null(FoundBookIdentityService.Judge(row, null));
        }

        [Fact]
        public void TheLibraryRecordTheScanPairedTheFilesWith_SpeaksWhenNoEditionWasChosen()
        {
            var row = new FoundBook { DetectedTitle = "Marker", DetectedAuthor = "Robin Cook", TotalDurationSeconds = 57720 };

            var claim = FoundBookIdentityService.ClaimFor(row, Record())!;
            var verdict = FoundBookIdentityService.Judge(row, Record())!;

            Assert.Equal("Marker", claim.Title);
            Assert.Equal(968 * 60, claim.RuntimeSeconds);
            Assert.Equal(["George Guidall"], claim.Narrators);
            Assert.Equal(FoundBookStanding.Likely, verdict.Standing);
        }

        [Fact]
        public void TheChosenEditionSpeaksFirst_AndTheSameEditionInTheLibraryFillsItsGaps()
        {
            var row = new FoundBook
            {
                DetectedTitle = "Marker",
                TotalDurationSeconds = 57720,
                MatchAsin = "B002V0POTO",
                MatchTitle = "Marker",
                MatchAuthor = "Robin Cook",
                // Asked, and the catalogue gave no length.
                MatchRuntimeSeconds = 0
            };

            var filled = FoundBookIdentityService.ClaimFor(row, Record())!;
            var alone = FoundBookIdentityService.ClaimFor(row, Record("B00ANOTHER1"))!;

            Assert.Equal(968 * 60, filled.RuntimeSeconds);
            Assert.Equal(["George Guidall"], filled.Narrators);
            // Another edition's length says nothing about this one.
            Assert.Null(alone.RuntimeSeconds);
            Assert.Empty(alone.Narrators);
        }

        [Fact]
        public void ChecksSurviveTheRow_AndAColumnThatIsNotWhatWasWrittenReadsAsNone()
        {
            var verdict = FoundBookIdentityService.Judge(
                new FoundBook { DetectedTitle = "Marker", DetectedAuthor = "Robin Cook", TotalDurationSeconds = 57720 }, Record())!;

            var stored = FoundBookIdentityService.Checks(FoundBookIdentityService.Serialize(verdict.Checks));

            Assert.Equal(["names", "length", "heard", "narrator"], stored.Select(check => check.Key));
            Assert.Equal(["agrees", "agrees", "unknown", "unknown"], stored.Select(check => check.Outcome));
            Assert.Empty(FoundBookIdentityService.Checks("{not json"));
            Assert.Empty(FoundBookIdentityService.Checks(null));
        }

        // Ice Hammer on this library, verbatim: the story simply stops.
        private const string Severed =
            "A War of Gifts, by Orson Scott Card." + AudioAuditTranscript.ClosingMarker
            + "them as they meandered through the forest, heading north towards the highway\n"
            + "stared back at the orange glow of distant flames for";

        private const string Finished =
            "A War of Gifts, by Orson Scott Card." + AudioAuditTranscript.ClosingMarker
            + "This has been A War of Gifts, written by Orson Scott Card.\n"
            + "Copyright 2007. Production copyright 2007 by Macmillan Audio.";

        [Theory]
        [InlineData(FoundBookCompleteness.Complete)]
        [InlineData(FoundBookCompleteness.Unknown)]
        public void ALastFileThatStopsMidSentence_IsNotAllThere_WhateverTheNumberingSaid(FoundBookCompleteness scanned)
        {
            var (completeness, reason) = FoundBookIdentityService.WithEnding(scanned, "Parts 1–12 of 12.", Severed);

            Assert.Equal(FoundBookCompleteness.Incomplete, completeness);
            Assert.Equal(FoundBookIdentityService.StopsMidSentence, reason);
        }

        [Fact]
        public void ClosingCredits_SayTheLastPartIsHere_WhichNumberingAloneCouldNot()
        {
            var (completeness, reason) = FoundBookIdentityService.WithEnding(
                FoundBookCompleteness.Unknown, "Numbered 1–29 with no total declared.", Finished);

            Assert.Equal(FoundBookCompleteness.Complete, completeness);
            Assert.Equal("Numbered 1–29 with no total declared. The recording ends on its closing credits.", reason);
        }

        [Theory]
        // A gap in the numbering, an unreadable file and a pack are not mended by how the last file ends.
        [InlineData(FoundBookCompleteness.Incomplete)]
        [InlineData(FoundBookCompleteness.Corrupt)]
        [InlineData(FoundBookCompleteness.Overrun)]
        public void TheEndingNeverOverrulesWhatTheFilesThemselvesShowed(FoundBookCompleteness scanned)
        {
            Assert.Equal((scanned, "as scanned"), FoundBookIdentityService.WithEnding(scanned, "as scanned", Finished));
            Assert.Equal((scanned, "as scanned"), FoundBookIdentityService.WithEnding(scanned, "as scanned", Severed));
        }

        [Fact]
        public void WithNoClosingHeard_TheScansVerdictStands()
        {
            Assert.Equal(
                (FoundBookCompleteness.Unknown, "Numbered 1–29 with no total declared."),
                FoundBookIdentityService.WithEnding(FoundBookCompleteness.Unknown, "Numbered 1–29 with no total declared.", "A War of Gifts, by Orson Scott Card."));
        }

        [Fact]
        public async Task WhatWasHeardOnTheRow_GoesWithItIntoTheRecord_SoTheAuditDoesNotListenAgain()
        {
            var audiobooks = _provider.GetRequiredService<IAudiobookRepository>();
            var record = await audiobooks.AddAsync(new Audiobook { Title = "A War of Gifts", Authors = ["Orson Scott Card"], Narrators = ["Scott Brick"] });
            var row = new FoundBook
            {
                HeardTranscript = Finished,
                HeardIdentity = "1800s|1500s@medium.en~3",
                HeardAt = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc)
            };
            var service = new FoundBookIdentityService(
                _provider.GetRequiredService<IFoundBookRepository>(), audiobooks, _provider.GetRequiredService<IConfigurationService>());

            Assert.True(await service.CarryHearingAsync(row, record.Id));

            var stored = (await audiobooks.GetByIdSnapshotAsync(record.Id))!;
            Assert.Equal(Finished, stored.AudioAuditHeard);
            Assert.Equal("1800s|1500s@medium.en~3", stored.AudioAuditFileIdentity);
            Assert.Equal(AudioAuditVerdict.Match, stored.AudioAuditVerdict);

            // A record with words of its own keeps them: they were taken from its own files.
            var again = new FoundBook { HeardTranscript = Severed, HeardIdentity = row.HeardIdentity, HeardAt = row.HeardAt };
            Assert.False(await service.CarryHearingAsync(again, record.Id));
            Assert.Equal(Finished, (await audiobooks.GetByIdSnapshotAsync(record.Id))!.AudioAuditHeard);
        }

        [Fact]
        public async Task ARowNobodyListenedTo_HandsNothingOver()
        {
            var service = new FoundBookIdentityService(
                _provider.GetRequiredService<IFoundBookRepository>(),
                _provider.GetRequiredService<IAudiobookRepository>(),
                _provider.GetRequiredService<IConfigurationService>());

            Assert.False(await service.CarryHearingAsync(new FoundBook { DetectedTitle = "Marker" }, 1));
        }

        [Fact]
        public void EveryAuthorOfTheEditionIsKept_AndRead()
        {
            var stored = FoundBookIdentityService.JoinAuthors(["Jane Lindskold", "David Weber"]);
            var row = new FoundBook { MatchAsin = "B009K8SEHO", MatchTitle = "Fire Season", MatchAuthor = stored };

            Assert.Equal("Jane Lindskold, David Weber", stored);
            Assert.Equal(["Jane Lindskold", "David Weber"], FoundBookIdentityService.ClaimFor(row, null)!.Authors);
        }

        [Fact]
        public void TheCreditsOnARow_AreReadAgainFromItsTranscript_SoABetterParserNeedsNoSecondListen()
        {
            // Row 5375 as it was stored: the parser of the day took "A novel" for the title.
            var row = new FoundBook
            {
                HeardTranscript = "This is Audible.\nStrip. A novel. By Thomas Perry.\nNarrated by Michael Kremer.",
                HeardTitle = "A novel",
                HeardAuthor = "Thomas Perry",
                HeardNarrator = "Michael Kremer"
            };

            Assert.Equal(("Strip", "Thomas Perry", "Michael Kremer"), FoundBookIdentityService.Credits(row));

            // A row heard before transcripts were kept has only what was written down then.
            var old = new FoundBook { HeardTitle = "Fearless", HeardAuthor = "Jack Campbell" };
            Assert.Equal(("Fearless", "Jack Campbell", null), FoundBookIdentityService.Credits(old));
        }

        [Fact]
        public void NamesAreKeptWholeThroughTheRow()
        {
            var stored = FoundBookIdentityService.JoinNames(["Ray Porter", " Jr., Scott Brick ", ""]);

            Assert.Equal(["Ray Porter", "Jr., Scott Brick"], FoundBookIdentityService.SplitNames(stored));
            Assert.Null(FoundBookIdentityService.JoinNames([]));
        }
    }
}
