/*
 * Listenarr - Audiobook Management System
 * Copyright (C) 2024-2025 Robbie Davis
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
using System.Text.Json;
using Listenarr.Application.Audiobooks.Suggestions;
using Listenarr.Application.Search.AbookLink;
using Listenarr.Application.Search.Nzb;
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Application.Audiobooks.Suggestions
{
    /// <summary>
    /// Preparation writes down which index it asked about which release, and a release
    /// given up on is brought back when - and only when - an index it has never been
    /// asked of is in use.
    /// </summary>
    [Trait("Name", "ReleaseIndexAskRecordingTests")]
    [Trait("Category", "Application")]
    public sealed class ReleaseIndexAskRecordingTests : BaseTests
    {
        private static readonly DateTime Now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);

        private readonly Mock<ISuggestionReleaseRepository> _store = new();
        private readonly Mock<IAbookGrabResolver> _grabs = new();
        private readonly Mock<IConfigurationService> _configuration = new();
        private readonly Mock<ISecretProtector> _secrets = new();
        private readonly Mock<INzbResolverChain> _chain = new();
        private readonly ApplicationSettings _settings = new() { PrepareReleasesEnabled = true };
        private readonly Dictionary<string, SuggestionRelease> _releases = new(StringComparer.OrdinalIgnoreCase);
        private readonly InMemoryIndexAsks _asks = new();
        private List<string> _indexes = ["NZBIndex", "Binsearch", "NZBKing"];

        [Fact]
        public async Task AReleaseNoIndexHolds_RecordsWhatEachOneSaid()
        {
            Found("B1", topicId: 7);
            NotResolvedBy(7,
                NzbResolverResult.Failed("NZBIndex", NzbResolutionFailure.NotIndexed, "No articles match this search string."),
                NzbResolverResult.Failed("Binsearch", NzbResolutionFailure.NotIndexed, "Not asked: too old.") with { Asked = false },
                NzbResolverResult.Failed("NZBKing", NzbResolutionFailure.NotAsked, "Not asked: metered.") with { Metered = true, Asked = false });

            var state = await Build().PrepareAsync("B1");

            Assert.Equal(ReleasePreparationState.NeedsMeteredIndex, state);
            Assert.Equal(
                [
                    ("Binsearch", ReleaseIndexAnswers.PastRetention),
                    ("NZBIndex", ReleaseIndexAnswers.NotHeld),
                    ("NZBKing", ReleaseIndexAnswers.NotAsked)
                ],
                _asks.For("B1").Select(row => (row.IndexName, row.Answer)));
            Assert.All(_asks.For("B1"), row => Assert.Equal(_releases["B1"].PayloadFingerprint, row.Subject));
        }

        [Fact]
        public async Task AReleaseThatResolves_RecordsTheIndexesAskedOnTheWay()
        {
            Found("B1", topicId: 7);
            _grabs
                .Setup(g => g.ResolveAsync(AbookTopicRef.Old(7), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AbookGrabResult(
                    7, true, "Done", "Resolved via Binsearch.", true,
                    new AbookPost { SearchString = "payload" },
                    new NzbResolution(true, "https://bin/x.nzb", "Binsearch",
                    [
                        NzbResolverResult.Failed("NZBIndex", NzbResolutionFailure.NotIndexed, "Nothing."),
                        NzbResolverResult.Found("Binsearch", "https://bin/x.nzb", [])
                    ]),
                    "https://bin/x.nzb",
                    null));

            await Build().PrepareAsync("B1");

            // NZBKing was never reached, and a release that is ready needs nothing of it.
            Assert.Equal(
                [("Binsearch", ReleaseIndexAnswers.Held), ("NZBIndex", ReleaseIndexAnswers.NotHeld)],
                _asks.For("B1").Select(row => (row.IndexName, row.Answer)));
        }

        [Fact]
        public async Task AReleaseGivenUpOnBeforeAnyIndexWasReached_StillHasARowForEach()
        {
            // The post opened and held no search string: nobody could be asked. Without
            // rows it would look, for ever, like a release no index had been asked of.
            Found("B1", topicId: 7);
            NotResolvedBy(7,
                NzbResolverResult.Failed("(none)", NzbResolutionFailure.NothingToResolve, "The post did not yield a search string."));

            var service = Build();
            Assert.Equal(ReleasePreparationState.Unresolvable, await service.PrepareAsync("B1"));

            Assert.Equal(["Binsearch", "NZBIndex", "NZBKing"], _asks.For("B1").Select(row => row.IndexName));
            Assert.All(_asks.For("B1"), row => Assert.Equal(ReleaseIndexAnswers.NotAsked, row.Answer));
            Assert.Equal(0, await service.ReopenUnaskedAsync(10));
        }

        [Fact]
        public async Task AReleaseWrittenOffBeforeAnIndexWasAdded_IsPutBackOnce()
        {
            Found("B1", topicId: 7);
            var nothing = new[]
            {
                NzbResolverResult.Failed("NZBIndex", NzbResolutionFailure.NotIndexed, "Nothing."),
                NzbResolverResult.Failed("Binsearch", NzbResolutionFailure.NotIndexed, "Nothing.")
            };
            _indexes = ["NZBIndex", "Binsearch"];
            NotResolvedBy(7, nothing);
            var service = Build();
            Assert.Equal(ReleasePreparationState.Unresolvable, await service.PrepareAsync("B1"));
            Assert.Equal(0, await service.ReopenUnaskedAsync(10));

            // A third index joins. Nothing has ever asked it about this release.
            _indexes = ["NZBIndex", "Binsearch", "Newcomer"];
            Assert.Equal(1, await service.ReopenUnaskedAsync(10));
            Assert.Equal(ReleasePreparationState.NotPrepared, _releases["B1"].Preparation);
            Assert.Equal(ReleasePreparationService.ReopenedDetail, _releases["B1"].PreparationDetail);

            // It is asked, has nothing either, and that is the end of it.
            NotResolvedBy(7, [.. nothing, NzbResolverResult.Failed("Newcomer", NzbResolutionFailure.NotIndexed, "Nothing.")]);
            Assert.Equal(ReleasePreparationState.Unresolvable, await service.PrepareAsync("B1"));
            Assert.Equal(0, await service.ReopenUnaskedAsync(10));
        }

        [Fact]
        public async Task OnlyReleasesTheChainCouldHelp_ArePutBack_NewestFirstAndNoMoreThanAsked()
        {
            Written("B-old", ReleasePreparationState.Unresolvable, checkedAt: Now.AddDays(-20));
            Written("B-new", ReleasePreparationState.Unresolvable, checkedAt: Now.AddDays(-1));
            Written("B-mid", ReleasePreparationState.NeedsMeteredIndex, checkedAt: Now.AddDays(-5));
            // Blocked for its own failure: no index changes that.
            Written("B-blocked", ReleasePreparationState.Unresolvable, checkedAt: Now,
                detail: "Blocked on 2026-12-02 after a Password failure. Unblock it to try this release again.");
            // An indexer's own hit is not resolved through the chain at all.
            Written("B-newznab", ReleasePreparationState.Unresolvable, checkedAt: Now, indexer: "NZBgeek (Prowlarr)");
            // Ready, not found, and still waiting its turn: none of them was given up on.
            Written("B-ready", ReleasePreparationState.Ready, checkedAt: Now);
            Written("B-waiting", ReleasePreparationState.NotPrepared, checkedAt: Now);
            Written("B-gone", ReleasePreparationState.Unresolvable, checkedAt: Now, status: SuggestionReleaseStatus.NotFound);

            Assert.Equal(2, await Build().ReopenUnrecordedAsync(2));

            Assert.Equal(ReleasePreparationState.NotPrepared, _releases["B-new"].Preparation);
            Assert.Equal(ReleasePreparationState.NotPrepared, _releases["B-mid"].Preparation);
            Assert.Equal(ReleasePreparationState.Unresolvable, _releases["B-old"].Preparation);
            Assert.Equal(ReleasePreparationState.Unresolvable, _releases["B-blocked"].Preparation);
            Assert.Equal(ReleasePreparationState.Unresolvable, _releases["B-newznab"].Preparation);
            Assert.Equal(ReleasePreparationState.Ready, _releases["B-ready"].Preparation);
        }

        [Fact]
        public async Task NothingIsPutBackWhilePreparationIsSwitchedOff()
        {
            Written("B1", ReleasePreparationState.Unresolvable, checkedAt: Now);
            _settings.PrepareReleasesEnabled = false;

            Assert.Equal(0, await Build().ReopenUnaskedAsync(10));
            Assert.Equal(0, await Build().ReopenUnrecordedAsync(10));
            Assert.Equal(ReleasePreparationState.Unresolvable, _releases["B1"].Preparation);
        }

        [Fact]
        public async Task AReleaseGivenUpOnBeforeTheRecordBegan_IsOnlyPutBackWhenAskedFor()
        {
            // Nothing says which indexes were asked, which is not the same as knowing
            // one was missed - and on the first day this was every release written off.
            Written("B1", ReleasePreparationState.Unresolvable, checkedAt: Now);
            var service = Build();

            Assert.Equal(0, await service.ReopenUnaskedAsync(10));
            Assert.Equal(ReleasePreparationState.Unresolvable, _releases["B1"].Preparation);

            Assert.Equal(1, await service.ReopenUnrecordedAsync(10));
            Assert.Equal(ReleasePreparationState.NotPrepared, _releases["B1"].Preparation);
            Assert.Equal(ReleasePreparationService.ReopenedUnrecordedDetail, _releases["B1"].PreparationDetail);
        }

        [Fact]
        public async Task AskingForTheUnrecorded_LeavesAloneWhatTheRecordAlreadyCovers()
        {
            Found("B1", topicId: 7);
            NotResolvedBy(7, NzbResolverResult.Failed("NZBIndex", NzbResolutionFailure.NotIndexed, "Nothing."));
            var service = Build();
            Assert.Equal(ReleasePreparationState.Unresolvable, await service.PrepareAsync("B1"));

            Assert.Equal(0, await service.ReopenUnrecordedAsync(10));
        }

        [Fact]
        public async Task ARecordThatCannotBeWritten_DoesNotFailThePreparation()
        {
            Found("B1", topicId: 7);
            NotResolvedBy(7, NzbResolverResult.Failed("NZBIndex", NzbResolutionFailure.NotIndexed, "Nothing."));
            _asks.Broken = true;

            Assert.Equal(ReleasePreparationState.Unresolvable, await Build().PrepareAsync("B1"));
        }

        private ReleasePreparationService Build()
        {
            _configuration.Setup(c => c.GetApplicationSettingsAsync()).ReturnsAsync(_settings);
            _secrets.Setup(s => s.Protect(It.IsAny<string>())).Returns<string>(value => $"enc:{value}");
            _secrets.Setup(s => s.Unprotect(It.IsAny<string>()))
                .Returns<string>(value => value.StartsWith("enc:", StringComparison.Ordinal) ? value[4..] : value);
            _store.Setup(s => s.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => _releases);
            _store.Setup(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string asin, CancellationToken _) => _releases.GetValueOrDefault(asin));
            _store.Setup(s => s.SaveAsync(It.IsAny<SuggestionRelease>(), It.IsAny<CancellationToken>()))
                .Callback<SuggestionRelease, CancellationToken>((release, _) => _releases[release.Asin] = release)
                .Returns(Task.CompletedTask);
            _chain.SetupGet(c => c.IndexNames).Returns(() => _indexes);

            return new ReleasePreparationService(
                _store.Object,
                Mock.Of<ILibraryListService>(),
                _grabs.Object,
                _configuration.Object,
                _secrets.Object,
                new FixedClock(Now),
                NullLogger<ReleasePreparationService>.Instance,
                _asks,
                _chain.Object);
        }

        private void Found(string key, int topicId) =>
            _releases[key] = new SuggestionRelease
            {
                Asin = key,
                Status = SuggestionReleaseStatus.Found,
                IndexerName = "Abook.link",
                ReleaseTitle = $"Some release {topicId}",
                ProtectedResult = "enc:" + JsonSerializer.Serialize(new IndexerSearchResult
                {
                    Title = $"Some release {topicId}",
                    DownloadReference = topicId.ToString(),
                    NzbUrl = string.Empty,
                    Source = "Abook.link"
                }),
                CheckedAt = Now
            };

        private void Written(
            string key,
            ReleasePreparationState state,
            DateTime checkedAt,
            string? detail = null,
            string indexer = "Abook.link",
            SuggestionReleaseStatus status = SuggestionReleaseStatus.Found) =>
            _releases[key] = new SuggestionRelease
            {
                Asin = key,
                Status = status,
                IndexerName = indexer,
                Preparation = state,
                PreparationDetail = detail,
                PreparedAt = checkedAt,
                CheckedAt = checkedAt
            };

        private void NotResolvedBy(int topicId, params NzbResolverResult[] attempts) =>
            _grabs
                .Setup(g => g.ResolveAsync(AbookTopicRef.Old(topicId), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AbookGrabResult(
                    topicId, false, AbookGrabStages.ResolveNzb, "Not resolved.", true,
                    new AbookPost { SearchString = "payload" },
                    new NzbResolution(false, null, null, attempts),
                    null,
                    null));

        private sealed class FixedClock(DateTime utcNow) : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => new(utcNow, TimeSpan.Zero);
        }

        /// <summary>The record held in memory, laid down by the same rule the database uses.</summary>
        private sealed class InMemoryIndexAsks : IReleaseIndexAskRepository
        {
            private readonly List<ReleaseIndexAsk> _rows = [];

            public bool Broken { get; set; }

            public IReadOnlyList<ReleaseIndexAsk> For(string key) =>
                [.. _rows.Where(row => row.ReleaseKey == key).OrderBy(row => row.IndexName, StringComparer.Ordinal)];

            public Task RecordAsync(IReadOnlyCollection<ReleaseIndexAsk> asks, CancellationToken cancellationToken = default)
            {
                if (Broken)
                {
                    throw new InvalidOperationException("The database is locked.");
                }

                foreach (var incoming in asks)
                {
                    var held = _rows.FirstOrDefault(row =>
                        row.ReleaseKey == incoming.ReleaseKey && row.Kind == incoming.Kind && row.IndexName == incoming.IndexName);
                    if (held is null)
                    {
                        _rows.Add(incoming);
                    }
                    else
                    {
                        ReleaseIndexLedger.Merge(held, incoming);
                    }
                }

                return Task.CompletedTask;
            }

            public Task<IReadOnlyList<ReleaseIndexAsk>> GetForReleaseAsync(string releaseKey, CancellationToken cancellationToken = default) =>
                Task.FromResult(For(releaseKey));

            public Task<IReadOnlyDictionary<string, ReleaseIndexAsk>> GetForIndexAsync(
                string kind, string indexName, CancellationToken cancellationToken = default) =>
                Task.FromResult<IReadOnlyDictionary<string, ReleaseIndexAsk>>(
                    _rows.Where(row => row.Kind == kind && row.IndexName == indexName).ToDictionary(row => row.ReleaseKey));

            public Task<IReadOnlyList<ReleaseIndexAnswerCount>> CountAsync(CancellationToken cancellationToken = default) =>
                Task.FromResult<IReadOnlyList<ReleaseIndexAnswerCount>>([]);

            public Task<IReadOnlyDictionary<string, int>> CountRecordedAsync(
                string kind, IReadOnlyCollection<string> indexNames, CancellationToken cancellationToken = default) =>
                Task.FromResult<IReadOnlyDictionary<string, int>>(
                    _rows.Where(row => row.Kind == kind && indexNames.Contains(row.IndexName))
                        .GroupBy(row => row.ReleaseKey)
                        .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase));
        }
    }
}
