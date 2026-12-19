namespace Listenarr.Application.Notifications.MediaServers
{
    /// <summary>
    /// Asks the configured media server to look at a book again after Listenarr changed
    /// its files.
    ///
    /// <para>
    /// Requests are fire and forget: they are collected in memory, coalesced per book over
    /// a few seconds, and sent by a background worker. A tag write, a conversion and a
    /// rename all finish durably before they ask, so a lost request (a restart, a server
    /// that is down) costs only a stale title in Plex, never a file.
    /// </para>
    /// </summary>
    public interface IMediaServerRefreshQueue
    {
        /// <summary>
        /// Refresh the book's albums once its files have settled.
        /// <paramref name="previousFolders"/> names folders the book's files have just
        /// left, so the server can drop what it still holds there.
        /// </summary>
        void Request(int audiobookId, IEnumerable<string>? previousFolders = null);
    }

    /// <summary>What a test of the media server connection found.</summary>
    public sealed record MediaServerConnectionResult(
        bool Success,
        string Message,
        IReadOnlyList<string> Libraries);

    /// <summary>Checks a media server address and token before they are saved.</summary>
    public interface IMediaServerConnectionTester
    {
        Task<MediaServerConnectionResult> TestAsync(
            string serverUrl,
            string token,
            CancellationToken cancellationToken = default);
    }
}
