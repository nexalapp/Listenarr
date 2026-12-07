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
using Listenarr.Application.Search.Usenet;
using Listenarr.Infrastructure.Search.Nzb;

namespace Listenarr.Infrastructure.Search.Usenet
{
    /// <summary>
    /// Answers the resolver chain from the index read off the operator's own provider.
    ///
    /// <para>
    /// It is what is left when the public indexes have nothing. Measured 2026-12-06:
    /// the free ones return only about the last year of this group, the two private
    /// indexers held one of twenty of its posts, and the provider still had 80-96% of
    /// posts one to six years old - a release nobody lists is, far more often than
    /// not, still there to be fetched by anyone who knows where its articles are.
    /// </para>
    ///
    /// <para>
    /// It stands after the free indexes, which cost nothing to ask and hand over an NZB
    /// ready-made, and before the metered one, which is paid for by the question.
    /// </para>
    /// </summary>
    public sealed class UsenetIndexResolver(
        UsenetIndexSearch search,
        IUsenetIndexStore store,
        UsenetIndexActivity activity) : INzbResolver
    {
        public string Name => "Own index";

        public int Order => 25;

        /// <summary>
        /// Only once there is something in it, and a server to fetch it from. An index
        /// nobody has set up is not an index that holds nothing, and must not be
        /// written down as one against every release that passes; and one whose row
        /// has been switched off or deleted would find releases it cannot send.
        /// </summary>
        public bool InService => activity.Snapshot is { HasFiles: true, HasServer: true };

        public async Task<NzbResolverResult> ResolveAsync(string searchString, CancellationToken ct = default)
        {
            var cursor = await store.GetCursorAsync(ct);
            if (cursor is null)
            {
                return NzbResolverResult.Failed(Name, NzbResolutionFailure.Unavailable, "The index has not read anything yet.");
            }

            var releases = await search.FindAsync(searchString, ct);
            if (releases.Count == 0)
            {
                // "Not there" can only be said of what has been read. Until the walk back
                // reaches the oldest article, a release not found may simply not have
                // been got to, and saying otherwise would write the book off.
                return cursor.ReadToTheStart
                    ? NzbResolverResult.Failed(Name, NzbResolutionFailure.NotIndexed, "No articles match this search string.")
                    : NzbResolverResult.Failed(
                        Name,
                        NzbResolutionFailure.Unavailable,
                        cursor.OldestPostedUtc is { } back
                            ? $"Nothing yet: the index has read back to {back:yyyy-MM-dd} and is still going."
                            : "Nothing yet: the index is still reading the group.");
            }

            var candidates = releases
                .Select(release => new NzbCandidate(
                    release.Poster,
                    release.Files[0].Subject,
                    release.Bytes,
                    release.Files.Count,
                    release.Complete,
                    [cursor.Group],
                    release.Poster,
                    release.PostedUtc))
                .ToList();

            return NzbResolverChain.SelectBest(
                Name,
                searchString,
                candidates,
                poster => new UsenetIndexLocator(cursor.Group, searchString, poster).ToUrl());
        }
    }
}
