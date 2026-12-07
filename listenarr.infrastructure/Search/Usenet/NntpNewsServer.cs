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

using System.Globalization;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using Listenarr.Application.Search.Usenet;

namespace Listenarr.Infrastructure.Search.Usenet
{
    /// <summary>
    /// Signs in to a news server over NNTP (RFC 3977) and turns whatever goes wrong
    /// into a sentence a person can act on.
    /// </summary>
    public sealed class NntpNewsServer(ISecretProtector secrets) : INewsServer
    {
        private static readonly TimeSpan ConnectWithin = TimeSpan.FromSeconds(20);

        public async Task<INewsSession> OpenAsync(NewsServerSettings settings, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(settings);
            if (!settings.HasServer)
            {
                throw new NewsServerException("No news server has been entered.");
            }

            var password = string.Empty;
            if (settings.HasPassword)
            {
                try
                {
                    password = secrets.Unprotect(settings.ProtectedPassword!);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw new NewsServerException("The saved password can no longer be read. Enter it again.", ex);
                }
            }

            // Either would end the command and begin another of the sender's choosing.
            if (settings.Username.AsSpan().IndexOfAny('\r', '\n') >= 0 || password.AsSpan().IndexOfAny('\r', '\n') >= 0)
            {
                throw new NewsServerException("The username or password holds a line break, which a server cannot be sent.");
            }

            var client = new TcpClient { NoDelay = true };
            try
            {
                using var connecting = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connecting.CancelAfter(ConnectWithin);
                await client.ConnectAsync(settings.Host, settings.Port, connecting.Token);

                Stream stream = client.GetStream();
                if (settings.UseTls)
                {
                    var secure = new SslStream(stream, leaveInnerStreamOpen: false);
                    await secure.AuthenticateAsClientAsync(
                        new SslClientAuthenticationOptions { TargetHost = settings.Host }, connecting.Token);
                    stream = secure;
                }

                var session = new NntpSession(client, stream);
                await session.SignInAsync(settings.Username, password, connecting.Token);
                return session;
            }
            catch (Exception ex)
            {
                client.Dispose();
                if (ex is NewsServerException)
                {
                    throw;
                }

                if (ex is OperationCanceledException && ct.IsCancellationRequested)
                {
                    throw;
                }

                throw new NewsServerException(Explain(ex, settings), ex);
            }
        }

        private static string Explain(Exception ex, NewsServerSettings settings) => ex switch
        {
            OperationCanceledException =>
                $"{settings.Host}:{settings.Port.ToString(CultureInfo.InvariantCulture)} did not answer within "
                + $"{ConnectWithin.TotalSeconds.ToString("F0", CultureInfo.InvariantCulture)} seconds.",
            AuthenticationException =>
                $"A secure connection to {settings.Host} could not be made: {ex.Message}"
                + (settings.Port == 119 ? " Port 119 is usually the unencrypted one; try 563, or turn TLS off." : string.Empty),
            SocketException socket =>
                $"{settings.Host}:{settings.Port.ToString(CultureInfo.InvariantCulture)} could not be reached: {socket.Message}",
            IOException =>
                $"The connection to {settings.Host} was closed before it could be used: {ex.Message}"
                + (settings.UseTls ? string.Empty : " The server may want TLS."),
            _ => $"The news server could not be used: {ex.Message}",
        };
    }

    /// <summary>One NNTP conversation. Commands go out one at a time and are answered in order.</summary>
    internal sealed class NntpSession(TcpClient client, Stream stream) : INewsSession
    {
        /// <summary>How long the server may say nothing mid-answer before it is taken to have gone.</summary>
        private static readonly TimeSpan QuietFor = TimeSpan.FromSeconds(90);

        // Byte for byte: a subject is whatever the poster sent, and a decoder that
        // guesses would lose the bytes a guess got wrong.
        private readonly StreamReader _reader = new(stream, Encoding.Latin1, false, 1 << 16, leaveOpen: true);

        public async Task SignInAsync(string username, string password, CancellationToken ct)
        {
            var greeting = await ReadStatusAsync(ct);
            if (greeting.Code is not (200 or 201))
            {
                throw new NewsServerException($"The server turned the connection away ({greeting.Code}): {greeting.Text}");
            }

            if (username.Length == 0)
            {
                return;
            }

            var user = await CommandAsync($"AUTHINFO USER {username}", ct);
            if (user.Code == 381)
            {
                user = await CommandAsync($"AUTHINFO PASS {password}", ct);
            }

            if (user.Code != 281)
            {
                throw new NewsServerException(user.Code is 481 or 482 or 502
                    ? $"The server refused the sign-in ({user.Code}): {user.Text}"
                    : $"The server did not accept the sign-in ({user.Code}): {user.Text}");
            }
        }

