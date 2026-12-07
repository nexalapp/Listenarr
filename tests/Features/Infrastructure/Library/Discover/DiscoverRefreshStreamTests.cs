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

using Listenarr.Application.Audiobooks.Discover;
using Listenarr.Domain.Audiobooks.Discover;
using Listenarr.Infrastructure.Library.Discover;
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Infrastructure.Library.Discover
{
    /// <summary>
    /// Fetching for a source that is read as one stream: however many sections are
    /// followed it is the stream that is read, and it is read on until each of them
    /// has the pages somebody asked for.
    /// </summary>
    [Trait("Name", "DiscoverRefreshStreamTests")]
    [Trait("Category", "Infrastructure")]
    public sealed class DiscoverRefreshStreamTests : BaseTests
    {
        private const string Source = DiscoverSources.UsenetIndex;
        private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        private static readonly DiscoverSelectedSection Posts = new("posts", "Everything posted");
        private static readonly string Horror = GenreSections.IdOf("Horror");
        private static readonly string ScienceFiction = GenreSections.IdOf("Science Fiction");

        private readonly Mock<IDiscoverRepository> _discover = new();
        private readonly Mock<IConfigurationService> _configuration = new();
        private readonly Mock<IDiscoverMetadataResolver> _resolver = new();
        private readonly ApplicationSettings _settings = new();
        private readonly List<DiscoverSection> _sections = [];
        private readonly List<DiscoverItem> _unresolved = [];
        private readonly HashSet<string> _held = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);
        private readonly List<(string SectionId, int Pages, string? Error, DateTime FetchedAt)> _saved = [];
        private readonly List<(string SectionId, List<string> ExternalIds)> _stored = [];
        private readonly List<(int ItemId, string Section)> _shelved = [];
        private readonly List<Func<DiscoverItem, string?>> _tidies = [];
        private readonly StreamReader _reader = new();

        private DiscoverRefreshService BuildService()
        {
            _configuration.Setup(c => c.GetApplicationSettingsAsync()).ReturnsAsync(_settings);
            _discover
                .Setup(d => d.GetSectionsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string source, CancellationToken _) => _sections.Where(section => section.Source == source).ToList());
            _discover
                .Setup(d => d.GetUnresolvedAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string source, int limit, CancellationToken _) =>
                    _unresolved.Where(item => item.Source == source).Take(limit).ToList());
            _discover
                .Setup(d => d.ResolveItemAsync(It.IsAny<int>(), It.IsAny<DiscoverBook>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .Callback((int id, DiscoverBook book, DateTime _, CancellationToken _) =>
                {
                    // As the table does it: looked up, so no longer waiting.
                    var item = _unresolved.Single(row => row.Id == id);
                    item.Book = book;
                    item.Enriched = true;
                    _unresolved.Remove(item);
                    _lookedUp[id] = item;
                })
                .ReturnsAsync(true);
            _discover
                .Setup(d => d.GetExternalIdsAsync(Source, It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => _held);
            _discover
                .Setup(d => d.CountBySectionAsync(Source, It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => _counts);
            _discover
                .Setup(d => d.ShelveAsync(Source, It.IsAny<Func<DiscoverItem, string?>>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
                .Callback((string _, Func<DiscoverItem, string?> shelf, int? id, CancellationToken _) =>
                {
                    if (id is { } one)
                    {
                        _shelved.Add((one, shelf(_lookedUp[one])!));
                    }
                    else
                    {
                        _tidies.Add(shelf);
                    }
                })
                .ReturnsAsync(1);
            _discover
                .Setup(d => d.UpsertItemsAsync(
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<DiscoverItem>>(), It.IsAny<CancellationToken>()))
                .Callback((string _, string section, IReadOnlyList<DiscoverItem> items, CancellationToken _) =>
                    _stored.Add((section, items.Select(item => item.ExternalId).ToList())))
                .ReturnsAsync(0);
            _discover
                .Setup(d => d.SaveSectionAsync(
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int?>(),
                    It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .Callback((string _, string section, string _, int pages, int? _, bool _, string? error, DateTime at, CancellationToken _) =>
                    _saved.Add((section, pages, error, at)))
                .Returns(Task.CompletedTask);
            _resolver
                .Setup(r => r.ResolveAsync(It.IsAny<DiscoverBook>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((DiscoverBook asked, CancellationToken _) => _catalogue.GetValueOrDefault(asked.Title));

            var services = new ServiceCollection();
            services.AddSingleton(_discover.Object);
            services.AddSingleton(_configuration.Object);
            services.AddSingleton(_resolver.Object);
            services.AddSingleton<IDiscoverSourceReader>(new QuietReader(DiscoverSources.AudibleCharts));
            services.AddSingleton<IDiscoverSourceReader>(new QuietReader(DiscoverSources.AbookLink));
            services.AddSingleton<IDiscoverSourceReader>(_reader);
            return new DiscoverRefreshService(
                services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
                NullLogger<DiscoverRefreshService>.Instance,
                new FixedClock());
        }

        private readonly Dictionary<int, DiscoverItem> _lookedUp = [];
        private readonly Dictionary<string, DiscoverBook> _catalogue = new(StringComparer.Ordinal);

        /// <summary>Horror and science fiction followed, in that order, each to this many pages of twenty.</summary>
        private void FollowTwoGenres(int pages = 5) =>
            _settings.DiscoverSettingsJson = DiscoverSettings.Write(
                _settings.DiscoverSettingsJson,
                Source,
                new DiscoverSelection(
                [
                    new DiscoverSelectedSection(Horror, "Horror"),
                    new DiscoverSelectedSection(ScienceFiction, "Science Fiction"),
                ],
                pages));

        private void StreamRead(int pages, DateTime at, bool exhausted = false) =>
            _sections.Add(new DiscoverSection
            {
                Source = Source,
                SectionId = Posts.Id,
                SectionName = Posts.Name,
                PagesFetched = pages,
                LastFetchedAt = at,
                Exhausted = exhausted
            });

        private void Waiting(int id, string title, params string[] genresTheCatalogueGives)
        {
            _unresolved.Add(new DiscoverItem
            {
                Id = id,
                Source = Source,
                SectionId = Posts.Id,
                ExternalId = $"p{id}",
                Book = new DiscoverBook { Title = title }
            });
            if (genresTheCatalogueGives.Length > 0)
            {
                _catalogue[title] = new DiscoverBook { Asin = $"B{id}", Title = title, Genres = [.. genresTheCatalogueGives] };
            }
        }

        private static DiscoverPageItem Post(string id) =>
            new(id, new DiscoverBook { Title = id }, Resolved: false);

        [Fact]
        public async Task WithTwoGenresFollowed_TheStreamIsReadOnce_AndKeptUnderItsOwnId()
        {
            FollowTwoGenres();
            _reader.Items = [Post("p1")];

            await BuildService().FetchNextNeededAsync();

            Assert.Equal([(Posts.Id, 1)], _reader.Requested);
            var stored = Assert.Single(_stored);
            Assert.Equal(Posts.Id, stored.SectionId);
            Assert.Equal(["p1"], stored.ExternalIds);
        }

        [Fact]
        public async Task WithNothingFollowed_TheStreamIsNotRead()
        {
            Assert.Null(await BuildService().FetchNextNeededAsync());
            Assert.Empty(_reader.Requested);
        }

        [Fact]
        public async Task APostAlreadyHeldIsNotAddedAgain_WhereverItNowStands()
        {
            // p1 was looked up and moved under a genre, so it is no longer under the
            // stream - where reading the first page again would add it a second time.
            FollowTwoGenres();
            _held.Add("p1");
            _reader.Items = [Post("p1"), Post("p2"), Post("p2")];

            await BuildService().FetchNextNeededAsync();

            Assert.Equal(["p2"], Assert.Single(_stored).ExternalIds);
        }

        [Fact]
        public async Task ALookedUpPostGoesUnderTheFirstFollowedGenreItCarries_AndOneInNoneStaysWithTheStream()
        {
            FollowTwoGenres();
            StreamRead(pages: 1, Now.AddMinutes(-5));
            Waiting(1, "Glass Harbor", "Science Fiction", "Horror");
            Waiting(2, "A Summer Affair", "Romance");
            Waiting(3, "Nobody Sells This");

            await BuildService().FetchNextNeededAsync();

            // All three in one cycle: a stream's posts are looked up in a batch.
            Assert.Equal([(1, Horror), (2, Posts.Id), (3, Posts.Id)], _shelved.Order());
            Assert.Empty(_reader.Requested);
        }

        [Fact]
        public async Task OnceAfterAStart_WhatTheStreamHoldsIsPutWhereItBelongs_AndWhatIsNoLongerListedGoes()
        {
            // 1.43.196 kept every looked-up post under the stream and listed generated
            // names as books. Neither would ever have been put right by reading on.
            FollowTwoGenres();
            StreamRead(pages: 1, Now.AddMinutes(-5));
            _reader.Lists = item => item.SourceNote != "kR7mWq2ZxLp9TbY4";
            var service = BuildService();

            await service.FetchNextNeededAsync();
            await service.FetchNextNeededAsync();

            var tidy = Assert.Single(_tidies);
            Assert.Equal(Horror, tidy(Held("Jane Roe - The Long Night", enriched: true, "Horror")));
            Assert.Equal(Posts.Id, tidy(Held("Ann Lee - A Summer Affair", enriched: true, "Romance")));
            Assert.Equal(Posts.Id, tidy(Held("Sam Poe - Not Yet Asked", enriched: false)));
            Assert.Null(tidy(Held("kR7mWq2ZxLp9TbY4", enriched: true)));
        }

        private static DiscoverItem Held(string name, bool enriched, params string[] genres) =>
            new()
            {
                Source = Source,
                SectionId = Posts.Id,
                ExternalId = name,
                SourceNote = name,
                Enriched = enriched,
                Book = new DiscoverBook { Title = name, Genres = [.. genres] }
            };

        [Fact]
        public async Task TheStreamIsReadOnUntilEveryFollowedGenreHasItsPages_HoweverManyOfItsOwnThatTakes()
        {
            FollowTwoGenres(pages: 2);
            StreamRead(pages: 9, Now.AddMinutes(-5));
            var service = BuildService();

            // Two pages of twenty: science fiction has them, horror is one book short.
            (_counts[ScienceFiction], _counts[Horror]) = (300, 39);
            await service.FetchNextNeededAsync();
            Assert.Equal([(Posts.Id, 10)], _reader.Requested);

            _sections[0].PagesFetched = 10;
            _counts[Horror] = 40;
            _reader.Requested.Clear();
            Assert.Null(await service.FetchNextNeededAsync());
            Assert.Empty(_reader.Requested);
        }

        [Fact]
        public async Task AStreamThatHasRunOutIsNotAskedForMore_HoweverShortAGenreIs()
        {
            FollowTwoGenres();
            StreamRead(pages: 9, Now.AddMinutes(-5), exhausted: true);

            Assert.Null(await BuildService().FetchNextNeededAsync());
            Assert.Empty(_reader.Requested);
        }

        [Fact]
        public async Task APageTheSourceHasNotReachedIsNotAFailure_AndDoesNotPutOffReadingTheHeadAgain()
        {
            FollowTwoGenres();
            StreamRead(pages: 2, Now.AddHours(-3));
            _reader.NotYet = "The index has not read that far back yet.";
            var service = BuildService();

            await service.FetchNextNeededAsync();

            // Asked for, and nothing written down: not the page count, not a reason
            // the tab would call a failed fetch, and above all not the time of the
            // last read, which is what brings the first page round again.
            Assert.Equal([(Posts.Id, 3)], _reader.Requested);
            Assert.Empty(_saved);
            Assert.Empty(_stored);
            Assert.Equal(0, service.StatusFor(Source).Failed);
        }

        private sealed class StreamReader : IDiscoverSourceReader
        {
            public string Source => DiscoverRefreshStreamTests.Source;

            public DiscoverSelectedSection? Stream => Posts;

            public string? Shelve(DiscoverBook book, bool lookedUp, IReadOnlyList<DiscoverSelectedSection> followed) =>
                GenreSections.Shelve(book, lookedUp, followed);

            public Func<DiscoverItem, bool> Lists { get; set; } = _ => true;

            public bool StillLists(DiscoverItem item) => Lists(item);

            public string? NotYet { get; set; }

            public IReadOnlyList<DiscoverPageItem> Items { get; set; } = [];

            public List<(string SectionId, int Page)> Requested { get; } = [];

            public Task<string?> UnavailableReasonAsync(CancellationToken cancellationToken = default) =>
                Task.FromResult<string?>(null);

            public Task<IReadOnlyList<DiscoverSectionOption>> ListSectionsAsync(
                CancellationToken cancellationToken = default) =>
                Task.FromResult<IReadOnlyList<DiscoverSectionOption>>([]);

            public Task<DiscoverPage> GetPageAsync(
                DiscoverSelectedSection section,
                int page,
                CancellationToken cancellationToken = default)
            {
                Requested.Add((section.Id, page));
                return Task.FromResult(NotYet is { Length: > 0 } reason
                    ? DiscoverPage.Waiting(reason)
                    : new DiscoverPage(true, Items, null, true, null));
            }
        }

        private sealed class QuietReader(string source) : IDiscoverSourceReader
        {
            public string Source { get; } = source;

            public Task<string?> UnavailableReasonAsync(CancellationToken cancellationToken = default) =>
                Task.FromResult<string?>(null);

            public Task<IReadOnlyList<DiscoverSectionOption>> ListSectionsAsync(
                CancellationToken cancellationToken = default) =>
                Task.FromResult<IReadOnlyList<DiscoverSectionOption>>([]);

            public Task<DiscoverPage> GetPageAsync(
                DiscoverSelectedSection section,
                int page,
                CancellationToken cancellationToken = default) =>
                Task.FromResult(new DiscoverPage(true, [], null, false, null));
        }

        private sealed class FixedClock : TimeProvider
        {
            public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
        }
    }
}
