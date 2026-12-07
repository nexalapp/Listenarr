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
using Listenarr.Application.Search.Nzb;

namespace Listenarr.Application.Search.Contracts
{
    /// <summary>
    /// Turns a search string from a forum post into an NZB.
    /// </summary>
    public interface INzbResolver
    {
        /// <summary>Name shown to an operator, e.g. "NZBIndex".</summary>
        string Name { get; }

        /// <summary>
        /// Order within the chain, lowest first. Free indexes come before metered ones so
        /// an allowance is only spent when the free ones have nothing.
        /// </summary>
        int Order { get; }

        /// <summary>
        /// Whether asking this index costs the operator something countable. A metered
        /// index can be left out of work nobody asked for, while staying available to a
        /// grab somebody did.
        /// </summary>
        bool IsMetered => false;

        /// <summary>
        /// How long the index keeps what it lists, or null where no limit is known.
        /// Something posted longer ago than this is not on it, so it is not asked.
        /// </summary>
        TimeSpan? Retention => null;

        /// <summary>
        /// Whether this index is there to be asked at all. One that has not been set up
        /// is left out of the chain altogether - not asked, and not written down as
        /// having had nothing - because "never asked" and "asked, and it had nothing"
        /// are different facts about a release.
        /// </summary>
        bool InService => true;

        Task<NzbResolverResult> ResolveAsync(string searchString, CancellationToken ct = default);
    }

    /// <summary>
    /// Asks each resolver in turn until one produces an NZB, recording every answer.
    /// </summary>
    public interface INzbResolverChain
    {
        /// <summary>
        /// Every index in the chain, in the order it is asked. What a record of "which
        /// indexes has this release been asked of" is measured against: an index named
        /// here that a release has no row for has never been asked about it.
        /// </summary>
        IReadOnlyList<string> IndexNames { get; }

        /// <param name="searchString"></param>
        /// <param name="meteredAllowed">
        /// False leaves the metered indexes unasked and says so in the attempts, for
        /// work done on a schedule rather than at somebody's request.
        /// </param>
        /// <param name="ct"></param>
        /// <param name="postedAt">
        /// When the release was put up, where the caller knows. An index that keeps
        /// less than its age is left unasked and recorded as holding nothing, with the
        /// reason. Null asks every index, as though the post were new.
        /// </param>
        /// <param name="statedSizeBytes">
        /// How big the post says the release is, where it says. What an index holds
        /// is measured against it: a hit a fraction of that size is a piece of the
        /// release and is passed over for the next index. Null judges nothing.
        /// </param>
        Task<NzbResolution> ResolveAsync(
            string? searchString,
            bool meteredAllowed = true,
            CancellationToken ct = default,
            DateTime? postedAt = null,
            long? statedSizeBytes = null);

        /// <summary>
        /// The answer that is already known without asking anybody, or null when at
        /// least one index would be asked.
        ///
        /// <para>
        /// For a caller with something to spend before it can ask at all - a thank,
        /// pressed in public to see the search string. When every free index keeps
        /// less than the post's age and the metered one is not to be asked, the
        /// outcome is settled, and the thank would buy nothing.
        /// </para>
        /// </summary>
        NzbResolution? KnownWithoutAsking(DateTime? postedAt, bool meteredAllowed = true);
    }
}
