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
using Microsoft.Data.Sqlite;

namespace Listenarr.Infrastructure.Search.Usenet
{
    /// <summary>
    /// The index, in a SQLite file of its own.
    ///
    /// <para>
    /// Its own file because it is nothing like the rest of the database: millions of
    /// rows written in bulk, all of it derivable again from the provider, none of it
    /// worth a place in a backup or a migration. It can be deleted with the app
    /// stopped and nothing is lost but the time to read the group again.
    /// </para>
    /// </summary>
    public sealed class SqliteUsenetIndexStore(IApplicationPathService paths) : IUsenetIndexStore
    {
        private const string Schema = """
            PRAGMA journal_mode = WAL;
            PRAGMA synchronous = NORMAL;
            CREATE TABLE IF NOT EXISTS Files(
                Id INTEGER PRIMARY KEY,
                Subject TEXT NOT NULL,
                Poster TEXT NOT NULL,
                PostedUtc INTEGER NOT NULL,
                FirstArticle INTEGER NOT NULL,
                LastArticle INTEGER NOT NULL,
                PartsTotal INTEGER NOT NULL,
                PartsSeen INTEGER NOT NULL,
                Bytes INTEGER NOT NULL);
            CREATE UNIQUE INDEX IF NOT EXISTS IX_Files_Subject_Poster ON Files(Subject, Poster);
            CREATE INDEX IF NOT EXISTS IX_Files_FirstArticle ON Files(FirstArticle);
            CREATE TABLE IF NOT EXISTS Cursor(
                Id INTEGER PRIMARY KEY CHECK (Id = 1),
                GroupName TEXT NOT NULL,
                Low INTEGER NOT NULL,
                High INTEGER NOT NULL,
                ArticlesRead INTEGER NOT NULL,
                BytesRead INTEGER NOT NULL,
                OldestPostedUtc INTEGER NULL,
                ReadToTheStart INTEGER NOT NULL DEFAULT 0,
                UpdatedUtc INTEGER NOT NULL);
            """;

        private const string Upsert = """
            INSERT INTO Files(Subject, Poster, PostedUtc, FirstArticle, LastArticle, PartsTotal, PartsSeen, Bytes)
            VALUES ($subject, $poster, $posted, $first, $last, $total, $seen, $bytes)
            ON CONFLICT(Subject, Poster) DO UPDATE SET
                PostedUtc = min(PostedUtc, excluded.PostedUtc),
                FirstArticle = min(FirstArticle, excluded.FirstArticle),
                LastArticle = max(LastArticle, excluded.LastArticle),
                PartsTotal = max(PartsTotal, excluded.PartsTotal),
                PartsSeen = PartsSeen + excluded.PartsSeen,
                Bytes = Bytes + excluded.Bytes;
            """;

        private readonly string _path = paths.ResolveFromConfig("database", "usenet-index.db");
        private readonly SemaphoreSlim _writing = new(1, 1);
        private bool _ready;

        public async Task<UsenetIndexCursor?> GetCursorAsync(CancellationToken ct = default)
        {
            await using var connection = await OpenAsync(ct);
            await using var command = connection.CreateCommand();
            command.CommandText =
                "SELECT GroupName, Low, High, ArticlesRead, BytesRead, OldestPostedUtc, ReadToTheStart, UpdatedUtc FROM Cursor WHERE Id = 1";
            await using var reader = await command.ExecuteReaderAsync(ct);
            return await reader.ReadAsync(ct)
                ? new UsenetIndexCursor(
                    reader.GetString(0),
                    reader.GetInt64(1),
                    reader.GetInt64(2),
                    reader.GetInt64(3),
                    reader.GetInt64(4),
                    reader.IsDBNull(5) ? null : FromUnix(reader.GetInt64(5)),
                    reader.GetInt64(6) != 0,
                    FromUnix(reader.GetInt64(7)))
                : null;
        }

