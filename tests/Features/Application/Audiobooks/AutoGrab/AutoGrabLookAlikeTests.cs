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
using Listenarr.Application.Audiobooks.AutoGrab;
using Listenarr.Application.Audiobooks.Discover;
using Listenarr.Application.Audiobooks.Suggestions;
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Application.Audiobooks.AutoGrab
{
    /// <summary>
    /// A book a list offers under one identifier when the library has it under another.
    ///
    /// <para>
    /// Every case here is a pair of records from the library as it stood on 2026-12-06,
    /// when seven of thirty-three books auto-grab was about to take were already there.
    /// </para>
    /// </summary>
    [Trait("Name", "AutoGrabLookAlikeTests")]
    [Trait("Category", "Application")]
    public sealed class AutoGrabLookAlikeTests : BaseTests
    {
        private readonly Mock<IConfigurationService> _configuration = new();
        private readonly Mock<ISuggestionReleaseRepository> _releases = new();
        private readonly Mock<IAudiobookRepository> _audiobooks = new();
        private readonly Mock<IAutoGrabBackfillService> _backfill = new();
        private readonly Mock<ILibraryAddService> _library = new();
        private readonly Mock<IAbookThankBudget> _thanks = new();
        private readonly List<LibraryAddOperationRequest> _added = [];

        private static AudibleBookMetadata Offered(
            string title, string[] authors, string[]? narrators = null, string? seriesNumber = null, string asin = "B0OFFERED") =>
            new() { Asin = asin, Title = title, Authors = [.. authors], Narrators = [.. narrators ?? []], SeriesNumber = seriesNumber };

        private static Audiobook Held(
            int id, string title, string[] authors, string[]? narrators = null, string? seriesNumber = null, string? asin = null) =>
            new() { Id = id, Asin = asin, Title = title, Authors = [.. authors], Narrators = [.. narrators ?? []], SeriesNumber = seriesNumber };

        [Fact]
        public void AnotherRegionsAsinOfTheSameRecordingIsTheSameBook()
        {
            // King of Ashes: wanted for a month as B079T7V4BT, offered as B0799P1PDL.
            var held = Held(9422, "King of Ashes", ["Raymond E. Feist"], ["David Thorpe"], "1", "B079T7V4BT");

            Assert.True(LibraryLookAlike.IsSameBook(
                held, Offered("King of Ashes", ["Raymond E. Feist"], ["David Thorpe"], "1")));
        }

        [Fact]
        public void ARecordMadeFromAFilesTagsIsRecognised_ThoughItNamesItsAuthorsInOneField()
        {
            // Invasion, Animus 10: the library holds the audio under a record with no
            // ASIN, no narrator and both authors credited as a single name.
            var held = Held(14196, "Invasion", ["Joshua Anderle, Michael T Anderle"], seriesNumber: "10");

            Assert.True(LibraryLookAlike.IsSameBook(
                held, Offered("Invasion", ["Joshua Anderle", "Michael T Anderle"], ["Scott Aiello"], "10")));
        }

        [Fact]
        public void TheSameTitleByASharedAuthorIsAnotherBook_WhenTheReaderAndThePlaceDiffer()
        {
            // The other Invasion: The Ascension Myth 11, also credited to Michael Anderle.
            var held = Held(3188, "Invasion", ["Ell Leigh Clarke", "Michael Anderle"], ["Pearl Hewitt"], "11");
            var offered = Offered("Invasion", ["Joshua Anderle", "Michael T Anderle"], ["Scott Aiello"], "10");

            Assert.False(LibraryLookAlike.IsSameBook(held, offered));

            // Either difference is enough by itself.
            held.Narrators = [];
            Assert.False(LibraryLookAlike.IsSameBook(held, offered));
            held.Narrators = ["Pearl Hewitt"];
            held.SeriesNumber = null;
            Assert.False(LibraryLookAlike.IsSameBook(held, offered));
        }

        [Fact]
        public void ATranslatorCreditedWithARoleStillCounts_AndASubtitleDoesNotSeparateThem()
        {
            var held = Held(13123, "Season of Storms", ["Andrzej Sapkowski", "David French - translator"], ["Peter Kenny"], "6");

            Assert.True(LibraryLookAlike.IsSameBook(
                held,
                Offered("Season of Storms: A Witcher Novel", ["Andrzej Sapkowski", "David French — Translator"], ["Peter Kenny"], "6")));
        }

        [Fact]
        public void ANamesakeByAnotherAuthorIsNotTheBook()
        {
            var held = Held(1, "Breaking Point", ["David Alastair Hayden"]);

            Assert.False(LibraryLookAlike.IsSameBook(held, Offered("Breaking Point", ["Alexey Osadchuk"])));
        }

        [Fact]
        public void ALongerTitleThatOnlyStartsTheSameIsNotTheBook()
        {
            var held = Held(1, "Invasion of the Body Snatchers", ["Michael Anderle"]);

            Assert.False(LibraryLookAlike.IsSameBook(held, Offered("Invasion", ["Michael Anderle"])));
        }

        [Fact]
        public async Task ABookTheLibraryHoldsUnderAnotherAsinIsNotAddedAgain_AndTheOfferIsRetired()
        {
            var service = BuildService();
            var held = Held(14196, "Invasion", ["Joshua Anderle, Michael T Anderle"], seriesNumber: "10");
            held.Files = [new AudiobookFile { Id = 1, AudiobookId = 14196 }];
            InLibrary("Invasion", held);
            var release = Ready("1774246937");

            var outcome = await service.GrabAsync(Candidate("1774246937", "Invasion", ["Joshua Anderle", "Michael T Anderle"], "10"));

            Assert.False(outcome.Added);
            Assert.Null(outcome.Error);
            Assert.Empty(_added);
            Assert.Equal(ReleasePreparationState.Unresolvable, release.Preparation);
            Assert.Contains("14196", release.PreparationDetail);
            _backfill.Verify(
                b => b.SendForAsync(It.IsAny<int>(), It.IsAny<CancellationToken>(), It.IsAny<string?>()), Times.Never);
        }

        [Fact]
        public async Task ABookTheLibraryStillWantsIsGivenWhatWasFound_ThroughItsOwnRecord()
        {
            // So that record's blocklist decides. Five of the six empty look-alikes that
            // day were being offered the release that had already failed for them.
            var service = BuildService();
            InLibrary("King of Ashes", Held(9422, "King of Ashes", ["Raymond E. Feist"], ["David Thorpe"], "1", "B079T7V4BT"));
            var release = Ready("B0799P1PDL");

            await service.GrabAsync(Candidate("B0799P1PDL", "King of Ashes", ["Raymond E. Feist"], "1", ["David Thorpe"]));

            Assert.Empty(_added);
            _backfill.Verify(b => b.SendForAsync(9422, It.IsAny<CancellationToken>(), "B0799P1PDL"), Times.Once);

            // Retired either way, or it comes round again on every pass.
            Assert.Equal(ReleasePreparationState.Unresolvable, release.Preparation);
            Assert.Contains("9422", release.PreparationDetail);
        }

        [Fact]
        public async Task ARecordWithTheOfferedAsinIsLeftToTheAdd()
        {
            // One ASIN can stand for a collection of separate stories, and the add is
            // what knows how to tell them apart.
            var service = BuildService();
            InLibrary("Nightingale", Held(5, "Nightingale", ["Alastair Reynolds"], asin: "B002V8MRS2"));
            Ready("B002V8MRS2");

            await service.GrabAsync(Candidate("B002V8MRS2", "Nightingale", ["Alastair Reynolds"], null));

            Assert.Single(_added);
        }

        [Fact]
        public async Task ABookTheLibraryDoesNotHaveIsAddedAsBefore()
        {
            var service = BuildService();
            InLibrary("Invasion", Held(3188, "Invasion", ["Ell Leigh Clarke", "Michael Anderle"], ["Pearl Hewitt"], "11"));
            Ready("1774246937");

            var outcome = await service.GrabAsync(
                Candidate("1774246937", "Invasion", ["Joshua Anderle", "Michael T Anderle"], "10", ["Scott Aiello"]));

            Assert.True(outcome.Added);
            Assert.Single(_added);
        }

        private void InLibrary(string titleStart, params Audiobook[] records)
        {
            _audiobooks
                .Setup(r => r.GetByTitleStartAsync(titleStart, It.IsAny<CancellationToken>()))
                .ReturnsAsync(records);
            foreach (var record in records)
            {
                _audiobooks.Setup(r => r.GetByIdAsync(record.Id)).ReturnsAsync(record);
            }
        }

        private SuggestionRelease Ready(string key)
        {
            var release = new SuggestionRelease
            {
                Asin = key,
                Status = SuggestionReleaseStatus.Found,
                Preparation = ReleasePreparationState.Ready,
            };
            _releases.Setup(r => r.GetAsync(key, It.IsAny<CancellationToken>())).ReturnsAsync(release);
            return release;
        }

        private static AutoGrabCandidate Candidate(
            string asin, string title, string[] authors, string? seriesNumber, string[]? narrators = null) =>
            new(asin,
                new SuggestedBook(asin, title, null, authors, narrators ?? [], null, null, null, null, [],
                    null, seriesNumber, null, null, null, "Audible", null, null, null, null),
                "series", "From your series", null, null, null);

        private AutoGrabService BuildService()
        {
            _configuration.Setup(c => c.GetApplicationSettingsAsync()).ReturnsAsync(new ApplicationSettings
            {
                AutoGrabSettingsJson = AutoGrabSettingsJson.Write(
                    new AutoGrabSettings(true, 60, [new AutoGrabSource("series", null, true)])),
            });
            _library
                .Setup(l => l.AddToLibraryAsync(
                    It.IsAny<LibraryAddOperationRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((LibraryAddOperationRequest request, CancellationToken _) =>
                {
                    _added.Add(request);
                    return new LibraryAddOperationResult { Added = true, DownloadSent = true, Message = "Added" };
                });
            _thanks
                .Setup(t => t.CheckAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AbookThankDecision(true, null, 0, null));

            return new AutoGrabService(
                _configuration.Object,
                Mock.Of<ISuggestionService>(),
                Mock.Of<IDiscoverService>(),
                _releases.Object,
                _audiobooks.Object,
                _backfill.Object,
                _library.Object,
                _thanks.Object,
                TimeProvider.System,
                NullLogger<AutoGrabService>.Instance);
        }
    }
}
