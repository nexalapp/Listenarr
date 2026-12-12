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

using Listenarr.Api.Dtos.ManualImport;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Api.Features.Downloads
{
    /// <summary>
    /// A step out of a folder is a segment that is "..", not two dots anywhere in a name.
    /// Four Found on disk rows could not be imported on 2026-12-12 because their release
    /// folders were named with dots for spaces.
    /// </summary>
    [Trait("Name", "ManualImportPathTraversalTests")]
    [Trait("Category", "Downloads")]
    public sealed class ManualImportPathTraversalTests : BaseTests
    {
        [Theory]
        [InlineData("/downloads/completed/Audiobooks/Tess.Gerritsen.-.Rizzoli..Isle.01/01.mp3")]
        [InlineData("/downloads/completed/Audiobooks/Men at war 1 - The Last Heroes../01.mp3")]
        [InlineData("/downloads/completed/Audiobooks/Robert Downey Jr./Chapter 1.mp3")]
        [InlineData("/downloads/completed/Audiobooks/...And Justice for All/01.mp3")]
        public void DotsInsideAName_AreAllowed(string path)
        {
            var item = new ManualImportItemDto { FullPath = path };

            Assert.Equal(path, item.FullPath);
        }

        [Theory]
        [InlineData("/downloads/completed/../../etc/passwd")]
        [InlineData("../secret.mp3")]
        [InlineData("/downloads/./completed/a.mp3")]
        [InlineData("C:\\downloads\\..\\windows\\a.mp3")]
        public void AStepOutOrInPlace_IsRefused(string path) =>
            Assert.Throws<ArgumentException>(() => new ManualImportItemDto { FullPath = path });
    }
}
