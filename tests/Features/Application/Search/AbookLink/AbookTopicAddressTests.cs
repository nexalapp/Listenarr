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

using Listenarr.Application.Search.AbookLink;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Application.Search.AbookLink
{
    [Trait("Name", "AbookTopicAddressTests")]
    [Trait("Category", "Application")]
    public sealed class AbookTopicAddressTests : BaseTests
    {
        [Theory]
        [InlineData("https://old.abook.link/book/index.php?topic=107230", "107230")]
        [InlineData("https://old.abook.link/book/index.php?topic=107230.0", "107230")]
        [InlineData("https://old.abook.link/book/index.php?topic=107230.msg4411#msg4411", "107230")]
        // The address a book listed before the forum moved still carries.
        [InlineData("https://abook.link/book/index.php?topic=107230", "107230")]
        [InlineData("https://abook.link/d/94704", "new:94704")]
        [InlineData("https://abook.link/d/94704-stanislaw-lem-solaris", "new:94704")]
        public void ATopicsAddressNamesTheTopicAndItsForum(string url, string reference) =>
            Assert.Equal(reference, AbookTopicRef.FromUrl(url)?.Reference);

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        // Once the catalogue has been asked, a book's own link is the catalogue's page.
        [InlineData("https://www.audible.com/pd/B0053ZT602")]
        [InlineData("https://old.abook.link/book/index.php?board=7.0")]
        [InlineData("https://abook.link/d/")]
        [InlineData("https://abook.link/u/somebody")]
        public void AnythingElseNamesNoTopic(string? url) =>
            Assert.Null(AbookTopicRef.FromUrl(url));

        [Fact]
        public void ASearchHitMustNameItsBook_AndAPostAlreadyKnownToBeABooksNeedNot()
        {
            var indexer = new Indexer { Id = 1, Name = "Abook.link", Implementation = "AbookLink" };
            var bare = new AbookCandidate(107230, "Stanislaw Lem - Solaris (2011) [M4B]", new AbookPost { SizeBytes = 300_000_000 });
            var request = new AbookCandidate(5, "Looking for Solaris", new AbookPost { Outcome = AbookParseOutcome.NotARelease });

            Assert.Null(AbookSearchResults.From(indexer, AbookSite.Old, bare));
            Assert.Null(AbookSearchResults.From(indexer, AbookSite.Old, request, mustNameItsBook: false));

            var own = AbookSearchResults.From(indexer, AbookSite.Old, bare, mustNameItsBook: false);
            Assert.NotNull(own);
            Assert.Equal("Stanislaw Lem - Solaris (2011) [M4B]", own.Title);
            Assert.Equal("107230", own.DownloadReference);
            Assert.Equal("abook:107230", own.Id);
            Assert.Equal(300_000_000, own.Size);
        }
    }
}
