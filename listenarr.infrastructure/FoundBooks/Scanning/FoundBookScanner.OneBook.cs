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
using System.Text.RegularExpressions;
using Listenarr.Domain.Common;

namespace Listenarr.Infrastructure.FoundBooks.Scanning
{
    /// <summary>
    /// Two ways one book in one directory was being offered as several, both measured
    /// on the watch folder on 2026-12-08: 97 of its 559 rows were pieces of 13 books.
    /// Both run while every cluster still sits in a single directory, before
    /// <see cref="Merge"/> joins neighbours.
    /// </summary>
    public sealed partial class FoundBookScanner
    {
        /// <summary>
        /// One album in one directory, every track numbered and no number used twice, is
        /// one book whoever each track is credited to.
        ///
        /// An anthology credits each story to its writer and an introduction to whoever
        /// wrote it, so grouping on album <em>and</em> artist offered "Again, Dangerous
        /// Visions" as 44 books and "The Best Horror of the Year" as 28, and split the
        /// foreword off two Le Guin collections. What tells that from two books that
        /// happen to share an album name is the track numbers: one book counts its
        /// tracks once, two books each have a track 1. A file with no track number is no
        /// evidence either way, so the clusters are left as they were.
        /// </summary>
        private static void MergeOneAlbum(List<Cluster> clusters, FileSystemPathSemantics semantics)
        {
            var albums = clusters
                .Where(cluster => cluster.TitleKey.Length > 0)
                .GroupBy(cluster => cluster.Audio[0].Directory, semantics.Comparer)
                .SelectMany(directory => directory
                    .GroupBy(cluster => cluster.TitleKey, StringComparer.Ordinal)
                    .Select(album => album.ToList()))
                .Where(album => album.Count > 1)
                .ToList();

            foreach (var album in albums)
            {
                var tracks = album
                    .SelectMany(cluster => cluster.Audio.Select(file =>
                        cluster.Probes.TryGetValue(file.Path, out var probe) ? probe.TrackNumber : null))
                    .ToList();
                if (tracks.Any(track => track is null) || tracks.Distinct().Count() != tracks.Count)
                {
                    continue;
                }

                // The largest part leads, so the book is credited to whoever most of it
                // is by - the editor, the author - rather than to whichever story came
                // first in the listing.
                var whole = album.OrderByDescending(cluster => cluster.Audio.Count).First();
                foreach (var part in album.Where(cluster => !ReferenceEquals(cluster, whole)))
                {
                    whole.Audio.AddRange(part.Audio);
                    clusters.Remove(part);
                }
            }
        }

