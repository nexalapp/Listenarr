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
using System.Net.Sockets;
using System.Text;
using Listenarr.Application.Search.Usenet;

namespace Listenarr.Tests.Features.Infrastructure.Search.Usenet
{
    /// <summary>A group held in memory, read the way a news server's is.</summary>
    internal sealed class FakeNewsSession(string group, IReadOnlyList<OverviewLine> articles) : INewsSession
    {
        public List<(long First, long Last)> Asked { get; } = [];

        public long? LowestListed { get; init; }

        public Task<NewsGroupStatus> SelectGroupAsync(string name, CancellationToken ct = default) =>
            name == group
                ? Task.FromResult(new NewsGroupStatus(
                    articles.Count, LowestListed ?? articles.Min(a => a.Number), articles.Max(a => a.Number)))
                : throw new NewsServerException($"The server does not carry {name}.");

        public Task<long> ReadOverviewAsync(
            long first, long last, Action<OverviewLine> onLine, CancellationToken ct = default)
        {
            Asked.Add((first, last));
            long bytes = 0;
            foreach (var article in articles.Where(a => a.Number >= first && a.Number <= last).OrderBy(a => a.Number))
            {
                onLine(article);
                bytes += 200;
            }

            return Task.FromResult(bytes);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    internal sealed class FakeNewsServer(Func<INewsSession> open) : INewsServer
    {
        public int Opened { get; private set; }

        public Task<INewsSession> OpenAsync(NewsServerSettings settings, CancellationToken ct = default)
        {
            Opened++;
            return Task.FromResult(open());
        }
    }

    internal sealed class MemoryNewsServerSettings(NewsServerSettings settings) : INewsServerSettingsStore
    {
        public NewsServerSettings Current { get; private set; } = settings;

        public Task<NewsServerSettings> ReadAsync(CancellationToken ct = default) => Task.FromResult(Current);

        public Task SaveAsync(NewsServerSettings settings, CancellationToken ct = default)
        {
            Current = settings;
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// The indexer list held in memory. Reads hand out copies, as the real one's
    /// untracked reads do, so a change that is never saved is never seen.
    /// </summary>
    internal sealed class MemoryIndexers : IIndexerRepository
    {
        private readonly List<Indexer> _rows = [];
        private int _lastId;

        public IReadOnlyList<Indexer> Rows => _rows;

        public Task<Indexer?> GetByIdAsync(int id, CancellationToken ct = default) =>
            Task.FromResult(_rows.Where(row => row.Id == id).Select(Copy).FirstOrDefault());

        public Task<Indexer?> GetByNameAsync(string name, CancellationToken ct = default) =>
            Task.FromResult(_rows.Where(row => row.Name == name).Select(Copy).FirstOrDefault());

        public Task<List<Indexer>> GetAllAsync(CancellationToken ct = default) =>
            Task.FromResult(_rows.Select(Copy).ToList());

        public Task<List<Indexer>> GetEnabledAsync(bool isAutomaticSearch, CancellationToken ct = default) =>
            Task.FromResult(_rows
                .Where(row => row.IsEnabled && (isAutomaticSearch ? row.EnableAutomaticSearch : row.EnableInteractiveSearch))
                .Select(Copy)
                .ToList());

        public Task<Indexer> AddAsync(Indexer indexer, CancellationToken ct = default)
        {
            indexer.Id = ++_lastId;
            _rows.Add(Copy(indexer));
            return Task.FromResult(indexer);
        }

        public Task UpdateAsync(Indexer indexer, CancellationToken ct = default)
        {
            var at = _rows.FindIndex(row => row.Id == indexer.Id);
            if (at < 0)
            {
                throw new InvalidOperationException($"Indexer {indexer.Id} not found.");
            }

            _rows[at] = Copy(indexer);
            return Task.CompletedTask;
        }

        public Task DeleteAsync(int id, CancellationToken ct = default)
        {
            _rows.RemoveAll(row => row.Id == id);
            return Task.CompletedTask;
        }

        private static Indexer Copy(Indexer row) =>
            System.Text.Json.JsonSerializer.Deserialize<Indexer>(System.Text.Json.JsonSerializer.Serialize(row))!;
    }

    /// <summary>A clock a test moves by hand.</summary>
    internal sealed class HandClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _now.Ticks;

        public void Pass(TimeSpan time) => _now += time;
    }

    /// <summary>Marks a secret rather than hiding it, so a test can see which form it is looking at.</summary>
    internal sealed class MarkingProtector : ISecretProtector
    {
        public string Protect(string plaintext) => "protected:" + plaintext;

        public string Unprotect(string protectedValue) =>
            protectedValue.StartsWith("protected:", StringComparison.Ordinal)
                ? protectedValue["protected:".Length..]
                : throw new InvalidOperationException("Not something this protector made.");
    }

    internal static class Posts
    {
        public const string Group = "alt.binaries.mp3.abooks";

        public static readonly DateTime Posted = new(2023, 5, 1, 12, 0, 0, DateTimeKind.Utc);

        /// <summary>
        /// The articles of one file as a poster sends them, numbered from
        /// <paramref name="from"/>: the subject shape most of the library's NZBs carry.
        /// </summary>
        public static IEnumerable<OverviewLine> File(
            long from, string name, int parts, string poster = "poster@example.test", int place = 1, int of = 1,
            DateTime? posted = null, IEnumerable<int>? missing = null)
        {
            var gone = new HashSet<int>(missing ?? []);
            for (var part = 1; part <= parts; part++)
            {
                if (!gone.Contains(part))
                {
                    yield return new OverviewLine(
                        from + part - 1,
                        $"[{place:00}/{of:00}] - \"{name}\" yEnc ({part}/{parts})",
                        poster,
                        posted ?? Posted,
                        $"<{name}.{part}@example.test>",
                        740_000);
                }
            }
        }
    }

    /// <summary>
    /// A news server that says what it is told to, for exercising the client against
    /// the wire: one connection, plain text.
    /// </summary>
    internal sealed class ScriptedNntpServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly Task _serving;

        public ScriptedNntpServer(string greeting, Func<string, string?> answer)
        {
            _listener.Start();
            _serving = ServeAsync(greeting, answer);
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        public List<string> Received { get; } = [];

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            try
            {
                await _serving.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (Exception ex) when (ex is SocketException or IOException or ObjectDisposedException or TimeoutException)
            {
                // The listener was stopped under it, which is how it is told to finish.
            }
        }

        private async Task ServeAsync(string greeting, Func<string, string?> answer)
        {
            using var client = await _listener.AcceptTcpClientAsync();
            await using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.Latin1);
            await stream.WriteAsync(Encoding.Latin1.GetBytes(greeting + "\r\n"));
            while (await reader.ReadLineAsync() is { } command)
            {
                Received.Add(command);
                if (answer(command) is not { } reply)
                {
                    return;
                }

                await stream.WriteAsync(Encoding.Latin1.GetBytes(reply));
                if (command == "QUIT")
                {
                    return;
                }
            }
        }
    }
}
