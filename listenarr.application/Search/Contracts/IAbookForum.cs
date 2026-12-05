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
using Listenarr.Application.Search.AbookLink;

namespace Listenarr.Application.Search.Contracts
{
    /// <summary>
    /// One of abook.link's forums, read. Everything here is free: no thank is pressed
    /// and no metered index is asked.
    ///
    /// <para>
    /// There are two forums and they are different programs, so each has its own
    /// implementation of this and a caller says which it wants through
    /// <see cref="IAbookForums"/>. What comes back is in the same terms either way.
    /// </para>
    /// </summary>
    public interface IAbookForum
    {
        /// <summary>Which forum this reads.</summary>
        AbookSite Site { get; }

        /// <summary>The boards the forum lists, with the topic counts it shows.</summary>
        Task<AbookListingResult<AbookBoard>> ListBoardsAsync(CancellationToken ct = default);

        /// <summary>One page of a single board's topics. <paramref name="page"/> is 1-based.</summary>
        Task<AbookListingResult<AbookTopicListing>> BoardTopicsAsync(
            string boardId,
            int page,
            CancellationToken ct = default);

        /// <summary>
        /// Searches, then fetches and parses up to <paramref name="inspect"/> of the hits.
        /// </summary>
        Task<AbookBrowseResult> SearchAsync(string query, int inspect, CancellationToken ct = default);

        /// <summary>Reads one topic. The number is this forum's own.</summary>
        Task<AbookBrowseResult> GetTopicAsync(int topicId, CancellationToken ct = default);
    }

    /// <summary>Hands out the reader for whichever forum a caller asks for.</summary>
    public interface IAbookForums
    {
        /// <summary>The reader for <paramref name="site"/>.</summary>
        IAbookForum For(AbookSite site);
    }

    /// <summary>
    /// Which forum each kind of request goes to when the caller has no reason of its
    /// own to choose. This is the one place that decides, so it is the place to change
    /// when trying a different split between the two.
    /// </summary>
    public interface IAbookSiteRouting
    {
        /// <summary>Where a search for a book is sent.</summary>
        AbookSite Search { get; }

        /// <summary>Where the boards and their newest posts are read from.</summary>
        AbookSite Boards { get; }
    }
}
