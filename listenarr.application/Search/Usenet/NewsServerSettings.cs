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

namespace Listenarr.Application.Search.Usenet
{
    /// <summary>
    /// The news server the index is read from, and whether it is being read.
    ///
    /// <para>
    /// This is the operator's own Usenet provider - the same account the download
    /// client uses - entered here by hand. It is never copied out of the download
    /// client's configuration: that is another program's secret, and a login taken
    /// from there would change under this one without notice.
    /// </para>
    /// </summary>
    /// <remarks><c>ProtectedPassword</c>: The password as the secret protector holds it; never the password.</remarks>
    /// <remarks><c>Indexing</c>: 
    /// Whether the group's headers are being read. Off until switched on: a first read
    /// is every header the provider holds for the group, which is tens of gigabytes
    /// and, on an account sold by the gigabyte, is paid for.
    /// </remarks>
    public sealed record NewsServerSettings(
        string Host,
        int Port,
        bool UseTls,
        string Username,
        string? ProtectedPassword,
        string Group,
        bool Indexing)
    {
        /// <summary>
        /// Where audiobooks are posted. Measured 2026-12-06 on 6,204 kept NZBs: 97%
        /// went to this group and 93% to it alone.
        /// </summary>
        public const string DefaultGroup = "alt.binaries.mp3.abooks";

        public const int DefaultTlsPort = 563;

        public static NewsServerSettings Empty { get; } =
            new(string.Empty, DefaultTlsPort, true, string.Empty, null, DefaultGroup, false);

        public bool HasServer => !string.IsNullOrWhiteSpace(Host);

        public bool HasPassword => !string.IsNullOrEmpty(ProtectedPassword);
    }

    /// <summary>Where the news server settings are kept between runs.</summary>
    public interface INewsServerSettingsStore
    {
        Task<NewsServerSettings> ReadAsync(CancellationToken ct = default);

        Task SaveAsync(NewsServerSettings settings, CancellationToken ct = default);
    }

    /// <summary>A news server that can be signed in to.</summary>
    public interface INewsServer
    {
        /// <summary>Connects and signs in. Throws <see cref="NewsServerException"/> saying why not.</summary>
        Task<INewsSession> OpenAsync(NewsServerSettings settings, CancellationToken ct = default);
    }

    /// <summary>One signed-in connection. Not safe for two readers at once.</summary>
    public interface INewsSession : IAsyncDisposable
    {
        Task<NewsGroupStatus> SelectGroupAsync(string group, CancellationToken ct = default);

        /// <summary>
        /// Reads the overview of every article numbered <paramref name="first"/> to
        /// <paramref name="last"/> that the server still holds, handing each to
        /// <paramref name="onLine"/> as it arrives. Numbers the server no longer has
        /// are simply absent. Returns the bytes read off the wire.
        /// </summary>
        Task<long> ReadOverviewAsync(
            long first, long last, Action<OverviewLine> onLine, CancellationToken ct = default);
    }

    /// <remarks><c>Count</c>: The server's estimate of how many articles it holds. An estimate: RFC 3977 says so.</remarks>
    public sealed record NewsGroupStatus(long Count, long Low, long High);

    /// <summary>One article as the overview lists it: enough to place it in a file, and to fetch it.</summary>
    public readonly record struct OverviewLine(
        long Number, string Subject, string Poster, DateTime? PostedUtc, string MessageId, long Bytes);

    /// <summary>The server refused, or the conversation with it went wrong. The message is for a person.</summary>
    public sealed class NewsServerException : Exception
    {
        public NewsServerException(string message)
            : base(message)
        {
        }

        public NewsServerException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }
}
