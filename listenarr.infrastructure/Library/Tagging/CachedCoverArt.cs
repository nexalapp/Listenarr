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
using Microsoft.Extensions.DependencyInjection;

namespace Listenarr.Infrastructure.Library.Tagging
{
    /// <summary>
    /// The book's cover as Listenarr already holds it, for embedding into a file that
    /// carries none. Shared by tag writes and conversions, so both embed the same image.
    /// </summary>
    internal static class CachedCoverArt
    {
        /// <summary>
        /// A local copy of the cached cover, or null when there is nothing embeddable —
        /// a missing cover is never a reason to fail the write that wanted it.
        /// </summary>
        public static async Task<string?> ResolveAsync(Audiobook audiobook, IServiceProvider services)
        {
            var identifier = string.IsNullOrWhiteSpace(audiobook.Asin)
                ? LibraryImageKey(audiobook.ImageUrl)
                : audiobook.Asin;
            if (string.IsNullOrWhiteSpace(identifier))
            {
                return null;
            }

            var relative = await services.GetRequiredService<IImageCacheService>()
                .GetCachedImagePathAsync(identifier);
            if (string.IsNullOrWhiteSpace(relative))
            {
                return null;
            }

            var contentRoot = services.GetRequiredService<IApplicationPathService>().ContentRootPath;
            var absolute = Path.GetFullPath(Path.Combine(contentRoot, relative));

            // An SVG placeholder is not cover art, and the mov muxer cannot carry it.
            return IsEmbeddableImage(absolute) && File.Exists(absolute) && HasEmbeddableBytes(absolute) ? absolute : null;
        }

        /// <summary>
        /// The cache key of a book without an ASIN, whose record points at its stored cover
        /// ("/config/cache/images/library/img-abook-42309.jpg") rather than naming it by a
        /// key. Null for anything that is not a picture in the library store - an address
        /// on the web is not something to embed unfetched.
        /// </summary>
        internal static string? LibraryImageKey(string? imageUrl)
        {
            if (string.IsNullOrWhiteSpace(imageUrl)
                || Uri.TryCreate(imageUrl, UriKind.Absolute, out var absolute) && absolute.Scheme != Uri.UriSchemeFile)
            {
                return null;
            }

            var normalized = imageUrl.Replace('\\', '/');
            return normalized.Contains("/cache/images/library/", StringComparison.OrdinalIgnoreCase)
                ? Path.GetFileNameWithoutExtension(normalized)
                : null;
        }

        /// <summary>
        /// Whether the file really is a JPEG or a PNG, by its first bytes. A name is not
        /// enough: releases ship WebP saved as cover.jpg, and the mov muxer, asked to copy
        /// one in, fails the whole encode with "Invalid argument" - which is how ten books,
        /// nine of them one series, could never be converted.
        /// </summary>
        public static bool HasEmbeddableBytes(string path)
        {
            try
            {
                // A 39-byte "cover" that starts like a JPEG (Lover Unleashed) is a stub, not
                // a picture, and fails the encode just the same.
                return new FileInfo(path).Length >= MinimumCoverBytes && SniffImageExtension(path) != null;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>Anything smaller cannot hold a cover worth showing.</summary>
        public const int MinimumCoverBytes = 64;

        /// <summary>".jpg" or ".png" for a file that starts like one, otherwise null.</summary>
        public static string? SniffImageExtension(string path)
        {
            try
            {
                Span<byte> head = stackalloc byte[4];
                using var stream = File.OpenRead(path);
                if (stream.Read(head) < 4)
                {
                    return null;
                }

                if (head[0] == 0xFF && head[1] == 0xD8 && head[2] == 0xFF)
                {
                    return ".jpg";
                }

                return head[0] == 0x89 && head[1] == 0x50 && head[2] == 0x4E && head[3] == 0x47 ? ".png" : null;
            }
            catch (IOException)
            {
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>The image types the mov muxer can carry as an attached picture.</summary>
        public static bool IsEmbeddableImage(string path)
        {
            var extension = Path.GetExtension(path);
            return string.Equals(extension, ".jpg", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".jpeg", StringComparison.OrdinalIgnoreCase)
                || string.Equals(extension, ".png", StringComparison.OrdinalIgnoreCase);
        }
    }
}
