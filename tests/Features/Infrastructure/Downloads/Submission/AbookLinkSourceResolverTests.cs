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

using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Infrastructure.Downloads.Submission
{
    [Trait("Name", "AbookLinkSourceResolverTests")]
    [Trait("Category", "Downloads")]
    public sealed class AbookLinkSourceResolverTests : BaseTests
    {
        [Fact]
        public void ANzbAlreadyInHandIsNotResolvedAgain()
        {
            // This claimed a candidate on the indexer's name alone, so a release prepared
            // earlier - its url stored and carried here as a locator - was resolved from
            // the forum post all over again, asking the indexes a question already
            // answered. With the token budget spent that throws, and the grab dies holding
            // a working url. Measured 2026-12-02: 7,758 Ready releases, every one with a
            // stored url, produced 66,652 of those and four downloads in a day.
            var prepared = Candidate(
                new DownloadSourceLocator(DownloadSourceLocatorKind.NzbUrl, "https://example.invalid/a.nzb"));

            Assert.False(Resolver().CanResolve(prepared));
        }

        [Fact]
        public void AnAbookCandidateWithNothingToSendIsStillResolved()
        {
            // The case the resolver exists for: a forum post and no url yet.
            Assert.True(Resolver().CanResolve(Candidate()));
        }

        [Fact]
        public void AnEmptyUrlDoesNotCountAsAnNzbInHand()
        {
            // A locator carrying nothing is not an answer, and treating it as one would
            // strand the book with no way to be fetched at all.
            var blank = Candidate(new DownloadSourceLocator(DownloadSourceLocatorKind.NzbUrl, "   "));

            Assert.True(Resolver().CanResolve(blank));
        }

        private static AbookLinkSourceResolver Resolver() =>
            new(new Mock<IAbookGrabResolver>().Object,
                new Mock<INzbFileDownloader>().Object,
                NullLogger<AbookLinkSourceResolver>.Instance);

        private static TrustedDownloadCandidate Candidate(params DownloadSourceLocator[] locators) =>
            new("abook:124509", "A book", "An author", "A book", "Abook.link", null, null, 0, null,
                new DownloadSourceDescriptor(1, "AbookLink", DownloadProtocol.Usenet, locators));
    }
}
