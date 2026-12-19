using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.Notifications.MediaServers
{
    /// <summary>What one refresh did, for the log and for tests.</summary>
    public sealed record PlexRefreshOutcome(
        int FoldersScanned,
        int AlbumsRefreshed,
        bool SectionScanned,
        bool FilesSeen);

    /// <summary>
    /// Brings Plex up to date with one book: scan where its files are and were, wait until
    /// Plex holds the current files, then re-read every album those files belong to.
    /// </summary>
    public sealed class PlexBookRefresher(
        PlexClient plex,
        TimeProvider timeProvider,
        ILogger<PlexBookRefresher> logger)
    {
        /// <summary>How long to wait for Plex to pick up files a scan was asked to find.</summary>
        public static readonly TimeSpan SettleTimeout = TimeSpan.FromMinutes(2);

        public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

        /// <summary>How often to look again while waiting. Shortened by tests.</summary>
        public TimeSpan PollEvery { get; init; } = PollInterval;

        // Roots learned from earlier matches, keyed by server. Shared across refreshes:
        // they are a fact about two mounts, not about a book.
        private static readonly ConcurrentDictionary<string, (string Local, string Server)> LearnedRoots = new();

        public async Task<PlexRefreshOutcome> RefreshAsync(
            string serverUrl,
            string token,
            IReadOnlyList<string> currentFiles,
            IReadOnlyList<string> previousFolders,
            CancellationToken cancellationToken)
        {
            var sections = await plex.GetMusicSectionsAsync(serverUrl, token, cancellationToken);
            if (sections.Count == 0)
            {
                logger.LogDebug("Plex at {Server} has no music libraries; nothing to refresh", serverUrl);
                return new PlexRefreshOutcome(0, 0, false, false);
            }

            var currentFolders = currentFiles
                .Select(PlexPaths.Parent)
                .Where(folder => folder != null)
                .Select(folder => folder!)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            var expected = currentFolders.ToDictionary(
                folder => folder,
                folder => currentFiles
                    .Where(file => string.Equals(PlexPaths.Parent(file), folder, StringComparison.Ordinal))
                    .Select(PlexPaths.FileName)
                    .ToHashSet(StringComparer.Ordinal),
                StringComparer.Ordinal);

            // Learn the roots from whatever Plex already holds of the book before scanning.
            var held = await FindAsync(serverUrl, token, sections, currentFolders, cancellationToken);
            foreach (var (folder, tracks) in held)
            {
                var serverFolder = tracks.Select(t => PlexPaths.Parent(t.Track.File)).FirstOrDefault(p => p != null);
                if (serverFolder != null && PlexPaths.LearnRoots(folder, serverFolder) is { } roots)
                {
                    LearnedRoots[serverUrl] = roots;
                }
            }

            // Scan each folder's parent: it covers a book folder that was created, renamed
            // or emptied, which a scan of the book folder alone cannot see from inside.
            var learned = LearnedRoots.TryGetValue(serverUrl, out var known) ? new[] { known } : [];
            var locations = sections.SelectMany(s => s.Locations).ToList();
            var parents = currentFolders
                .Concat(previousFolders)
                .Select(PlexPaths.Parent)
                .Where(parent => parent != null)
                .Distinct(StringComparer.Ordinal);

            var scanned = 0;
            var sectionScanned = false;
            foreach (var parent in parents)
            {
                var serverPath = PlexPaths.ToServerPath(parent!, learned, locations);
                var section = serverPath == null
                    ? null
                    : sections.FirstOrDefault(s => s.Locations.Any(l =>
                        serverPath.StartsWith(l.TrimEnd('/') + "/", StringComparison.Ordinal)
                        || string.Equals(serverPath, l.TrimEnd('/'), StringComparison.Ordinal)));

                if (serverPath != null && section != null)
                {
                    await plex.ScanPathAsync(serverUrl, token, section.Key, serverPath, cancellationToken);
                    scanned++;
                }
                else if (!sectionScanned)
                {
                    foreach (var each in sections)
                    {
                        await plex.ScanSectionAsync(serverUrl, token, each.Key, cancellationToken);
                    }

                    sectionScanned = true;
                }
            }

            // A scan runs in the background on Plex's side. Wait until it holds every
            // current file of the book; a tag write in place is there already.
            var deadline = timeProvider.GetUtcNow() + SettleTimeout;
            var filesSeen = AllPresent(held, expected);
            while (!filesSeen && timeProvider.GetUtcNow() < deadline)
            {
                await Task.Delay(PollEvery, timeProvider, cancellationToken);
                held = await FindAsync(serverUrl, token, sections, currentFolders, cancellationToken);
                filesSeen = AllPresent(held, expected);
            }

            var albums = held.Values
                .SelectMany(tracks => tracks)
                .Where(match => expected.TryGetValue(match.Folder, out var names)
                    && names.Contains(PlexPaths.FileName(match.Track.File)))
                .Select(match => match.Track.AlbumRatingKey)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            foreach (var album in albums)
            {
                await plex.RefreshItemAsync(serverUrl, token, album, cancellationToken);
            }

            return new PlexRefreshOutcome(scanned, albums.Count, sectionScanned, filesSeen);
        }

        private async Task<Dictionary<string, List<(string Folder, PlexTrack Track)>>> FindAsync(
            string serverUrl,
            string token,
            IReadOnlyList<PlexSection> sections,
            IReadOnlyList<string> folders,
            CancellationToken cancellationToken)
        {
            var found = new Dictionary<string, List<(string, PlexTrack)>>(StringComparer.Ordinal);
            foreach (var folder in folders)
            {
                var tail = PlexPaths.Tail(folder);
                if (tail == null)
                {
                    continue;
                }

                var matches = new List<(string, PlexTrack)>();
                foreach (var section in sections)
                {
                    var tracks = await plex.FindTracksAsync(serverUrl, token, section.Key, tail + "/", cancellationToken);
                    matches.AddRange(tracks
                        .Where(track => PlexPaths.IsInFolder(track.File, tail))
                        .Select(track => (folder, track)));
                }

                found[folder] = matches;
            }

            return found;
        }

        private static bool AllPresent(
            Dictionary<string, List<(string Folder, PlexTrack Track)>> held,
            Dictionary<string, HashSet<string>> expected)
        {
            foreach (var (folder, names) in expected)
            {
                if (!held.TryGetValue(folder, out var tracks))
                {
                    return false;
                }

                var present = tracks.Select(t => PlexPaths.FileName(t.Track.File)).ToHashSet(StringComparer.Ordinal);
                if (!names.IsSubsetOf(present))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
