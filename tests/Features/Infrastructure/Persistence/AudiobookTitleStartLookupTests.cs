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
using Listenarr.Tests.Builders;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Infrastructure.Persistence
{
    /// <summary>
    /// Asking the library for a book by how its title begins, which is how auto-grab
    /// finds a record held under another identifier without reading every record.
    /// </summary>
    [Trait("Name", "AudiobookTitleStartLookupTests")]
    [Trait("Category", "Persistence")]
    public sealed class AudiobookTitleStartLookupTests : BaseTests
    {
        private async Task HoldAsync(params string[] titles)
        {
            foreach (var title in titles)
            {
                await _audiobookRepository.AddAsync(new AudiobookBuilder()
                    .WithBasePath(FileService.GetTempPath())
                    .WithTitle(title)
                    .Build());
            }
        }

        [Fact]
        public async Task EveryTitleBeginningWithTheWordsIsReturned_WhateverFollowsOrItsCase()
        {
            await HoldAsync("Season of Storms", "Season of Storms: A Witcher Novel", "SEASON OF STORMS (Booktrack)", "A Season of Storms", "Drive");

            var found = await _audiobookRepository.GetByTitleStartAsync("Season of Storms");

            Assert.Equal(
                ["SEASON OF STORMS (Booktrack)", "Season of Storms", "Season of Storms: A Witcher Novel"],
                found.Select(book => book.Title).Order(StringComparer.Ordinal));
        }

        [Fact]
        public async Task TheCharactersAPatternGivesMeaningToAreTakenLiterally()
        {
            await HoldAsync("100% Wolf", "1000 Years of Joys and Sorrows", "A_B", "AxB");

            Assert.Equal("100% Wolf", Assert.Single(await _audiobookRepository.GetByTitleStartAsync("100%")).Title);
            Assert.Equal("A_B", Assert.Single(await _audiobookRepository.GetByTitleStartAsync("A_B")).Title);
        }

        [Fact]
        public async Task NoWordsAskForNothing()
        {
            await HoldAsync("Drive");

            Assert.Empty(await _audiobookRepository.GetByTitleStartAsync("  "));
        }
    }
}
