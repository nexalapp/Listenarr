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
    /// A source read as one stream: a looked-up post stands under the followed genre it
    /// was shelved on, so the tab is drawn from those alone, and the reading progress
    /// is the stream's.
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
        private readonly List<Func<DiscoverItem, string?>> _shelvings = [];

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
                    new DiscoverSection { Source = Source, SectionId = Posts.Id, SectionName = Posts.Name, PagesFetched = 37 },
                ]);
            _discover
                .Setup(d => d.GetItemsAsync(
                    It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string source, IReadOnlyCollection<string> ids, CancellationToken _) =>
                    _items.Where(item => item.Source == source && ids.Contains(item.SectionId)).ToList());
            _discover
                .Setup(d => d.ShelveAsync(
                    It.IsAny<string>(), It.IsAny<Func<DiscoverItem, string?>>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
                .Callback((string _, Func<DiscoverItem, string?> shelf, int? _, CancellationToken _) => _shelvings.Add(shelf))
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

        /// <summary>A post as the refresher leaves it: under the stream, or under a genre once shelved there.</summary>
        private DiscoverItem Posted(string asin, string title, string? shelvedUnder, params string[] genres)
        {
            var item = new DiscoverItem
            {
                Id = _items.Count + 1,
                Source = Source,
                SectionId = shelvedUnder is null ? Posts.Id : GenreSections.IdOf(shelvedUnder),
                ExternalId = asin,
                Rank = _items.Count + 1,
                Page = 1,
                PostedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(-_items.Count),
                Enriched = true,
                Book = new DiscoverBook { Asin = asin, Title = title, Authors = ["An Author"], Genres = [.. genres] }
            };
            _items.Add(item);
            return item;
        }

        [Fact]
        public async Task TheTabsSectionsAreTheFollowedGenres_DrawnFromWhatWasShelvedUnderEach()
        {
            Follow(Genre("Science Fiction"), Genre("Horror"));
            Posted("B1", "The Long Night", "Horror", "Horror");
            Posted("B2", "Glass Harbor", "Science Fiction", "Science Fiction", "Horror");
            Posted("B3", "A Summer Affair", null, "Romance");

            var feed = await BuildService().GetFeedAsync(Source);

            Assert.Equal(["Science Fiction", "Horror"], feed.Sections.Select(section => section.SectionName));
            Assert.Equal(["Glass Harbor"], feed.Sections[0].Books.Select(entry => entry.Book.Title));
            Assert.Equal(["The Long Night"], feed.Sections[1].Books.Select(entry => entry.Book.Title));

            // The mass of posts in no followed genre is never read back to draw the tab.
            _discover.Verify(d => d.GetItemsAsync(
                Source,
                It.Is<IReadOnlyCollection<string>>(ids => !ids.Contains(Posts.Id)),
                It.IsAny<CancellationToken>()));
        }

        [Fact]
        public async Task ASectionsPagesAreOfItsOwnBooks_NotHowFarTheStreamHasBeenRead()
        {
            Follow(Genre("Science Fiction"), Genre("Horror"));
            for (var index = 0; index < 45; index++)
            {
                Posted($"S{index}", $"Science fiction {index}", "Science Fiction", "Science Fiction");
            }

            Posted("H1", "The Long Night", "Horror", "Horror");

            var feed = await BuildService().GetFeedAsync(Source);

            // Forty-five books at twenty a page is two full pages; one book is none yet.
            Assert.Equal([2, 0], feed.Sections.Select(section => section.PagesFetched));
        }

        [Fact]
        public async Task ChangingTheFollowedGenresMovesBooksToWhereTheyNowBelong_AndForgetsNothing()
        {
            Follow(Genre("Science Fiction"), Genre("Horror"));
            var both = Posted("B2", "Glass Harbor", "Science Fiction", "Science Fiction", "Horror");
            var romance = Posted("B3", "A Summer Affair", null, "Romance");

            await BuildService().SaveSelectionAsync(Source, new SaveDiscoverSelectionRequest([Genre("Horror")], null));

            var shelf = Assert.Single(_shelvings);
            Assert.Equal(GenreSections.IdOf("Horror"), shelf(both));
            Assert.Equal(Posts.Id, shelf(romance));
            _discover.Verify(
                d => d.PruneSectionsAsync(It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()),
                Times.Never);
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
