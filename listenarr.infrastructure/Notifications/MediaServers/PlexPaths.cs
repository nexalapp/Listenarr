namespace Listenarr.Infrastructure.Notifications.MediaServers
{
    /// <summary>
    /// Translates between where Listenarr sees a book folder and where Plex does.
    ///
    /// <para>
    /// The two rarely agree on the root: here the library is <c>/audiobooks</c> to
    /// Listenarr and <c>/data/audiobooks</c> to Plex, because each container mounts it
    /// where it likes. They always agree on the tail, the author folder and the book
    /// folder, because that is the same directory on the same disk. So a folder is matched
    /// by its tail, and once any book has been matched the two roots are known.
    /// </para>
    /// </summary>
    public static class PlexPaths
    {
        /// <summary>The last two segments of a folder, <c>Author/Book</c>.</summary>
        public static string? Tail(string folder)
        {
            var segments = Segments(folder);
            return segments.Length switch
            {
                0 => null,
                1 => segments[0],
                _ => segments[^2] + "/" + segments[^1]
            };
        }

        /// <summary>Whether a file Plex holds sits directly in the folder with this tail.</summary>
        public static bool IsInFolder(string serverFile, string tail)
        {
            var directory = Parent(serverFile);
            return directory != null
                && (directory.EndsWith("/" + tail, StringComparison.Ordinal)
                    || string.Equals(directory, tail, StringComparison.Ordinal));
        }

        public static string? Parent(string path)
        {
            var trimmed = path.TrimEnd('/');
            var slash = trimmed.LastIndexOf('/');
            return slash <= 0 ? null : trimmed[..slash];
        }

        public static string FileName(string path)
        {
            var slash = path.LastIndexOf('/');
            return slash < 0 ? path : path[(slash + 1)..];
        }

        /// <summary>
        /// The pair of roots that maps <paramref name="localFolder"/> onto
        /// <paramref name="serverFolder"/>: the parts left over once their shared tail is
        /// removed. Null when they share no tail.
        /// </summary>
        public static (string Local, string Server)? LearnRoots(string localFolder, string serverFolder)
        {
            var local = Segments(localFolder);
            var server = Segments(serverFolder);
            var shared = 0;
            while (shared < local.Length
                   && shared < server.Length
                   && string.Equals(local[^(shared + 1)], server[^(shared + 1)], StringComparison.Ordinal))
            {
                shared++;
            }

            if (shared < 2)
            {
                return null;
            }

            return (
                "/" + string.Join('/', local[..^shared]),
                "/" + string.Join('/', server[..^shared]));
        }

        /// <summary>
        /// Where Plex would see <paramref name="localFolder"/>. Tries the roots already
        /// learned, then a section location that ends in a directory the local path also
        /// passes through (<c>/data/audiobooks</c> for <c>/audiobooks/...</c>), then the
        /// path unchanged when a section holds it as it is.
        /// </summary>
        public static string? ToServerPath(
            string localFolder,
            IEnumerable<(string Local, string Server)> learnedRoots,
            IEnumerable<string> sectionLocations)
        {
            var normalized = "/" + string.Join('/', Segments(localFolder));
            foreach (var (local, server) in learnedRoots)
            {
                var root = local.TrimEnd('/');
                if (normalized.StartsWith(root + "/", StringComparison.Ordinal))
                {
                    return server.TrimEnd('/') + normalized[root.Length..];
                }
            }

            var locations = sectionLocations.Select(l => "/" + string.Join('/', Segments(l))).ToList();
            foreach (var location in locations)
            {
                if (normalized.StartsWith(location + "/", StringComparison.Ordinal))
                {
                    return normalized;
                }
            }

            foreach (var location in locations)
            {
                var name = Segments(location).LastOrDefault();
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                var marker = "/" + name + "/";
                var index = normalized.IndexOf(marker, StringComparison.Ordinal);
                if (index >= 0)
                {
                    return location + normalized[(index + marker.Length - 1)..];
                }
            }

            return null;
        }

        private static string[] Segments(string path) =>
            path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
    }
}
