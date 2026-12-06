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

using Listenarr.Application.Audiobooks.Suggestions;
using Microsoft.EntityFrameworkCore;

namespace Listenarr.Infrastructure.Persistence.Repositories
{
    public sealed class EfReleaseIndexAskRepository(ListenArrDbContext db) : IReleaseIndexAskRepository
    {
        public async Task RecordAsync(IReadOnlyCollection<ReleaseIndexAsk> asks, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(asks);
            if (asks.Count == 0)
            {
                return;
            }

            // A pass writes a handful of rows about one release, so the rows already
            // held are read release by release rather than row by row.
            foreach (var release in asks.GroupBy(ask => ask.ReleaseKey, StringComparer.OrdinalIgnoreCase))
            {
                var held = await db.ReleaseIndexAsks
                    .Where(ask => ask.ReleaseKey == release.Key)
                    .ToListAsync(cancellationToken);

                foreach (var incoming in release)
                {
                    var existing = held.FirstOrDefault(ask =>
                        string.Equals(ask.Kind, incoming.Kind, StringComparison.Ordinal)
                        && string.Equals(ask.IndexName, incoming.IndexName, StringComparison.OrdinalIgnoreCase));
                    if (existing is null)
                    {
                        db.ReleaseIndexAsks.Add(incoming);
                        held.Add(incoming);
                    }
                    else
                    {
                        ReleaseIndexLedger.Merge(existing, incoming);
                    }
                }
            }

            await db.SaveChangesAsync(cancellationToken);
            db.ChangeTracker.Clear();
        }

        public async Task<IReadOnlyList<ReleaseIndexAsk>> GetForReleaseAsync(
            string releaseKey, CancellationToken cancellationToken = default) =>
            await db.ReleaseIndexAsks
                .AsNoTracking()
                .Where(ask => ask.ReleaseKey == releaseKey)
                .OrderBy(ask => ask.Kind)
                .ThenBy(ask => ask.IndexName)
                .ToListAsync(cancellationToken);

        public async Task<IReadOnlyDictionary<string, ReleaseIndexAsk>> GetForIndexAsync(
            string kind, string indexName, CancellationToken cancellationToken = default) =>
            (await db.ReleaseIndexAsks
                .AsNoTracking()
                .Where(ask => ask.Kind == kind && ask.IndexName == indexName)
                .ToListAsync(cancellationToken))
                .ToDictionary(ask => ask.ReleaseKey, StringComparer.OrdinalIgnoreCase);

        public async Task<IReadOnlyList<ReleaseIndexAnswerCount>> CountAsync(CancellationToken cancellationToken = default) =>
            (await db.ReleaseIndexAsks
                .AsNoTracking()
                .GroupBy(ask => new { ask.Kind, ask.IndexName, ask.Answer })
                .Select(group => new
                {
                    group.Key.Kind,
                    group.Key.IndexName,
                    group.Key.Answer,
                    Releases = group.Count(),
                    Latest = group.Max(ask => ask.RecordedAt)
                })
                .ToListAsync(cancellationToken))
                .Select(row => new ReleaseIndexAnswerCount(row.Kind, row.IndexName, row.Answer, row.Releases, row.Latest))
                .ToList();

        public async Task<IReadOnlyDictionary<string, int>> CountRecordedAsync(
            string kind, IReadOnlyCollection<string> indexNames, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(indexNames);
            if (indexNames.Count == 0)
            {
                return new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            }

            var names = indexNames.ToList();
            return (await db.ReleaseIndexAsks
                .AsNoTracking()
                .Where(ask => ask.Kind == kind && names.Contains(ask.IndexName))
                .GroupBy(ask => ask.ReleaseKey)
                .Select(group => new { Key = group.Key, Recorded = group.Count() })
                .ToListAsync(cancellationToken))
                .ToDictionary(row => row.Key, row => row.Recorded, StringComparer.OrdinalIgnoreCase);
        }
    }
}
