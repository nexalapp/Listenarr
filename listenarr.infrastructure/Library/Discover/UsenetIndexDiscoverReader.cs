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

using System.Security.Cryptography;
using System.Text;
using Listenarr.Application.Audiobooks.Discover;
using Listenarr.Application.Search.Usenet;
using Listenarr.Domain.Audiobooks.Discover;

namespace Listenarr.Infrastructure.Library.Discover
{
    /// <summary>
    /// Lists what the own index holds: the posts of the newsgroup it reads, newest first.
    ///
    /// <para>
    /// Nothing here reaches the news server. The index is a file on this machine, and a
    /// page of this source is a stretch of that file gathered into posts
    /// (<see cref="UsenetPosts"/>) - the ones whose subjects say what they are. Each
    /// goes to the catalogue lookup like a forum topic does, and it is the catalogue's
    /// genres that decide which followed section a book is shown under
    /// (<see cref="GenreSections"/>), because a newsgroup has no boards.
    /// </para>
    ///
    /// <para>
    /// A page is a count of files, not of posts: the index keeps files, and a post is
    /// only known once its files are gathered. A post belongs to the page its newest
    /// file falls on, and the files either side of the page are read with it so that a
    /// post lying across the edge is still gathered whole.
    /// </para>
    /// </summary>
    public sealed class UsenetIndexDiscoverReader(
        IUsenetIndexStore store,
        INewsServerSettingsStore servers,
        IDiscoverRepository discover) : IDiscoverSourceReader
    {
        /// <summary>
        /// About two hundred posts (a median of fourteen files each, with the larger
        /// ones pulling the mean to twenty-two), and more than a day's worth of the
        /// group: the first page is read again every few hours, and whatever was posted
        /// in between has to fit on it to be seen.
        /// </summary>
        public const int FilesAPage = 5_000;

        /// <summary>More files than the largest release kept (441), on each side.</summary>
        private const int Margin = 600;

        /// <summary>Smaller than any audiobook: a sample, a cover, a repair set posted alone.</summary>
        private const long SmallestRelease = 20L * 1024 * 1024;

        private static readonly DiscoverSelectedSection Everything = new("posts", "Everything posted");

        public string Source => DiscoverSources.UsenetIndex;

        public DiscoverSelectedSection? Stream => Everything;

        public string? Shelve(DiscoverBook book, bool lookedUp, IReadOnlyList<DiscoverSelectedSection> followed) =>
            GenreSections.Shelve(book, lookedUp, followed);

        public bool StillLists(DiscoverItem item) => UsenetPosts.ReadsAsWords(item.SourceNote);

        public async Task<string?> UnavailableReasonAsync(CancellationToken cancellationToken = default)
        {
            if (!(await servers.ReadAsync(cancellationToken)).HasServer)
            {
                return "No own index is set up. Add one under Settings → Indexers.";
            }

            return await store.GetCursorAsync(cancellationToken) is null
                ? "The own index has read nothing yet. Press Start reading on its card under Settings → Indexers."
                : null;
        }

        public async Task<IReadOnlyList<DiscoverSectionOption>> ListSectionsAsync(
            CancellationToken cancellationToken = default) =>
            GenreSections.Options(await discover.GetSourceItemsAsync(Source, cancellationToken));

        public async Task<DiscoverPage> GetPageAsync(
            DiscoverSelectedSection section,
            int page,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(section);

            var cursor = await store.GetCursorAsync(cancellationToken);
            if (cursor is null)
            {
                return DiscoverPage.Failed("The own index has read nothing yet.");
            }

            var skip = Math.Max(0, page - 1) * FilesAPage;
            var from = Math.Max(0, skip - Margin);
            var before = skip - from;
            var files = await store.ListNewestAsync(from, before + FilesAPage + Margin, cancellationToken);

            // A page the read has not finished filling is not given out half full: it
            // is asked for once, so a post whose files were still arriving would be
            // passed over for good. The first page is the exception, because it is read
            // again every few hours and what it missed is picked up then. Once the walk
            // back has reached the group's first article there is nothing more to wait
            // for and the last page is short.
            if (page > 1 && files.Count < before + FilesAPage + Margin && !cursor.ReadToTheStart)
            {
                return DiscoverPage.Waiting("The index has not read that far back yet. It is listed once it has.");
            }

            var onPage = files.Skip(before).Take(FilesAPage).ToList();
            if (onPage.Count == 0)
            {
                return new DiscoverPage(true, [], null, false, null);
            }

            var (newest, oldest) = (onPage[0].FirstArticle, onPage[^1].FirstArticle);
            var items = UsenetPosts.Gather(files)
                .Where(post => post.Release.Complete && post.Release.Bytes >= SmallestRelease)
                .Select(post => (Post: post, Newest: post.Release.Files.Max(file => file.FirstArticle)))
                .Where(entry => entry.Newest <= newest && entry.Newest >= oldest)
                .OrderByDescending(entry => entry.Newest)
                .Select(entry => Item(entry.Post))
                .ToList();

            return new DiscoverPage(true, items, null, files.Count > before + FilesAPage, null);
        }

        private static DiscoverPageItem Item(IndexedPost post)
        {
            var named = UsenetPostTitle.Parse(post.Name);
            var posted = post.Release.PostedUtc;
            return new DiscoverPageItem(
                // The poster, the name and the day: the same post read again is the same
                // row, and the same book posted again another day is another one.
                Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
                    $"{post.Release.Poster}|{post.Name.ToLowerInvariant()}|{posted:yyyyMMdd}")))[..20],
                new DiscoverBook
                {
                    Title = named.Title,
                    Authors = named.Author is { Length: > 0 } author ? [author] : [],
                    Narrators = named.Narrator is { Length: > 0 } narrator ? [narrator] : [],
                    Series = named.Series,
                    SeriesNumber = named.SeriesNumber,
                    PublishedDate = named.Year?.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    MetadataSource = "Own index"
                },
                PostedAt: posted,
                // The post's own name, which carries what no catalogue does: the format,
                // the bitrate, which reading this is.
                SourceNote: post.Name,
                Resolved: false);
        }
    }
}
