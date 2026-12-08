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
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.Search.Providers.AbookLink
{
    /// <summary>
    /// Presents abook.link posts as search results.
    ///
    /// abook.link is a forum rather than an indexer, but what Listenarr needs from a
    /// source is candidate releases for a book, and that it does provide. Implementing the
    /// provider contract is what puts its posts in the same interactive result list as
    /// every other source, scored against the wanted book on the same terms.
    ///
    /// Nothing here costs anything. Searching and reading posts post no "thanks" and query
    /// no metered index; the payload behind a post is only revealed when a grab is asked
    /// for, which is why these results carry a topic reference rather than an NZB link.
    /// </summary>
    public class AbookLinkSearchProvider : IIndexerSearchProvider
    {
        private const int MaxTopicsInspected = 15;

        private readonly IAbookForums _forums;
        private readonly IAbookSiteRouting _routing;
        private readonly ILogger<AbookLinkSearchProvider> _logger;

        public AbookLinkSearchProvider(
            IAbookForums forums, IAbookSiteRouting routing, ILogger<AbookLinkSearchProvider> logger)
        {
            _forums = forums ?? throw new ArgumentNullException(nameof(forums));
            _routing = routing ?? throw new ArgumentNullException(nameof(routing));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public string IndexerType => "AbookLink";

        public async Task<List<IndexerSearchResult>> SearchAsync(
            Indexer indexer,
            string query,
            string? category = null,
            SearchRequest? request = null)
        {
            ArgumentNullException.ThrowIfNull(indexer);

            // Opening a topic is what reads its NFO: the size, the format and the file
            // count the result list shows and a quality profile scores on. A caller that
            // only wants to know whether a post for a book exists does not need any of
            // that - the topic titles already say which book each post is - and asking
            // for it costs fifteen requests to somebody's forum per book checked.
            var inspect = request?.IncludeEnrichment == false ? 0 : MaxTopicsInspected;
            var forum = _forums.For(_routing.Search);
            var browse = await forum.SearchAsync(query, inspect);
            if (!browse.Succeeded)
            {
                _logger.LogWarning("abook.link search failed: {Reason}", browse.Reason);
                return [];
            }

            var results = new List<IndexerSearchResult>();

            foreach (var candidate in browse.Candidates)
            {
                if (AbookSearchResults.From(indexer, forum.Site, candidate) is { } result)
                {
                    results.Add(result);
                }
            }

            _logger.LogInformation(
                "abook.link returned {Count} usable results of {Inspected} inspected for {Query}",
                results.Count, browse.Candidates.Count, query);

            return results;
        }
    }
}