        public Task<NewsGroupStatus> SelectGroupAsync(string group, CancellationToken ct = default) =>
            HeldAsync(() => SelectAsync(group, ct));

        public Task<long> ReadOverviewAsync(
            long first, long last, Action<OverviewLine> onLine, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(onLine);
            return HeldAsync(() => ListAsync(first, last, onLine, ct));
        }

        /// <summary>
        /// A line that drops partway through is the server going away, and is said as
        /// that: left as the socket's own exception it reaches a page as a fault in
        /// this program, which it is not.
        /// </summary>
        private static async Task<T> HeldAsync<T>(Func<Task<T>> conversation)
        {
            try
            {
                return await conversation();
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
            {
                throw new NewsServerException($"The connection to the news server was lost: {ex.Message}", ex);
            }
        }

        private async Task<NewsGroupStatus> SelectAsync(string group, CancellationToken ct)
        {
            var answer = await CommandAsync($"GROUP {group}", ct);
            if (answer.Code == 411)
            {
                throw new NewsServerException($"The server does not carry {group}.");
            }

            // "211 count low high name"
            var fields = answer.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (answer.Code != 211
                || fields.Length < 3
                || !long.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out var count)
                || !long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var low)
                || !long.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out var high))
            {
                throw new NewsServerException($"The server would not open {group} ({answer.Code}): {answer.Text}");
            }

            return new NewsGroupStatus(count, low, high);
        }

        private async Task<long> ListAsync(long first, long last, Action<OverviewLine> onLine, CancellationToken ct)
        {
            if (last < first)
            {
                return 0;
            }

            var range = string.Create(CultureInfo.InvariantCulture, $"{first}-{last}");
            var answer = await CommandAsync($"XOVER {range}", ct);
            if (answer.Code is 500 or 501)
            {
                // The name the standard settled on; a server may know only one of them.
                answer = await CommandAsync($"OVER {range}", ct);
            }

            if (answer.Code is 420 or 423)
            {
                // Nothing left in that stretch: an answer, not a fault.
                return 0;
            }

            if (answer.Code != 224)
            {
                throw new NewsServerException($"The server would not list articles {range} ({answer.Code}): {answer.Text}");
            }

            using var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct);
            long bytes = 0;
            var lines = 0;
            try
            {
                while (true)
                {
                    if (lines++ % 2_000 == 0)
                    {
                        quiet.CancelAfter(QuietFor);
                    }

                    var line = await _reader.ReadLineAsync(quiet.Token)
                        ?? throw new NewsServerException("The server closed the connection partway through a listing.");
                    bytes += line.Length + 2;
                    if (line.Length == 1 && line[0] == '.')
                    {
                        return bytes;
                    }

                    if (OverviewLineParser.TryParse(line, out var article))
                    {
                        onLine(article);
                    }
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new NewsServerException("The server stopped answering partway through a listing.");
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                using var leaving = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await stream.WriteAsync(Encoding.Latin1.GetBytes("QUIT\r\n"), leaving.Token);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or SocketException)
            {
                // Leaving politely is a courtesy; the connection is closed either way.
            }

            _reader.Dispose();
            await stream.DisposeAsync();
            client.Dispose();
        }

        private async Task<(int Code, string Text)> CommandAsync(string command, CancellationToken ct)
        {
            await stream.WriteAsync(Encoding.Latin1.GetBytes(command + "\r\n"), ct);
            await stream.FlushAsync(ct);
            return await ReadStatusAsync(ct);
        }

        private async Task<(int Code, string Text)> ReadStatusAsync(CancellationToken ct)
        {
            using var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct);
            quiet.CancelAfter(QuietFor);
            string? line;
            try
            {
                line = await _reader.ReadLineAsync(quiet.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new NewsServerException("The server stopped answering.");
            }

            if (line is null)
            {
                throw new NewsServerException("The server closed the connection.");
            }

            if (line.Length < 3 || !int.TryParse(line.AsSpan(0, 3), NumberStyles.None, CultureInfo.InvariantCulture, out var code))
            {
                throw new NewsServerException("The server answered with something that is not NNTP. Is this a news server's address and port?");
            }

            return (code, line.Length > 4 ? line[4..].Trim() : string.Empty);
        }
    }
}
