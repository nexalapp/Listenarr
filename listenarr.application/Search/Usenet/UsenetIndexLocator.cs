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

using System.Diagnostics.CodeAnalysis;

namespace Listenarr.Application.Search.Usenet
{
    /// <summary>
    /// The address of a release held in the index, in the place an NZB's URL goes.
    ///
    /// <para>
    /// Every other index answers with somewhere an NZB can be fetched from. This one
    /// has no such place - the NZB is written when it is asked for, from the provider's
    /// own listing - so what it hands back says which release to write one for, and the
    /// downloader recognises it by the scheme. It travels and is stored exactly as a
    /// URL is, which is protected, since it carries the post's search string.
    /// </para>
    /// </summary>
    /// <remarks><c>Article</c>:
    /// Set for a release found by title, where <c>SearchString</c> is the title's words
    /// and one poster may have several posts that carry them: an article of the post
    /// meant. Any article of it will do, so the address still finds its post after the
    /// read has added files in front of the one it was taken from.
    /// </remarks>
    public sealed record UsenetIndexLocator(string Group, string SearchString, string Poster, long? Article = null)
    {
        public const string Scheme = "usenet-index";

        public string ToUrl() =>
            $"{Scheme}:release?g={Uri.EscapeDataString(Group)}"
            + $"&q={Uri.EscapeDataString(SearchString)}&p={Uri.EscapeDataString(Poster)}"
            + (Article is { } article ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"&a={article}") : string.Empty);

        public static bool TryParse(string? url, [NotNullWhen(true)] out UsenetIndexLocator? locator)
        {
            locator = null;
            const string prefix = Scheme + ":release?";
            if (url is null || !url.StartsWith(prefix, StringComparison.Ordinal))
            {
                return false;
            }

            string? group = null, search = null, poster = null;
            long? article = null;
            foreach (var pair in url[prefix.Length..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var equals = pair.IndexOf('=', StringComparison.Ordinal);
                if (equals <= 0)
                {
                    continue;
                }

                var value = Uri.UnescapeDataString(pair[(equals + 1)..]);
                switch (pair[..equals])
                {
                    case "g": group = value; break;
                    case "q": search = value; break;
                    case "p": poster = value; break;
                    case "a":
                        article = long.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number)
                            ? number
                            : null;
                        break;
                    default: break;
                }
            }

            if (string.IsNullOrWhiteSpace(group) || string.IsNullOrWhiteSpace(search) || poster is null)
            {
                return false;
            }

            locator = new UsenetIndexLocator(group, search, poster, article);
            return true;
        }
    }
}
