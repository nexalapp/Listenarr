using System.Collections.Concurrent;

namespace Listenarr.Infrastructure.Notifications.MediaServers
{
    /// <summary>
    /// Holds refresh requests until a book has been quiet for a moment.
    ///
    /// A conversion is followed within seconds by its tag index, audit and probe, and a
    /// rename by a scan; each may ask again. Waiting for the requests to stop means one
    /// refresh per book rather than one per step, and it gives the file system time to
    /// show the files the server is about to be asked for.
    /// </summary>
    public sealed class MediaServerRefreshQueue(TimeProvider timeProvider) : IMediaServerRefreshQueue
    {
        public static readonly TimeSpan Quiet = TimeSpan.FromSeconds(15);

        // A ceiling so a server left unconfigured while the library churns cannot grow
        // this without bound. A request past it is dropped: the cost is a stale title.
        private const int Capacity = 20_000;

        private readonly ConcurrentDictionary<int, Pending> _pending = new();

        public void Request(int audiobookId, IEnumerable<string>? previousFolders = null)
        {
            if (audiobookId <= 0 || (_pending.Count >= Capacity && !_pending.ContainsKey(audiobookId)))
            {
                return;
            }

            var due = timeProvider.GetUtcNow() + Quiet;
            var previous = previousFolders?.Where(f => !string.IsNullOrWhiteSpace(f)).ToArray() ?? [];
            _pending.AddOrUpdate(
                audiobookId,
                _ => new Pending(due, new HashSet<string>(previous, StringComparer.Ordinal)),
                (_, existing) =>
                {
                    lock (existing.PreviousFolders)
                    {
                        existing.PreviousFolders.UnionWith(previous);
                    }

                    return existing with { Due = due };
                });
        }

        /// <summary>Removes and returns every request whose quiet period has passed.</summary>
        public IReadOnlyList<MediaServerRefreshRequest> TakeDue()
        {
            var now = timeProvider.GetUtcNow();
            var due = new List<MediaServerRefreshRequest>();
            foreach (var (id, pending) in _pending)
            {
                if (pending.Due > now || !_pending.TryRemove(new KeyValuePair<int, Pending>(id, pending)))
                {
                    continue;
                }

                string[] previous;
                lock (pending.PreviousFolders)
                {
                    previous = [.. pending.PreviousFolders];
                }

                due.Add(new MediaServerRefreshRequest(id, previous));
            }

            return due;
        }

        public int Count => _pending.Count;

        private sealed record Pending(DateTimeOffset Due, HashSet<string> PreviousFolders);
    }

    public sealed record MediaServerRefreshRequest(int AudiobookId, IReadOnlyList<string> PreviousFolders);
}