        public async Task AddAsync(
            IReadOnlyCollection<IndexedFile> sightings, UsenetIndexCursor cursor, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(sightings);
            ArgumentNullException.ThrowIfNull(cursor);

            await _writing.WaitAsync(ct);
            try
            {
                await using var connection = await OpenAsync(ct);
                await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct);

                await using (var upsert = connection.CreateCommand())
                {
                    upsert.Transaction = transaction;
                    upsert.CommandText = Upsert;
                    var subject = upsert.Parameters.Add("$subject", SqliteType.Text);
                    var poster = upsert.Parameters.Add("$poster", SqliteType.Text);
                    var posted = upsert.Parameters.Add("$posted", SqliteType.Integer);
                    var first = upsert.Parameters.Add("$first", SqliteType.Integer);
                    var last = upsert.Parameters.Add("$last", SqliteType.Integer);
                    var total = upsert.Parameters.Add("$total", SqliteType.Integer);
                    var seen = upsert.Parameters.Add("$seen", SqliteType.Integer);
                    var bytes = upsert.Parameters.Add("$bytes", SqliteType.Integer);
                    foreach (var file in sightings)
                    {
                        subject.Value = file.Subject;
                        poster.Value = file.Poster;
                        posted.Value = ToUnix(file.PostedUtc);
                        first.Value = file.FirstArticle;
                        last.Value = file.LastArticle;
                        total.Value = file.PartsTotal;
                        seen.Value = file.PartsSeen;
                        bytes.Value = file.Bytes;
                        await upsert.ExecuteNonQueryAsync(ct);
                    }
                }

                await using (var move = connection.CreateCommand())
                {
                    move.Transaction = transaction;
                    move.CommandText = """
                        INSERT INTO Cursor(
                            Id, GroupName, Low, High, ArticlesRead, BytesRead, OldestPostedUtc, ReadToTheStart, UpdatedUtc)
                        VALUES (1, $group, $low, $high, $articles, $bytes, $oldest, $start, $updated)
                        ON CONFLICT(Id) DO UPDATE SET
                            GroupName = excluded.GroupName, Low = excluded.Low, High = excluded.High,
                            ArticlesRead = excluded.ArticlesRead, BytesRead = excluded.BytesRead,
                            OldestPostedUtc = excluded.OldestPostedUtc, ReadToTheStart = excluded.ReadToTheStart,
                            UpdatedUtc = excluded.UpdatedUtc;
                        """;
                    move.Parameters.AddWithValue("$group", cursor.Group);
                    move.Parameters.AddWithValue("$low", cursor.Low);
                    move.Parameters.AddWithValue("$high", cursor.High);
                    move.Parameters.AddWithValue("$articles", cursor.ArticlesRead);
                    move.Parameters.AddWithValue("$bytes", cursor.BytesRead);
                    move.Parameters.AddWithValue(
                        "$oldest", cursor.OldestPostedUtc is { } oldest ? ToUnix(oldest) : DBNull.Value);
                    move.Parameters.AddWithValue("$start", cursor.ReadToTheStart ? 1 : 0);
                    move.Parameters.AddWithValue("$updated", ToUnix(cursor.UpdatedUtc));
                    await move.ExecuteNonQueryAsync(ct);
                }

                await transaction.CommitAsync(ct);
            }
            finally
            {
                _writing.Release();
            }
        }

        public async Task<IReadOnlyList<IndexedFile>> FindAsync(
            IReadOnlyList<string> words, int limit, CancellationToken ct = default)
        {
            var wanted = (words ?? []).Where(word => !string.IsNullOrWhiteSpace(word)).ToList();
            if (wanted.Count == 0)
            {
                return [];
            }

            await using var connection = await OpenAsync(ct);
            await using var command = connection.CreateCommand();
            var conditions = new List<string>();
            for (var index = 0; index < wanted.Count; index++)
            {
                // The word is somebody's text, so what LIKE gives meaning to is taken literally.
                var literal = wanted[index].Replace("\\", "\\\\", StringComparison.Ordinal)
                    .Replace("%", "\\%", StringComparison.Ordinal)
                    .Replace("_", "\\_", StringComparison.Ordinal);
                var name = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"$word{index}");
                conditions.Add($"Subject LIKE {name} ESCAPE '\\'");
                command.Parameters.AddWithValue(name, $"%{literal}%");
            }

