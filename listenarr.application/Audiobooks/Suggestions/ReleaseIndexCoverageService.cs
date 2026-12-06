/*
 * Listenarr - Audiobook Management System
 * Copyright (C) 2024-2025 Robbie Davis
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

using Listenarr.Application.Audiobooks.AutoGrab;

namespace Listenarr.Application.Audiobooks.Suggestions
{
    /// <summary>
    /// What one index has been asked, over every release it could be asked about.
    /// </summary>
    /// <param name="Kind">Which question; one of <see cref="ReleaseIndexAskKinds"/>.</param>
    /// <param name="IndexName">The index.</param>
    /// <param name="InUse">Whether it is asked today: in the resolver chain, or an enabled indexer.</param>
    /// <param name="Held">Releases it has.</param>
    /// <param name="NotHeld">Releases it answered about and does not have.</param>
    /// <param name="Incomplete">Releases it has with parts missing.</param>
    /// <param name="PastRetention">Releases older than it keeps anything.</param>
    /// <param name="Unreachable">Releases it was asked about and did not answer for.</param>
    /// <param name="NotAsked">Releases it was passed over for, with a reason recorded.</param>
    /// <param name="NeverAsked">Releases it could be asked about and has no record for at all.</param>
    /// <param name="Latest">When it last had anything recorded.</param>
    public sealed record ReleaseIndexCoverage(
        string Kind,
        string IndexName,
        bool InUse,
        int Held,
        int NotHeld,
        int Incomplete,
        int PastRetention,
        int Unreachable,
        int NotAsked,
        int NeverAsked,
        DateTime? Latest);

    /// <summary>One release, and what one index has said of it.</summary>
    public sealed record ReleaseIndexCoverageRow(
        string Key,
        string? ReleaseTitle,
        string Status,
        string Preparation,
        string? ReleaseDetail,
        string Answer,
        string? Detail,
        DateTime? RecordedAt,
        int Asks,
        DateTime? LastAskedAt = null);

    /// <summary>Reads the per-index record as the questions a person asks of it.</summary>
    public interface IReleaseIndexCoverageService
    {
        /// <summary>Every index and what it has been asked, by question.</summary>
        Task<IReadOnlyList<ReleaseIndexCoverage>> SummariseAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// The releases behind one figure: those one index gave one answer about, or -
        /// with <see cref="ReleaseIndexCoverageService.NeverAsked"/> - those it has no
        /// record for, which is the list to hand an index that has just been added.
        /// </summary>
        Task<IReadOnlyList<ReleaseIndexCoverageRow>> ListAsync(
            string kind, string indexName, string answer, int limit, CancellationToken cancellationToken = default);
    }

    public sealed class ReleaseIndexCoverageService(
        IReleaseIndexAskRepository asks,
        ISuggestionReleaseRepository releases,
        IIndexerRepository indexers,
        INzbResolverChain chain) : IReleaseIndexCoverageService
    {
        /// <summary>The answer that is the absence of one: no row for this release at this index.</summary>
        public const string NeverAsked = "NeverAsked";

        public async Task<IReadOnlyList<ReleaseIndexCoverage>> SummariseAsync(CancellationToken cancellationToken = default)
        {
            var counts = await asks.CountAsync(cancellationToken);
            var all = (await releases.GetAllAsync(cancellationToken)).Values.ToList();
            var searchable = all.Count;
            var resolvable = all.Count(IsForumRelease);

            var inChain = chain.IndexNames;
            var enabled = (await indexers.GetEnabledAsync(isAutomaticSearch: false, cancellationToken))
                .Select(indexer => indexer.Name)
                .ToList();

            // Every index that is asked today, and every one the record still remembers.
            var named = new List<(string Kind, string Name)>();
            named.AddRange(inChain.Select(name => (ReleaseIndexAskKinds.Resolve, name)));
            named.AddRange(enabled.Select(name => (ReleaseIndexAskKinds.Search, name)));
            named.AddRange(counts.Select(count => (count.Kind, count.IndexName)));

            var summary = new List<ReleaseIndexCoverage>();
            foreach (var index in named.Distinct(KindAndName.Comparer))
            {
                var mine = counts
                    .Where(count => KindAndName.Comparer.Equals((count.Kind, count.IndexName), index))
                    .ToList();
                var resolve = index.Kind == ReleaseIndexAskKinds.Resolve;
                summary.Add(new ReleaseIndexCoverage(
                    index.Kind,
                    index.Name,
                    (resolve ? inChain : enabled).Contains(index.Name, StringComparer.OrdinalIgnoreCase),
                    Of(mine, ReleaseIndexAnswers.Held),
                    Of(mine, ReleaseIndexAnswers.NotHeld),
                    Of(mine, ReleaseIndexAnswers.Incomplete),
                    Of(mine, ReleaseIndexAnswers.PastRetention),
                    Of(mine, ReleaseIndexAnswers.Unreachable),
                    Of(mine, ReleaseIndexAnswers.NotAsked),
                    // Rows outlive the releases they were about only where a release was
                    // removed, which does not happen today; the floor is for then.
                    Math.Max(0, (resolve ? resolvable : searchable) - mine.Sum(count => count.Releases)),
                    mine.Count == 0 ? null : mine.Max(count => count.Latest)));
            }

            return
            [
                .. summary
                    .OrderBy(coverage => coverage.Kind == ReleaseIndexAskKinds.Search ? 0 : 1)
                    .ThenByDescending(coverage => coverage.InUse)
                    .ThenBy(coverage => coverage.IndexName, StringComparer.OrdinalIgnoreCase)
            ];
        }

        private static int Of(List<ReleaseIndexAnswerCount> counts, string answer) =>
            counts.Where(count => count.Answer == answer).Sum(count => count.Releases);

        public async Task<IReadOnlyList<ReleaseIndexCoverageRow>> ListAsync(
            string kind, string indexName, string answer, int limit, CancellationToken cancellationToken = default)
        {
            var rows = await asks.GetForIndexAsync(kind, indexName, cancellationToken);
            var all = (await releases.GetAllAsync(cancellationToken)).Values;
            var neverAsked = string.Equals(answer, NeverAsked, StringComparison.OrdinalIgnoreCase);

            return
            [
                .. all
                    .Where(release => kind != ReleaseIndexAskKinds.Resolve || IsForumRelease(release))
                    .Select(release => (Release: release, Row: rows.GetValueOrDefault(release.Asin.Trim())))
                    .Where(pair => neverAsked
                        ? pair.Row is null
                        : pair.Row is not null && string.Equals(pair.Row.Answer, answer, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(pair => pair.Row?.RecordedAt ?? pair.Release.CheckedAt)
                    .Take(Math.Clamp(limit, 1, 5000))
                    .Select(pair => new ReleaseIndexCoverageRow(
                        pair.Release.Asin,
                        pair.Release.ReleaseTitle,
                        pair.Release.Status.ToString(),
                        pair.Release.Preparation.ToString(),
                        pair.Release.PreparationDetail ?? pair.Release.Detail,
                        pair.Row?.Answer ?? NeverAsked,
                        pair.Row?.Detail,
                        pair.Row?.RecordedAt,
                        pair.Row?.Asks ?? 0,
                        pair.Row?.LastAskedAt))
            ];
        }

        /// <summary>
        /// Whether the resolver chain is what turns this release into an NZB. Only a
        /// forum post is resolved through it; an indexer's own hit carries its link.
        /// </summary>
        private static bool IsForumRelease(SuggestionRelease release) =>
            release.Status == SuggestionReleaseStatus.Found
            && string.Equals(
                release.IndexerName, AutoGrabCandidate.AbookLinkIndexerName, StringComparison.OrdinalIgnoreCase);

        private sealed class KindAndName : IEqualityComparer<(string Kind, string Name)>
        {
            public static readonly KindAndName Comparer = new();

            public bool Equals((string Kind, string Name) x, (string Kind, string Name) y) =>
                string.Equals(x.Kind, y.Kind, StringComparison.Ordinal)
                && string.Equals(x.Name, y.Name, StringComparison.OrdinalIgnoreCase);

            public int GetHashCode((string Kind, string Name) value) =>
                HashCode.Combine(value.Kind, StringComparer.OrdinalIgnoreCase.GetHashCode(value.Name));
        }
    }
}
