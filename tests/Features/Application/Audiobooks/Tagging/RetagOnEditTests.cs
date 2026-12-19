using Listenarr.Application.Audiobooks.Tagging;
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Application.Audiobooks.Tagging
{
    /// <summary>
    /// An edit to a record reaches the book's files: the fields a tag write reads are
    /// compared before and after, and a difference queues an automatic write.
    /// </summary>
    [Trait("Name", "RetagOnEditTests")]
    [Trait("Category", "Tagging")]
    public sealed class RetagOnEditTests : BaseTests
    {
        private readonly Mock<ITagQueueService> _queue = new();

        private RetagOnEdit Build() => new(_queue.Object, NullLogger<RetagOnEdit>.Instance);

        private static Audiobook Book() => new()
        {
            Id = 7,
            Title = "Hunted",
            Authors = ["Kevin Hearne"],
            Narrators = ["Luke Daniels"],
            Series = "Iron Druid Chronicles",
            SeriesNumber = "6",
            SeriesMemberships =
            [
                new AudiobookSeriesMembership { SeriesName = "Iron Druid Chronicles", SeriesNumber = "6", IsPrimary = true }
            ]
        };

        [Fact]
        public void Fingerprint_ASeriesAddedByARefresh_ChangesIt()
        {
            var book = new Audiobook { Title = "Her Home", Authors = ["Brenna Ehrlich"] };
            var before = TaggedFields.Fingerprint(book);

            book.SeriesMemberships = [new AudiobookSeriesMembership { SeriesName = "Haunted Places", SeriesNumber = "2", IsPrimary = true }];

            Assert.NotEqual(before, TaggedFields.Fingerprint(book));
        }

        [Fact]
        public void Fingerprint_FieldsNoTagReads_DoNotChangeIt()
        {
            var book = Book();
            var before = TaggedFields.Fingerprint(book);

            book.Monitored = !book.Monitored;
            book.Runtime = 600;
            book.ImageUrl = "https://example.invalid/cover.jpg";

            Assert.Equal(before, TaggedFields.Fingerprint(book));
        }

        [Fact]
        public void Fingerprint_ANarratorAdopted_ChangesIt()
        {
            var book = Book();
            var before = TaggedFields.Fingerprint(book);

            book.Narrators = ["Christopher Ragland"];

            Assert.NotEqual(before, TaggedFields.Fingerprint(book));
        }

        [Fact]
        public async Task QueueIfChangedAsync_TaggedFieldsChanged_QueuesAnAutomaticWrite()
        {
            _queue
                .Setup(q => q.EnqueueAsync(7, TagTrigger.Automatic, null, null, null, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new TagEnqueueResult(TagEnqueueOutcome.Queued, Guid.NewGuid()));

            await Build().QueueIfChangedAsync(7, "before", "after", "edited");

            _queue.Verify(
                q => q.EnqueueAsync(7, TagTrigger.Automatic, null, null, null, It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Fact]
        public async Task QueueIfChangedAsync_NothingTaggedChanged_QueuesNothing()
        {
            await Build().QueueIfChangedAsync(7, "same", "same", "edited");

            _queue.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task QueueIfChangedAsync_TheQueueThrows_DoesNotFailTheEdit()
        {
            _queue
                .Setup(q => q.EnqueueAsync(It.IsAny<int>(), It.IsAny<TagTrigger>(), null, null, null, It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("database is locked"));

            await Build().QueueIfChangedAsync(7, "before", "after", "edited");
        }
    }
}
