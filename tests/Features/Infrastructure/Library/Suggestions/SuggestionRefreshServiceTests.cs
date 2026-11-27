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

using Listenarr.Infrastructure.Library.Suggestions;
using Microsoft.Extensions.Logging.Abstractions;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Infrastructure.Library.Suggestions
{
    [Trait("Name", "SuggestionRefreshServiceTests")]
    [Trait("Category", "Suggestions")]
    public sealed class SuggestionRefreshServiceTests : BaseTests
    {
        [Fact]
        public async Task TwoSpellingsOfOneAuthorDoNotFailTheWholeCycle()
        {
            // "George R.R. Martin" and "George R. R. Martin" both reduce to
            // "george rr martin", and keying the cache on that threw. The throw failed the
            // whole catalog cycle, every cycle: measured 2026-11-27 it had been failing
            // sixty times an hour for days, each attempt re-reading the catalogue first -
            // 624,675 book reads across 2,176 titles - while the check runners sat idle
            // behind it. One duplicate name stopped the queue.
            var service = Build(
                library: [Book("The Winds of Winter", "George R.R. Martin")],
                cachedAuthors:
                [
                    Author("George R.R. Martin", fetched: new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc)),
                    Author("George R. R. Martin", fetched: new DateTime(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc)),
                ]);

            var exception = await Record.ExceptionAsync(() => service.FetchNextNeededAsync());

            Assert.Null(exception);
        }

        [Fact]
        public async Task TheFreshestOfTwoSpellingsDecidesWhetherTheWorkIsStale()
        {
            // Which row wins matters: the question asked of it is whether the entry is
            // stale, so the staler spelling would re-request a catalogue already fetched.
            var fresh = DateTime.UtcNow.AddDays(-1);
            var service = Build(
                library: [Book("A Dance with Dragons", "George R.R. Martin")],
                cachedAuthors:
                [
                    Author("George R.R. Martin", fetched: DateTime.UtcNow.AddDays(-400)),
                    Author("George R. R. Martin", fetched: fresh),
                ]);

            // Nothing is due, because the fresher of the two is inside the window.
            var next = await service.FetchNextNeededAsync();

            Assert.Null(next);
        }

        private static SuggestionRefreshService Build(
            IReadOnlyList<Audiobook> library,
            IReadOnlyList<AuthorCacheEntry> cachedAuthors)
        {
            var repository = new Mock<IAudiobookRepository>();
            repository.Setup(r => r.GetAllAsync()).ReturnsAsync(library.ToList());
            repository
                .Setup(r => r.GetAllSeriesMembershipsGroupedByAudiobookIdAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Dictionary<int, List<AudiobookSeriesMembership>>());
            repository
                .Setup(r => r.GetAllCachedAuthorsAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(cachedAuthors.ToList());
            repository
                .Setup(r => r.GetAllCachedSeriesAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new List<SeriesCacheEntry>());

            // The fetch itself is not what is under test; only that the cycle reaches it.
            var authors = new Mock<IAuthorCatalogService>();
            var seriesCatalog = new Mock<ISeriesCatalogService>();

            var services = new ServiceCollection();
            services.AddSingleton(repository.Object);
            services.AddSingleton(authors.Object);
            services.AddSingleton(seriesCatalog.Object);
            var provider = services.BuildServiceProvider();

            return new SuggestionRefreshService(
                provider.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<SuggestionRefreshService>.Instance);
        }

        private static Audiobook Book(string title, string author) =>
            new() { Id = 1, Title = title, Authors = [author] };

        // Freshness wants a catalogue with ratings and descriptions in it, not just a
        // recent timestamp, so a usable entry carries one book that has both.
        private static AuthorCacheEntry Author(string name, DateTime fetched) =>
            new()
            {
                AuthorName = name,
                AuthorNameNormalized = name.ToLowerInvariant(),
                LastFetchedAt = fetched,
                UpdatedAt = fetched,
                CatalogBooks =
                [
                    new CachedAuthorCatalogBook
                    {
                        Title = "A catalogued book",
                        RatingOverall = 4.5,
                        Description = "Something was stored for it.",
                    },
                ],
            };
    }
}
