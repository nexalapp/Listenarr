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

namespace Listenarr.Tests.Features.Domain.Audiobooks.Conversion
{
    [Trait("Name", "ConversionSourceRetentionTests")]
    [Trait("Category", "Domain")]
    public sealed class ConversionSourceRetentionTests : BaseTests
    {
        [Theory]
        // Killing Floor: a whole series imported against one record.
        [InlineData(137.3, 1068, ConversionSourceDisposition.Archive)]
        // Mad Ship: one book at its listed length.
        [InlineData(34.0, 2040, ConversionSourceDisposition.Delete)]
        // A slower reading is still one book.
        [InlineData(11.5, 600, ConversionSourceDisposition.Delete)]
        [InlineData(12.1, 600, ConversionSourceDisposition.Archive)]
        // Shorter than listed: the sources are short by exactly as much.
        [InlineData(5.0, 600, ConversionSourceDisposition.Delete)]
        // Nothing to compare with.
        [InlineData(12.0, null, ConversionSourceDisposition.Delete)]
        [InlineData(106.2, null, ConversionSourceDisposition.Archive)]
        [InlineData(106.2, 0, ConversionSourceDisposition.Archive)]
        public void Resolve_DeletesOnlyWhatCouldBeOneBook(
            double hours,
            int? runtimeMinutes,
            ConversionSourceDisposition expected)
            => Assert.Equal(
                expected,
                ConversionSourceRetention.Resolve(
                    ConversionSourceDisposition.Delete,
                    TimeSpan.FromHours(hours),
                    runtimeMinutes));

        [Theory]
        [InlineData(ConversionSourceDisposition.Archive)]
        [InlineData(ConversionSourceDisposition.Keep)]
        public void Resolve_LeavesARecoverableChoiceAlone(ConversionSourceDisposition configured)
            => Assert.Equal(
                configured,
                ConversionSourceRetention.Resolve(configured, TimeSpan.FromHours(137), 1068));

        [Fact]
        public void DescribeKeptSources_SaysWhatDisagreed()
        {
            var listed = ConversionJobProcessor.DescribeKeptSources(TimeSpan.FromHours(137.3), 1068);
            Assert.Contains("runs 137.3 hours but is listed as 17.8", listed);

            var unlisted = ConversionJobProcessor.DescribeKeptSources(TimeSpan.FromHours(106.2), null);
            Assert.Contains("no listed runtime", unlisted);
        }
    }
}
