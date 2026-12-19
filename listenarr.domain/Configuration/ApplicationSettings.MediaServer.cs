namespace Listenarr.Domain.Configuration
{
    /// <summary>The media server Listenarr tells when a book's files change.</summary>
    public partial class ApplicationSettings
    {
        // Plex's address as this server reaches it, e.g. http://plex:32400. Empty means
        // Listenarr tells no media server anything.
        //
        // Plex reads an audiobook's album, author and summary only from the files' tags,
        // and only when it first sees an album: its scan notices moved and new files but
        // never re-reads the tags of an album it already has. So a tag write, a conversion
        // or a rename leaves Plex showing what the download arrived with until someone
        // refreshes that album by hand. Measured 2026-12-18: 1,276 albums whose files were
        // already correct and whose Plex titles were not.
        public string PlexServerUrl { get; set; } = string.Empty;

        // An X-Plex-Token with access to the server. Redacted like every other secret.
        public string PlexToken { get; set; } = string.Empty;
    }
}
