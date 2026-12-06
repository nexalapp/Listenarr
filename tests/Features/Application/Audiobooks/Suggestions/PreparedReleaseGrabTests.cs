using System.Text.Json;
using Listenarr.Application.Audiobooks.Suggestions;
using Listenarr.Application.Search.AbookLink;
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Application.Audiobooks.Suggestions
{
    /// <summary>
    /// A release prepared ahead of time is sent from its stored address, so the password
    /// its post gave has to be stored and sent with it.
    /// </summary>
    [Trait("Name", "PreparedReleaseGrabTests")]
    [Trait("Category", "Suggestions")]
    public sealed class PreparedReleaseGrabTests : BaseTests
    {
        private const string Url = "https://nzbindex.example/x.nzb";

        private readonly Dictionary<string, SuggestionRelease> _stored = new(StringComparer.OrdinalIgnoreCase);
        private readonly Mock<IDownloadService> _downloads = new();
        private readonly List<TrustedDownloadCandidate> _sent = [];
        private readonly StubGate _old = new(AbookSite.Old);
        private readonly StubGate _new = new(AbookSite.New);

        [Fact]
        public async Task APreparedReleaseIsSentWithThePasswordItsPostGave()
        {
            Ready("B1", "abook:new:112329", "new:112329", new PreparedNzb(Url, "s3cr&t").Pack());

            Assert.True(await Build().GrabStoredAsync(Book("B1")));

            var candidate = Assert.Single(_sent);
            Assert.Equal("s3cr&t", candidate.SourceDescriptor.ArchivePassword);
            Assert.Contains(candidate.SourceDescriptor.Locators,
                locator => locator.Kind == DownloadSourceLocatorKind.NzbUrl && locator.Value == Url);
            // Known already: the post is not opened again to send it.
            Assert.Empty(_new.Read);
        }

        [Fact]
        public async Task APostThatGaveNoPasswordIsSentWithoutOne_AndWithoutAskingAgain()
        {
            Ready("B1", "abook:71604", "71604", new PreparedNzb(Url, null).Pack());

            Assert.True(await Build().GrabStoredAsync(Book("B1")));

            Assert.Null(Assert.Single(_sent).SourceDescriptor.ArchivePassword);
            Assert.Empty(_old.Read);
        }

        [Fact]
        public async Task OnePreparedBeforePasswordsWereKept_ReadsItsPostOnce_AndKeepsWhatItSays()
        {
            // The address by itself, which is all that was stored before.
            Ready("B1", "abook:71604", "71604", Url);
            _old.Posts[71604] = new AbookPost { SearchString = "payload", Password = "from-the-post" };
            var service = Build();

            Assert.True(await service.GrabStoredAsync(Book("B1")));

            Assert.Equal("from-the-post", Assert.Single(_sent).SourceDescriptor.ArchivePassword);
            Assert.Equal(new PreparedNzb(Url, "from-the-post"), Kept("B1"));

            // Stored now, so a second send asks the forum nothing.
            Assert.True(await service.GrabStoredAsync(Book("B1")));
            Assert.Equal([71604], _old.Read);
        }

        [Fact]
        public async Task OnePreparedBefore_WhosePostCannotBeRead_WaitsAndIsNotBlamed()
        {
            Ready("B1", "abook:71604", "71604", Url);
            _old.Unreachable = true;

            Assert.False(await Build().GrabStoredAsync(Book("B1")));

            // Sent blind it fails at the unpack four times in ten and is blocked for it.
            Assert.Empty(_sent);
            Assert.Equal(ReleasePreparationState.Ready, _stored["B1"].Preparation);
        }

        [Fact]
        public async Task OnePreparedBefore_WhosePostIsShutAgain_IsPreparedAfresh()
        {
            Ready("B1", "abook:new:94704", "new:94704", Url);
            _new.Posts[94704] = new AbookPost { Title = "A Book" };

            Assert.False(await Build().GrabStoredAsync(Book("B1")));

            Assert.Empty(_sent);
            Assert.Equal(ReleasePreparationState.NotPrepared, _stored["B1"].Preparation);
        }

        [Fact]
        public async Task AnIndexersOwnNzbNeedsNoPassword_AndNoPostIsLookedFor()
        {
            Ready("B1", "geek-42", null, Url);

            Assert.True(await Build().GrabStoredAsync(Book("B1")));

            Assert.Null(Assert.Single(_sent).SourceDescriptor.ArchivePassword);
            Assert.Empty(_old.Read);
            Assert.Empty(_new.Read);
        }

        [Theory]
        [InlineData("https://nzbindex.example/x.nzb", null)]
        [InlineData("https://nzbindex.example/x.nzb", "s3cr&t \"quoted\" {braces}")]
        public void TheStoredFormGivesBackWhatWasPutIn(string url, string? password)
        {
            var read = PreparedNzb.Unpack(new PreparedNzb(url, password).Pack());

            Assert.Equal(new PreparedNzb(url, password), read);
            Assert.True(read.PasswordKnown);
        }

        [Fact]
        public void AnAddressByItselfIsOneWhosePasswordWasNeverRecorded()
        {
            var read = PreparedNzb.Unpack(Url);

            Assert.Equal(Url, read.Url);
            Assert.Null(read.Password);
            Assert.False(read.PasswordKnown);
        }

        [Fact]
        public void APasswordIsNotPrinted()
        {
            var descriptor = new DownloadSourceDescriptor(1, "AbookLink", DownloadProtocol.Usenet, [])
            {
                ArchivePassword = "s3cr&t"
            };

            Assert.DoesNotContain("s3cr&t", descriptor.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("s3cr&t", new PreparedNzb(Url, "s3cr&t").ToString(), StringComparison.Ordinal);
        }

        private SuggestionReleaseService Build()
        {
            var store = new Mock<ISuggestionReleaseRepository>();
            store.Setup(s => s.SaveAsync(It.IsAny<SuggestionRelease>(), It.IsAny<CancellationToken>()))
                .Callback<SuggestionRelease, CancellationToken>((release, _) => _stored[release.Asin] = release)
                .Returns(Task.CompletedTask);
            store.Setup(s => s.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string key, CancellationToken _) => _stored.GetValueOrDefault(key));
            _downloads
                .Setup(d => d.SendToDownloadClientAsync(
                    It.IsAny<TrustedDownloadCandidate>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<bool>(), It.IsAny<bool>()))
                .Callback<TrustedDownloadCandidate, string?, int?, bool, bool>((candidate, _, _, _, _) => _sent.Add(candidate))
                .ReturnsAsync("download-1");

            return new SuggestionReleaseService(
                Mock.Of<ISearchService>(), Mock.Of<IIndexerRepository>(), Mock.Of<IQualityProfileService>(),
                new Marking(), store.Object, _downloads.Object, Mock.Of<IAbookLinkBrowser>(),
                NullLogger<SuggestionReleaseService>.Instance,
                gates: new Gates(_old, _new));
        }

        private void Ready(string key, string resultId, string? reference, string storedNzb) =>
            _stored[key] = new SuggestionRelease
            {
                Asin = key,
                Status = SuggestionReleaseStatus.Found,
                IndexerName = "Abook.link",
                ReleaseTitle = "An Author - A Book (2026)",
                Preparation = ReleasePreparationState.Ready,
                ProtectedNzbUrl = "protected:" + storedNzb,
                ProtectedResult = "protected:" + JsonSerializer.Serialize(new IndexerSearchResult
                {
                    Id = resultId,
                    Title = "An Author - A Book (2026)",
                    DownloadReference = reference,
                    DownloadType = "Usenet",
                    Source = "Abook.link",
                }),
            };

        private PreparedNzb Kept(string key) =>
            PreparedNzb.Unpack(_stored[key].ProtectedNzbUrl!["protected:".Length..]);

        private static Audiobook Book(string asin) => new() { Id = 7, Title = "A Book", Asin = asin };

        private sealed class Marking : ISecretProtector
        {
            public string Protect(string plaintext) => "protected:" + plaintext;
            public string Unprotect(string protectedValue) => protectedValue["protected:".Length..];
        }

        private sealed class Gates(params IAbookReleaseGate[] gates) : IAbookReleaseGates
        {
            public IAbookReleaseGate For(AbookSite site) => gates.Single(gate => gate.Site == site);
        }

        /// <summary>A forum's posts as this account sees them, and a note of which were opened.</summary>
        private sealed class StubGate(AbookSite site) : IAbookReleaseGate
        {
            public AbookSite Site => site;
            public Dictionary<int, AbookPost> Posts { get; } = [];
            public List<int> Read { get; } = [];
            public bool Unreachable { get; set; }

            public Task<AbookGateReading> ReadAsync(int topicId, CancellationToken ct = default)
            {
                Read.Add(topicId);
                return Task.FromResult(Unreachable || !Posts.TryGetValue(topicId, out var post)
                    ? AbookGateReading.Failed("Open topic", "The forum did not answer.")
                    : new AbookGateReading(true, null, null, post, null));
            }

            public Task<AbookGateReading> ThankAsync(int topicId, CancellationToken ct = default) =>
                throw new InvalidOperationException("Sending a prepared release never presses thank.");
        }
    }
}
