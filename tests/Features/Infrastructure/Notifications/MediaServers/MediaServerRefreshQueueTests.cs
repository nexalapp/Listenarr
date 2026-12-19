using Listenarr.Infrastructure.Notifications.MediaServers;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Infrastructure.Notifications.MediaServers
{
    /// <summary>
    /// A conversion, its tag index and its audit each ask within seconds; the server
    /// should hear once, after the book has gone quiet, with every folder it left.
    /// </summary>
    [Trait("Name", "MediaServerRefreshQueueTests")]
    [Trait("Category", "MediaServer")]
    public sealed class MediaServerRefreshQueueTests : BaseTests
    {
        [Fact]
        public void TakeDue_RequestsForOneBook_AreSentOnceAfterTheQuietPeriod()
        {
            var clock = new SteppingClock();
            var queue = new MediaServerRefreshQueue(clock);

            queue.Request(5, ["/audiobooks/A/Old"]);
            clock.Advance(TimeSpan.FromSeconds(10));
            queue.Request(5, ["/audiobooks/A/Older"]);
            clock.Advance(TimeSpan.FromSeconds(10));

            // Ten seconds after the second request: still inside the quiet period.
            Assert.Empty(queue.TakeDue());

            clock.Advance(MediaServerRefreshQueue.Quiet);
            var due = Assert.Single(queue.TakeDue());
            Assert.Equal(5, due.AudiobookId);
            Assert.Equal(["/audiobooks/A/Old", "/audiobooks/A/Older"], due.PreviousFolders.Order());
            Assert.Empty(queue.TakeDue());
        }

        [Fact]
        public void Request_ANonsenseId_IsIgnored()
        {
            var clock = new SteppingClock();
            var queue = new MediaServerRefreshQueue(clock);

            queue.Request(0);

            Assert.Equal(0, queue.Count);
        }

        private sealed class SteppingClock : TimeProvider
        {
            private DateTimeOffset _now = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

            public override DateTimeOffset GetUtcNow() => _now;

            public void Advance(TimeSpan by) => _now += by;
        }
    }
}
