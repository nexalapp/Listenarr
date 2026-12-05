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
namespace Listenarr.Application.Search.AbookLink
{
    /// <summary>Which of abook.link's two forums a request is for.</summary>
    public enum AbookSite
    {
        /// <summary>
        /// The forum the releases were posted to until 2026-12-05, which its operators
        /// have kept at old.abook.link. Every topic number stored before that day, and
        /// every thank ever pressed, belongs to this one.
        /// </summary>
        Old,

        /// <summary>
        /// The forum that replaced it at abook.link itself: a different program with its
        /// own numbering, open by invitation only.
        /// </summary>
        New
    }

    /// <summary>
    /// Where each forum lives.
    ///
    /// <para>
    /// The addresses were written out wherever a request was built, which is why the
    /// day the old forum moved to another host every one of them was wrong at once and
    /// none could be corrected without finding them all. They are here and nowhere else.
    /// </para>
    /// </summary>
    public static class AbookSites
    {
        /// <summary>The old forum's root, ending in a slash.</summary>
        public const string OldRoot = "https://old.abook.link/book/";

        /// <summary>The new forum's root, ending in a slash.</summary>
        public const string NewRoot = "https://abook.link/";

        /// <summary>Where the old forum was until it moved, which stored links still say.</summary>
        private const string OldRootBeforeTheMove = "https://abook.link/book/";

        /// <summary>The page a person would open to read a topic.</summary>
        public static string TopicUrl(AbookSite site, int topicId) => site switch
        {
            AbookSite.New => $"{NewRoot}d/{topicId}",
            _ => $"{OldRoot}index.php?topic={topicId}"
        };

        /// <summary>
        /// What a search result for a topic is called. A topic number means nothing
        /// without its forum - the two number their posts independently - so a result
        /// from the new one says so, and the plain form stays the old forum's because
        /// that is what every stored result already is.
        /// </summary>
        public static string ResultId(AbookSite site, int topicId) => site switch
        {
            AbookSite.New => $"abook:new:{topicId}",
            _ => $"abook:{topicId}"
        };

        /// <summary>
        /// What a result carries for whoever fetches it later. The old forum's is the
        /// bare topic number, which is what every stored result holds and what the
        /// fetching path reads; the new forum's is deliberately not a number, so that
        /// path cannot take it for one of its own and fetch a different book.
        /// </summary>
        public static string Reference(AbookSite site, int topicId) => site switch
        {
            AbookSite.New => $"new:{topicId}",
            _ => topicId.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };

        /// <summary>
        /// An address as it is now. One saved before the old forum moved is rewritten to
        /// where the same page is; anything else comes back unchanged.
        /// </summary>
        public static string? Current(string? url) =>
            url is not null && url.StartsWith(OldRootBeforeTheMove, StringComparison.OrdinalIgnoreCase)
                ? string.Concat(OldRoot, url.AsSpan(OldRootBeforeTheMove.Length))
                : url;
    }
}
