using Listenarr.Application.Audiobooks.Suggestions;
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Application.Downloads
{
    /// <summary>Lifting a block is only half of trying a release again.</summary>
    [Trait("Name", "ReleaseUnblockServiceTests")]
    [Trait("Category", "Downloads")]
    public sealed class ReleaseUnblockServiceTests : BaseTests
    {
        private readonly Dictionary<int, BlockedRelease> _blocks = [];
        private readonly Dictionary<string, SuggestionRelease> _releases = new(StringComparer.OrdinalIgnoreCase);
        private readonly Mock<IAudiobookRepository> _audiobooks = new();

        [Fact]
        public async Task UnblockingARelease_MakesTheBooksCheckDueNow()
        {
            // Recorded as held by nobody when the grab failed, and left for a week.
            Blocked(1134, audiobookId: 7);
            Book(7, "B0LOSTONES");
            _releases["B0LOSTONES"] = new SuggestionRelease
            {
                Asin = "B0LOSTONES",
                Status = SuggestionReleaseStatus.NotFound,
                CheckedAt = new DateTime(2026, 12, 6, 16, 14, 20, DateTimeKind.Utc),
                Detail = "Every indexer was asked after a failed grab and none held a release this book could use.",
            };

            Assert.True(await Build().UnblockAsync(1134));

            Assert.Empty(_blocks);
            Assert.Equal(DateTime.MinValue, _releases["B0LOSTONES"].CheckedAt);
        }

        [Fact]
        public async Task AReleaseWrittenOffForItsBlock_StopsSayingSo()
        {
            Blocked(1016, audiobookId: 7);
            Book(7, "B1");
            _releases["B1"] = new SuggestionRelease
            {
                Asin = "B1",
                Status = SuggestionReleaseStatus.Found,
                CheckedAt = new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc),
                Preparation = ReleasePreparationState.Unresolvable,
                PreparationDetail = "Blocked on 2026-12-02 after a Password failure. Unblock it to try this release again.",
            };

            Assert.Equal(1, await Build().UnblockAudiobookAsync(7));

            Assert.Equal(ReleasePreparationState.NotPrepared, _releases["B1"].Preparation);
            Assert.Null(_releases["B1"].PreparationDetail);
            Assert.Equal(DateTime.MinValue, _releases["B1"].CheckedAt);
        }

        [Fact]
        public async Task AReleaseWrittenOffForAnotherReason_KeepsItsReason()
        {
            Blocked(5, audiobookId: 7);
            Book(7, "B1");
            _releases["B1"] = new SuggestionRelease
            {
                Asin = "B1",
                Status = SuggestionReleaseStatus.Found,
                Preparation = ReleasePreparationState.Unresolvable,
                PreparationDetail = "No free index holds this release. Supply an NZB file to continue.",
            };

            await Build().UnblockAsync(5);

            Assert.Equal(ReleasePreparationState.Unresolvable, _releases["B1"].Preparation);
        }

        [Fact]
        public async Task ABlockThatIsNotThere_ChangesNothing()
        {
            Book(7, "B1");
            _releases["B1"] = new SuggestionRelease { Asin = "B1", CheckedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc) };

            Assert.False(await Build().UnblockAsync(404));
            Assert.Equal(0, await Build().UnblockAudiobookAsync(7));

            Assert.Equal(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), _releases["B1"].CheckedAt);
        }

        [Fact]
        public async Task ABookWithNoStoredAnswer_IsStillUnblocked()
        {
            Blocked(9, audiobookId: 8);
            Book(8, null);

            Assert.True(await Build().UnblockAsync(9));
            Assert.Empty(_blocks);
        }

        private ReleaseUnblockService Build()
        {
            var blocklist = new Mock<IReleaseBlocklistRepository>();
            blocklist.Setup(b => b.FindAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((int id, CancellationToken _) => _blocks.GetValueOrDefault(id));
            blocklist.Setup(b => b.DeleteAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((int id, CancellationToken _) => _blocks.Remove(id));
            blocklist.Setup(b => b.DeleteForAudiobookAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((int audiobookId, CancellationToken _) =>
                {
                    var ids = _blocks.Values.Where(block => block.AudiobookId == audiobookId).Select(block => block.Id).ToList();
                    ids.ForEach(id => _blocks.Remove(id));
                    return ids.Count;
                });

            var releases = new Mock<ISuggestionReleaseRepository>();
            releases.Setup(r => r.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string key, CancellationToken _) => _releases.GetValueOrDefault(key));
            releases.Setup(r => r.SaveAsync(It.IsAny<SuggestionRelease>(), It.IsAny<CancellationToken>()))
                .Callback<SuggestionRelease, CancellationToken>((release, _) => _releases[release.Asin] = release)
                .Returns(Task.CompletedTask);

            return new ReleaseUnblockService(
                blocklist.Object, _audiobooks.Object, releases.Object, NullLogger<ReleaseUnblockService>.Instance);
        }

        private void Blocked(int id, int audiobookId) =>
            _blocks[id] = new BlockedRelease { Id = id, AudiobookId = audiobookId, ReleaseTitle = "A release" };

        private void Book(int id, string? asin) =>
            _audiobooks.Setup(a => a.GetByIdAsync(id)).ReturnsAsync(new Audiobook { Id = id, Title = "A Book", Asin = asin });
    }
}
