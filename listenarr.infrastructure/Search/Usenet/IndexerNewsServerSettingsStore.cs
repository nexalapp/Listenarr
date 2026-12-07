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
using Listenarr.Application.Search.Usenet;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.Search.Usenet
{
    /// <summary>
    /// Keeps the news server's settings in the own index's row of the indexer list.
    ///
    /// <para>
    /// The row is the record: the indexer form edits it, the list's switch turns it
    /// off, and deleting it takes the server away. This reads what the row says for
    /// the parts that live for the whole process - the worker, the resolver, the NZB
    /// writer - and writes it for the two things done outside the form, copying the
    /// login from the download client and switching the reading on and off.
    /// </para>
    ///
    /// <para>
    /// A row switched off is no server at all to them: it is not read from, and what
    /// has been read is not offered, because a release found could not be fetched.
    /// </para>
    /// </summary>
    public sealed class IndexerNewsServerSettingsStore(
        IServiceScopeFactory scopes,
        LegacyNewsServerFile legacy,
        TimeProvider time,
        ILogger<IndexerNewsServerSettingsStore> logger) : INewsServerSettingsStore
    {
        /// <summary>
        /// How long an answer is trusted. The worker asks between every stretch it
        /// reads, several times a second at speed, and the row changes when a person
        /// changes it: two seconds is prompt to them and nothing to the database.
        /// </summary>
        private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(2);

        private readonly SemaphoreSlim _gate = new(1, 1);
        private NewsServerSettings? _known;
        private long _knownAt;
        private bool _legacyLookedFor;

        public async Task<NewsServerSettings> ReadAsync(CancellationToken ct = default)
        {
            if (_known is { } known && time.GetElapsedTime(Volatile.Read(ref _knownAt)) < Fresh)
            {
                return known;
            }

            await _gate.WaitAsync(ct);
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var indexers = scope.ServiceProvider.GetRequiredService<IIndexerRepository>();
                var row = await SettleLegacyAsync(indexers, await FindAsync(indexers, ct), ct);
                var settings = row is { IsEnabled: true } ? UsenetIndexRow.Read(row) : NewsServerSettings.Empty;
                Volatile.Write(ref _knownAt, time.GetTimestamp());
                _known = settings;
                return settings;
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task SaveAsync(NewsServerSettings settings, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(settings);
            await _gate.WaitAsync(ct);
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var indexers = scope.ServiceProvider.GetRequiredService<IIndexerRepository>();
                var now = time.GetUtcNow().UtcDateTime;
                if (await FindAsync(indexers, ct) is { } row)
                {
                    UsenetIndexRow.Write(row, settings);
                    row.UpdatedAt = now;
                    await indexers.UpdateAsync(row, ct);
                }
                else if (settings.HasServer)
                {
                    // No server and no row is nothing to keep: a row is made when there
                    // is something to put in it.
                    await AddAsync(indexers, settings, now, ct);
                }

                _known = null;
            }
            finally
            {
                _gate.Release();
            }
        }

        private static async Task<Indexer?> FindAsync(IIndexerRepository indexers, CancellationToken ct) =>
            (await indexers.GetAllAsync(ct)).Where(UsenetIndexRow.Is).OrderBy(indexer => indexer.Id).FirstOrDefault();

        private static Task<Indexer> AddAsync(
            IIndexerRepository indexers, NewsServerSettings settings, DateTime now, CancellationToken ct)
        {
            var row = UsenetIndexRow.New();
            UsenetIndexRow.Write(row, settings);
            row.CreatedAt = now;
            row.UpdatedAt = now;
            return indexers.AddAsync(row, ct);
        }

        /// <summary>
        /// Carries a login entered before the index was a row into one, the first time
        /// the row is looked for, and removes the file either way. Once: after it, no
        /// row means the row was deleted, and a file left lying about must not bring
        /// back a server the person took away - which is also why the file goes when
        /// a row already exists and there is nothing to carry.
        /// </summary>
        private async Task<Indexer?> SettleLegacyAsync(IIndexerRepository indexers, Indexer? row, CancellationToken ct)
        {
            if (_legacyLookedFor)
            {
                return row;
            }

            _legacyLookedFor = true;
            if (row is null && await legacy.ReadAsync(ct) is { } settings)
            {
                // The password is already in the protected form the row keeps, made by
                // the same protector, so it is carried across as it stands.
                row = await AddAsync(indexers, settings, time.GetUtcNow().UtcDateTime, ct);
                logger.LogInformation(
                    "The own index's news server moved from news-server.json into the indexer list as '{Name}'", row.Name);
            }

            legacy.Remove();
            return row;
        }
    }
}
