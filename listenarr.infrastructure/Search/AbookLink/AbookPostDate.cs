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
using Listenarr.Application.Search.AbookLink;

namespace Listenarr.Infrastructure.Search.AbookLink
{
    /// <summary>
    /// Reads when a topic's first post was last put up: the later of the day it was
    /// posted and the day it was last edited.
    ///
    /// <para>
    /// The edit counts because that is how a release is replaced. A poster who uploads a
    /// corrected copy edits the search string in place, so a post from years ago can
    /// describe an upload from last week, and its age is the edit's.
    /// </para>
    ///
    /// <para>
    /// The forum prints the post's date in the header above its body -
    /// <c>&#171; on: October 28, 2025, 03:37:30 AM &#187;</c> - and the edit beneath it.
    /// Where neither can be read this answers null, and a caller must take that as "age
    /// unknown" and never as "old": the layout is the forum's to change.
    /// </para>
    /// </summary>
    public static partial class AbookPostDate
    {
        [GeneratedRegex(@"id\s*=\s*[""']msg_\d+[""']", RegexOptions.IgnoreCase)]
        private static partial Regex MessageAnchor();

        [GeneratedRegex(
            @"\bon\s*:\s*</(?:strong|b)>(?<when>.{1,200}?)(?:&#187;|&raquo;|»|</div>)",
            RegexOptions.IgnoreCase | RegexOptions.Singleline)]
        private static partial Regex PostedOn();

        [GeneratedRegex(
            @"\bLast\s+Edit\s*(?:<[^>]+>\s*)*:(?<when>.{1,200}?)(?:&#187;|&raquo;|»|</div>|</em>)",
            RegexOptions.IgnoreCase | RegexOptions.Singleline)]
        private static partial Regex LastEdit();

        [GeneratedRegex(@"<[^>]+>")]
        private static partial Regex Tags();

        /// <summary>
        /// When the first post was posted or last edited, whichever is later, in the
        /// forum's own clock; null when the page says neither in a form this recognises.
        /// </summary>
        public static DateTime? LastPutUp(string? html, DateTime now)
        {
            if (string.IsNullOrWhiteSpace(html))
            {
                return null;
            }

            var anchors = MessageAnchor().Matches(html);
            if (anchors.Count == 0)
            {
                return null;
            }

            // A post's header stands above its body, so the first post's date is the
            // last one printed before the first body starts. Its edit line stands
            // beneath the body, which puts it before the second.
            var header = html[..anchors[0].Index];
            var first = anchors.Count > 1 ? html[..anchors[1].Index] : html;

            DateTime? posted = null;
            foreach (Match match in PostedOn().Matches(header))
            {
                posted = Read(match, now) ?? posted;
            }

            var edit = LastEdit().Match(first);
            var edited = edit.Success ? Read(edit, now) : null;

            return posted is null || edited > posted ? edited ?? posted : posted;
        }

        /// <summary>
        /// The stretch of the page where the first post's date was looked for, cut to a
        /// length that can be logged, with the markup left in - for the day the layout
        /// changes and somebody has to see what it changed to. Null for a page with no
        /// post on it at all: a missing topic says nothing about how dates are printed.
        /// </summary>
        public static string? WhereTheDateWasLookedFor(string? html)
        {
            if (string.IsNullOrWhiteSpace(html))
            {
                return null;
            }

            var anchor = MessageAnchor().Match(html);
            if (!anchor.Success)
            {
                return null;
            }

            const int span = 700;
            var from = Math.Max(0, anchor.Index - span);
            return html[from..anchor.Index].ReplaceLineEndings(" ");
        }

        private static DateTime? Read(Match match, DateTime now) =>
            SmfTimestamp.Parse(WebUtility.HtmlDecode(Tags().Replace(match.Groups["when"].Value, " ")), now);
    }
}
