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
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Application.Audiobooks.Discover
{
    /// <summary>
    /// A source read as one stream: everything it lists is kept under the stream, and
    /// the tab's sections are the followed genres its books are shelved under.
    /// </summary>
    [Trait("Name", "DiscoverServiceStreamTests")]
    [Trait("Category", "Application")]
    public sealed class DiscoverServiceStreamTests : BaseTests
    {
        private const string Source = DiscoverSources.UsenetIndex;
        private static readonly DiscoverSelectedSection Posts = new("posts", "Everything posted");

        private readonly Mock<IDiscoverRepository> _discover = new();
        private readonly Mock<IAudiobookRepository> _repository = new();
        private readonly Mock<IConfigurationService> _configuration = new();
        private readonly Mock<IDiscoverRefreshService> _refresh = new();
        private readonly ApplicationSettings _settings = new();
        private readonly List<DiscoverItem> _items = [];
        private readonly List<IReadOnlyCollection<string>> _kept = [];

        private DiscoverService BuildService()
        {
            _repository.Setup(r => r.GetAllAsync()).ReturnsAsync([]);
            _repository
                .Setup(r => r.GetAudiobookIdsWithFilesAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync((IReadOnlySet<int>)new HashSet<int>());
            _repository
                .Setup(r => r.GetAllSeriesMembershipsGroupedByAudiobookIdAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Dictionary<int, List<AudiobookSeriesMembership>>());
            _repository
                .Setup(r => r.GetSuggestionDismissalsAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync([]);
            _configuration.Setup(c => c.GetApplicationSettingsAsync()).ReturnsAsync(_settings);
            _configuration
                .Setup(c => c.SaveApplicationSettingsAsync(It.IsAny<ApplicationSettings>()))
                .Returns(Task.CompletedTask);
            _discover
                .Setup(d => d.GetSectionsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(
                [
                    new DiscoverSection { Source = Source, SectionId = Posts.Id, SectionName = Posts.Name, PagesFetched = 3 },
                ]);
            _discover
                .Setup(d => d.GetItemsAsync(
                    It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string source, IReadOnlyCollection<string> ids, CancellationToken _) =>
                    _items.Where(item => item.Source == source && ids.Contains(item.SectionId)).ToList());
            _discover
                .Setup(d => d.PruneSectionsAsync(
                    It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
                .Callback((string _, IReadOnlyCollection<string> keep, CancellationToken _) => _kept.Add(keep))
                .ReturnsAsync(0);
            _refresh.Setup(r => r.StatusFor(It.IsAny<string>())).Returns(DiscoverRefreshStatus.Idle);

            return new DiscoverService(
                _discover.Object,
                _repository.Object,
                _configuration.Object,
                _refresh.Object,
                new DiscoverSectionCatalogCache(),
                [new StreamReader()]);
        }

        private static DiscoverSelectedSection Genre(string name) => new(GenreSections.IdOf(name), name);

        private void Follow(params DiscoverSelectedSection[] sections) =>
            _settings.DiscoverSettingsJson = DiscoverSettings.Write(
                _settings.DiscoverSettingsJson, Source, new DiscoverSelection(sections, 5));

        private void Posted(string asin, string title, bool lookedUp, params string[] genres) =>
            _items.Add(new DiscoverItem
            {
                Id = _items.Count + 1,
                Source = Source,
                SectionId = Posts.Id,
                ExternalId = asin,
                Rank = _items.Count + 1,
                Page = 1,
                PostedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(-_items.Count),
                Enriched = lookedUp,
                Book = new DiscoverBook { Asin = lookedUp ? asin : null, Title = title, Authors = ["An Author"], Genres = [.. genres] }
            });

        [Fact]
        public async Task TheTabsSectionsAreTheFollowedGenres_EachHoldingTheStreamsBooksOfThatGenre()
        {
            Follow(Genre("Science Fiction"), Genre("Horror"));
            Posted("B1", "The Long Night", lookedUp: true, "Horror");
            Posted("B2", "Glass Harbor", lookedUp: true, "Science Fiction", "Horror");
            Posted("B3", "A Summer Affair", lookedUp: true, "Romance");
            Posted("B4", "Not Looked Up Yet", lookedUp: false);

            var feed = await BuildService().GetFeedAsync(Source);

            Assert.Equal(["Science Fiction", "Horror"], feed.Sections.Select(section => section.SectionName));
            Assert.Equal(["Glass Harbor"], feed.Sections[0].Books.Select(entry => entry.Book.Title));
            Assert.Equal(["The Long Night"], feed.Sections[1].Books.Select(entry => entry.Book.Title));

            // How far the stream has been read is how far every one of its sections has.
            Assert.All(feed.Sections, section => Assert.Equal(3, section.PagesFetched));
        }

        [Fact]
        public async Task TheBadgeCountsEachBookOnce()
        {
            Follow(Genre("Science Fiction"), Genre("Horror"));
            Posted("B1", "The Long Night", lookedUp: true, "Horror", "Science Fiction");
            Posted("B2", "Glass Harbor", lookedUp: true, "Science Fiction");

            var counts = (await BuildService().GetCountsAsync()).Single(entry => entry.Source == Source);

            Assert.Equal(2, counts.Total);
        }

        [Fact]
        public async Task UntickingAGenreKeepsWhatWasReadAndLookedUp()
        {
            Follow(Genre("Science Fiction"), Genre("Horror"));

            await BuildService().SaveSelectionAsync(Source, new SaveDiscoverSelectionRequest([Genre("Horror")], null));

            Assert.Equal([Posts.Id], Assert.Single(_kept));
        }

        private sealed class StreamReader : IDiscoverSourceReader
        {
            public string Source => DiscoverServiceStreamTests.Source;

            public DiscoverSelectedSection? Stream => Posts;

            public string? Shelve(DiscoverBook book, bool lookedUp, IReadOnlyList<DiscoverSelectedSection> followed) =>
                GenreSections.Shelve(book, lookedUp, followed);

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
    }
}
