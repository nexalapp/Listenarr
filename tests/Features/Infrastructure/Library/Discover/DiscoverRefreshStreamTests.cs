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
    /// followed, it is the stream that is read, once.
    /// </summary>
    [Trait("Name", "DiscoverRefreshStreamTests")]
    [Trait("Category", "Infrastructure")]
    public sealed class DiscoverRefreshStreamTests : BaseTests
    {
        private const string Source = DiscoverSources.UsenetIndex;
        private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);
        private static readonly DiscoverSelectedSection Posts = new("posts", "Everything posted");

        private readonly Mock<IDiscoverRepository> _discover = new();
        private readonly Mock<IConfigurationService> _configuration = new();
        private readonly ApplicationSettings _settings = new();
        private readonly List<DiscoverSection> _sections = [];
        private readonly List<(string SectionId, int Pages, string? Error, DateTime FetchedAt)> _saved = [];
        private readonly List<(string SectionId, int Count)> _stored = [];
        private readonly StreamReader _reader = new();

        private DiscoverRefreshService BuildService()
        {
            _configuration.Setup(c => c.GetApplicationSettingsAsync()).ReturnsAsync(_settings);
            _discover
                .Setup(d => d.GetSectionsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string source, CancellationToken _) => _sections.Where(section => section.Source == source).ToList());
            _discover
                .Setup(d => d.GetUnresolvedAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync([]);
            _discover
                .Setup(d => d.UpsertItemsAsync(
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyList<DiscoverItem>>(), It.IsAny<CancellationToken>()))
                .Callback((string _, string section, IReadOnlyList<DiscoverItem> items, CancellationToken _) => _stored.Add((section, items.Count)))
                .ReturnsAsync(0);
            _discover
                .Setup(d => d.SaveSectionAsync(
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int?>(),
                    It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .Callback((string _, string section, string _, int pages, int? _, bool _, string? error, DateTime at, CancellationToken _) =>
                    _saved.Add((section, pages, error, at)))
                .Returns(Task.CompletedTask);

            var services = new ServiceCollection();
            services.AddSingleton(_discover.Object);
            services.AddSingleton(_configuration.Object);
            services.AddSingleton(new Mock<IDiscoverMetadataResolver>().Object);
            services.AddSingleton<IDiscoverSourceReader>(new QuietReader(DiscoverSources.AudibleCharts));
            services.AddSingleton<IDiscoverSourceReader>(new QuietReader(DiscoverSources.AbookLink));
            services.AddSingleton<IDiscoverSourceReader>(_reader);
            return new DiscoverRefreshService(
                services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
                NullLogger<DiscoverRefreshService>.Instance,
                new FixedClock());
        }

        private void FollowTwoGenres(int pages = 5) =>
            _settings.DiscoverSettingsJson = DiscoverSettings.Write(
                _settings.DiscoverSettingsJson,
                Source,
                new DiscoverSelection(
                [
                    new DiscoverSelectedSection(GenreSections.IdOf("Horror"), "Horror"),
                    new DiscoverSelectedSection(GenreSections.IdOf("Science Fiction"), "Science Fiction"),
                ],
                pages));

        private void StreamRead(int pages, DateTime at) =>
            _sections.Add(new DiscoverSection
            {
                Source = Source,
                SectionId = Posts.Id,
                SectionName = Posts.Name,
                PagesFetched = pages,
                LastFetchedAt = at
            });

        [Fact]
        public async Task WithTwoGenresFollowed_TheStreamIsReadOnce_AndKeptUnderItsOwnId()
        {
            FollowTwoGenres();
            _reader.Items = [new DiscoverPageItem("p1", new DiscoverBook { Title = "The Long Night" }, Resolved: false)];

            await BuildService().FetchNextNeededAsync();

            Assert.Equal([(Posts.Id, 1)], _reader.Requested);
            Assert.Equal([(Posts.Id, 1)], _stored);
        }

        [Fact]
        public async Task WithNothingFollowed_TheStreamIsNotRead()
        {
            Assert.Null(await BuildService().FetchNextNeededAsync());
            Assert.Empty(_reader.Requested);
        }

        [Fact]
        public async Task OnceItsHeadIsFresh_TheNextPageOfTheStreamIsRead()
        {
            FollowTwoGenres();
            StreamRead(pages: 2, Now.AddMinutes(-5));

            await BuildService().FetchNextNeededAsync();

            Assert.Equal([(Posts.Id, 3)], _reader.Requested);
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
