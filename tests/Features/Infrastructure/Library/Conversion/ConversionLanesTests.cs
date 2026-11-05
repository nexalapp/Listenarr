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
using Listenarr.Infrastructure.Library.Conversion;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Infrastructure.Library.Conversion
{
    /// <summary>
    /// How many books convert at once.
    ///
    /// <para>
    /// One by default, which is what it always did. Measured 2026-11-05: an encode is
    /// about 1.2 cores of a 28-core machine at load 15, while the queue took in 255 jobs
    /// a day and finished 192 - growing by sixty a day with twenty-six cores spare.
    /// </para>
    /// <para>
    /// Clamped rather than trusted: the ceiling is disk, not CPU, since each lane reads
    /// dozens of MP3s and writes a gigabyte to the same cache device.
    /// </para>
    /// </summary>
    [Trait("Name", "ConversionLanesTests")]
    [Trait("Category", "Infrastructure")]
    public sealed class ConversionLanesTests : BaseTests
    {
        [Fact]
        public void OneLaneUnlessAskedOtherwise()
        {
            Assert.Equal(1, ConversionJobProcessor.LanesFrom(new ApplicationSettings()));
            Assert.Equal(1, ConversionJobProcessor.LanesFrom(null));
        }

        [Theory]
        [InlineData(2, 2)]
        [InlineData(3, 3)]
        [InlineData(4, 4)]
        public void WhatIsAskedForIsWhatRuns(int asked, int expected) =>
            Assert.Equal(expected, ConversionJobProcessor.LanesFrom(
                new ApplicationSettings { ConversionLanes = asked }));

        [Theory]
        // Nobody means "no conversions at all" by typing a zero into a lane count.
        [InlineData(0, 1)]
        [InlineData(-3, 1)]
        // And the disk is the ceiling, whatever the core count suggests.
        [InlineData(8, 4)]
        [InlineData(999, 4)]
        public void NonsenseIsClampedRatherThanObeyed(int asked, int expected) =>
            Assert.Equal(expected, ConversionJobProcessor.LanesFrom(
                new ApplicationSettings { ConversionLanes = asked }));
    }
}