        // "The Light Fantastic disc 5", "Gone Tomorrow [Disc 1]", "Dune - CD 12"
        private static readonly Regex DiscMarker = new(
            @"[\s\-_,:(\[]*\b(?:disc|disk|cd)\s*\.?\s*(?<disc>\d{1,3})\s*[)\]]?\s*$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// Albums in one directory that differ only by the disc they name are the discs
        /// of one book. "The Light Fantastic" sat in the watch folder as six rows of
        /// twelve tracks, "disc 2" to "disc 7", each offered as the whole book at an
        /// hour against the catalogue's seven and three quarters.
        ///
        /// Only a disc marker counts. "Part 2" and "Book 2" name other books as often as
        /// they name a half, and a volume number is how a series is told apart. Two
        /// clusters claiming the same disc are left alone: that is two copies, or two
        /// books, and either way not a run of discs. An album with no marker beside its
        /// own discs is taken for the first of them, which is how a first disc is
        /// commonly tagged.
        /// </summary>
        private static void MergeDiscs(List<Cluster> clusters, FileSystemPathSemantics semantics)
        {
            var sets = clusters
                .Where(cluster => cluster.TitleKey.Length > 0)
                .Select(cluster => (Cluster: cluster, Album: cluster.First(p => p.Album) ?? string.Empty))
                .Select(pair => (pair.Cluster, pair.Album, Marker: DiscMarker.Match(pair.Album)))
                .GroupBy(entry => entry.Cluster.Audio[0].Directory, semantics.Comparer)
                .SelectMany(directory => directory
                    .GroupBy(
                        entry => FileUtils.NormalizeComparisonValue(entry.Marker.Success ? entry.Album[..entry.Marker.Index] : entry.Album),
                        StringComparer.Ordinal)
                    .Select(set => set.ToList()))
                .Where(set => set.Count > 1 && set[0].Cluster.TitleKey.Length > 0)
                .ToList();

            foreach (var set in sets)
            {
                var discs = set.Select(entry => entry.Marker.Success ? int.Parse(entry.Marker.Groups["disc"].Value) : (int?)null).ToList();
                var marked = discs.Where(disc => disc.HasValue).ToList();
                if (marked.Count == 0
                    || marked.Distinct().Count() != marked.Count
                    || discs.Count(disc => disc is null) > 1
                    || set.Any(entry => !AuthorsCompatible(set[0].Cluster.AuthorKey, entry.Cluster.AuthorKey)))
                {
                    continue;
                }

                var ordered = set.OrderBy(entry => entry.Marker.Success ? int.Parse(entry.Marker.Groups["disc"].Value) : 0).ToList();
                var whole = ordered[0].Cluster;
                var named = ordered.First(entry => entry.Marker.Success);
                whole.Title = TidyTitle(named.Album[..named.Marker.Index].Trim());
                foreach (var disc in ordered.Skip(1))
                {
                    whole.Audio.AddRange(disc.Cluster.Audio);
                    clusters.Remove(disc.Cluster);
                }
            }
        }

        /// <summary>
        /// Beside the one run of parts in a directory, a lone file with no album tag that
        /// is no longer than the run's longest part is a piece of that book.
        ///
        /// A rip cut into chapters names its other files for what they hold - "Intro",
        /// "Prologue", "Epilogue", "The End", "End Credits", "Outro", the title read
        /// aloud - and none of those shares a stem with "Chapter 01". The grouping this
        /// builds on knows a list of such words and folds them in only while every other
        /// name is on the list; "The End" is not, so "Marker" was offered as five books:
        /// its 25 chapters and four rows of one file each, all under the book's name.
        /// A word list loses to the next rip, so this reads the shape instead.
        ///
        /// The limits are what keep a second book out. It must be one file, because two
        /// numbered runs side by side are two books. It must have been read and be no
        /// longer than a part of the run, because a book is longer than a chapter and a
        /// file that could not be read has no length to judge - it stays a row of its
        /// own, marked corrupt, where it does not block the good book beside it. It must
        /// take its name from the folder, because a file whose own name says more than
        /// the folder does is naming itself. And never in the watch folder itself, where
        /// loose files are each their own download.
        /// </summary>
        private static void AttachLoosePieces(List<Cluster> clusters, string root, FileSystemPathSemantics semantics)
        {
            foreach (var directory in clusters.GroupBy(cluster => cluster.Audio[0].Directory, semantics.Comparer).ToList())
            {
                var runs = directory.Where(cluster => cluster.Audio.Count > 1).ToList();
                if (runs.Count != 1 || NamesNothing(directory.Key, root, semantics))
                {
                    continue;
                }

                var run = runs[0];
                var longestPart = run.Audio.Max(file => Seconds(run, file));
                var named = FolderNameHint(directory.Key, root, semantics);
                foreach (var piece in directory.Where(cluster => cluster.Audio.Count == 1 && cluster.TitleKey.Length == 0).ToList())
                {
                    var file = piece.Audio[0];
                    var seconds = Seconds(piece, file);
                    if (seconds <= 0
                        || seconds > longestPart
                        || !AuthorsCompatible(run.AuthorKey, piece.AuthorKey)
                        || FolderHint(directory.Key, root, semantics, file.Path) != named)
                    {
                        continue;
                    }

                    run.Audio.Add(file);
                    clusters.Remove(piece);
                }
            }
        }

        /// <summary>The watch folder itself, or a folder a machine named: neither says what is in it.</summary>
        private static bool NamesNothing(string directory, string root, FileSystemPathSemantics semantics) =>
            semantics.Comparer.Equals(directory, root)
            || OpaqueName.IsMatch(Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) ?? string.Empty);

        /// <summary>How long a file was measured to run; nothing when it could not be read.</summary>
        private static double Seconds(Cluster cluster, ScannedFile file) =>
            cluster.Probes.TryGetValue(file.Path, out var probe) && probe.Succeeded ? probe.DurationSeconds : 0;
    }
}
