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
using System.Net;
using System.Text.RegularExpressions;

namespace Listenarr.Application.Search.AbookLink
{
    /// <summary>
    /// Finds the cover in an abook.link post.
    ///
    /// <para>
    /// A release post opens with the book's cover, hosted wherever the poster keeps
    /// pictures - imgur, imgbox, ibb, catbox, Amazon. Measured 2026-12-18 over forty
    /// recent discussions: every release carried one as its first picture, and the only
    /// posts without were requests and "filled" notices. What follows it is furniture:
    /// shields.io badges for the format and bitrate, and on some posts the forum's own
    /// emoji.
    /// </para>
    /// </summary>
    public static partial class AbookPostCover
    {
        [GeneratedRegex(@"<img\b[^>]*?\bsrc\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)]
        private static partial Regex ImageSource();

        // imgbox shows a post its thumbnail ("thumbs2.imgbox.com/b8/35/7qBhErvX_t.jpg");
        // the upload itself is the same path on the images host with "_o".
        [GeneratedRegex(@"^https?://thumbs(\d*)\.imgbox\.com/(.+)_t(\.[A-Za-z]+)$", RegexOptions.IgnoreCase)]
        private static partial Regex ImgboxThumbnail();

        /// <summary>Hosts, and paths, that serve decoration rather than covers.</summary>
        private static readonly string[] NotCovers =
        [
            "img.shields.io",
            "shields.io",
            "cdn.jsdelivr.net",
            "twemoji",
            "gravatar.com",

            // The old forum's own furniture, served from its own address.
            "/Smileys/",
            "/Themes/",
            "/avatars/",
        ];

        /// <summary>The first picture in the post that could be a cover, or null.</summary>
        public static string? Find(string? html)
        {
            if (string.IsNullOrWhiteSpace(html))
            {
                return null;
            }

            foreach (Match match in ImageSource().Matches(html))
            {
                var source = WebUtility.HtmlDecode(match.Groups[1].Value).Trim();
                if (IsCover(source))
                {
                    return source;
                }
            }

            return null;
        }

        /// <summary>
        /// Where to fetch a cover from, best first: the full-size upload where the post
        /// shows a thumbnail, then the address as posted.
        /// </summary>
        public static IReadOnlyList<string> Sources(string coverUrl)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(coverUrl);

            var thumbnail = ImgboxThumbnail().Match(coverUrl);
            if (!thumbnail.Success)
            {
                return [coverUrl];
            }

            var full = $"https://images{thumbnail.Groups[1].Value}.imgbox.com/{thumbnail.Groups[2].Value}_o{thumbnail.Groups[3].Value}";
            return [full, coverUrl];
        }

        private static bool IsCover(string source)
        {
            if (!Uri.TryCreate(source, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            {
                return false;
            }

            var host = uri.Host;
            foreach (var decoration in NotCovers)
            {
                if (host.Equals(decoration, StringComparison.OrdinalIgnoreCase)
                    || host.EndsWith("." + decoration, StringComparison.OrdinalIgnoreCase)
                    || uri.AbsolutePath.Contains(decoration, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            // A badge or a smiley, not a picture of a book.
            return !uri.AbsolutePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);
        }
    }
}
