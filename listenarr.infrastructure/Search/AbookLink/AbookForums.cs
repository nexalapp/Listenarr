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
using Microsoft.Extensions.DependencyInjection;

namespace Listenarr.Infrastructure.Search.AbookLink
{
    /// <summary>
    /// The new forum at abook.link, which is not connected yet.
    ///
    /// <para>
    /// It is here so that the choice between the two forums already exists in every
    /// caller, and so that sending a request this way fails by saying why instead of
    /// asking the old forum under another name. What it needs before it can read
    /// anything: the forum shows nothing to a visitor and takes members by invitation,
    /// so there has to be an account, and its pages have to be seen once signed in
    /// before a reader for them can be written - how a release is laid out there, and
    /// what stands in for the thank, is not something to guess at.
    /// </para>
    /// </summary>
    public sealed class FlarumAbookForum : IAbookForum
    {
        internal const string NotConnected =
            "The new abook.link forum is not connected yet. It is open by invitation only, and no account "
            + "has been set up for it here.";

        public AbookSite Site => AbookSite.New;

        public Task<AbookListingResult<AbookBoard>> ListBoardsAsync(CancellationToken ct = default) =>
            Task.FromResult(AbookListingResult<AbookBoard>.Failed(NotConnected));

        public Task<AbookListingResult<AbookTopicListing>> BoardTopicsAsync(
            string boardId, int page, CancellationToken ct = default) =>
            Task.FromResult(AbookListingResult<AbookTopicListing>.Failed(NotConnected));

        public Task<AbookBrowseResult> SearchAsync(string query, int inspect, CancellationToken ct = default) =>
            Task.FromResult(Failed());

        public Task<AbookBrowseResult> GetTopicAsync(int topicId, CancellationToken ct = default) =>
            Task.FromResult(Failed());

        private static AbookBrowseResult Failed() => new(false, 0, [], new AbookParseReport(), NotConnected);
    }

    /// <summary>Hands out each forum's reader by the key it was registered under.</summary>
    public sealed class AbookForums(IServiceProvider services) : IAbookForums
    {
        public IAbookForum For(AbookSite site) => services.GetRequiredKeyedService<IAbookForum>(site);
    }

    /// <summary>
    /// Everything goes to the old forum, because it is the only one that can be read.
    ///
    /// <para>
    /// When the new one can be, this is what changes - and only this. Whatever it then
    /// sends to the new forum comes back numbered by that forum, which
    /// <see cref="AbookSites.ResultId"/> marks, because fetching a topic number from
    /// the wrong forum fetches a different book.
    /// </para>
    /// </summary>
    public sealed class AbookSiteRouting : IAbookSiteRouting
    {
        public AbookSite Search => AbookSite.Old;

        public AbookSite Boards => AbookSite.Old;
    }
}