            command.CommandText =
                "SELECT Subject, Poster, PostedUtc, FirstArticle, LastArticle, PartsTotal, PartsSeen, Bytes FROM Files WHERE "
                + string.Join(" AND ", conditions)
                + " LIMIT $limit";
            command.Parameters.AddWithValue("$limit", Math.Max(1, limit));
            return await ReadFilesAsync(command, ct);
        }

        public async Task<IReadOnlyList<IndexedFile>> ListNewestAsync(int skip, int take, CancellationToken ct = default)
        {
            await using var connection = await OpenAsync(ct);
            await using var command = connection.CreateCommand();

            // Article numbers are handed out as articles arrive, so the order of a
            // file's first one is the order things were posted in.
            command.CommandText =
                "SELECT Subject, Poster, PostedUtc, FirstArticle, LastArticle, PartsTotal, PartsSeen, Bytes FROM Files "
                + "ORDER BY FirstArticle DESC, Id DESC LIMIT $take OFFSET $skip";
            command.Parameters.AddWithValue("$take", Math.Max(1, take));
            command.Parameters.AddWithValue("$skip", Math.Max(0, skip));
            return await ReadFilesAsync(command, ct);
        }

        private static async Task<IReadOnlyList<IndexedFile>> ReadFilesAsync(SqliteCommand command, CancellationToken ct)
        {
            var found = new List<IndexedFile>();
            await using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                found.Add(new IndexedFile(
                    reader.GetString(0),
                    reader.GetString(1),
                    FromUnix(reader.GetInt64(2)),
                    reader.GetInt64(3),
                    reader.GetInt64(4),
                    reader.GetInt32(5),
                    reader.GetInt32(6),
                    reader.GetInt64(7)));
            }

            return found;
        }

        public async Task<UsenetIndexSize> MeasureAsync(CancellationToken ct = default)
        {
            await using var connection = await OpenAsync(ct);
            await using var command = connection.CreateCommand();

            // Rows are only ever added or all removed, so the highest id is the count -
            // and unlike a count it does not walk the table to be told.
            command.CommandText = "SELECT COALESCE(MAX(Id), 0) FROM Files";
            var files = Convert.ToInt64(await command.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture);

            long bytes = 0;
            foreach (var path in new[] { _path, _path + "-wal" })
            {
                var file = new FileInfo(path);
                bytes += file.Exists ? file.Length : 0;
            }

            return new UsenetIndexSize(files, bytes);
        }

        public async Task ClearAsync(CancellationToken ct = default)
        {
            await _writing.WaitAsync(ct);
            try
            {
                await using var connection = await OpenAsync(ct);
                await using var command = connection.CreateCommand();
                command.CommandText = "DELETE FROM Files; DELETE FROM Cursor; VACUUM;";
                await command.ExecuteNonQueryAsync(ct);
            }
            finally
            {
                _writing.Release();
            }
        }

        private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
        {
            var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _path }.ToString());
            try
            {
                if (!_ready)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                }

                await connection.OpenAsync(ct);
                if (!_ready)
                {
                    await using var schema = connection.CreateCommand();
                    schema.CommandText = Schema;
                    await schema.ExecuteNonQueryAsync(ct);
                    _ready = true;
                }

                return connection;
            }
            catch
            {
                await connection.DisposeAsync();
                throw;
            }
        }

        private static long ToUnix(DateTime utc) =>
            new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds();

        private static DateTime FromUnix(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
    }
}
