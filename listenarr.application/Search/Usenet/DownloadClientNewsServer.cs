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
    /// The news server a download client is already set up with, as that client gives it out.
    /// </summary>
    /// <remarks>
    /// <c>Number</c> and <c>Of</c>: which of the client's servers this is, and of how many in
    /// use. <c>Connections</c>: how many the client is set to hold to it, so the operator can
    /// see whether the account has one to spare.
    /// </remarks>
    public sealed record DownloadClientNewsServer(
        string ClientName,
        int Number,
        int Of,
        string Host,
        int Port,
        bool UseTls,
        string Username,
        string Password,
        int Connections)
    {
        /// <summary>Written out by hand: the generated text would carry the password into any log line.</summary>
        public override string ToString() => $"{ClientName} server {Number} ({Host}:{Port})";
    }

    /// <summary>A server to copy, or why there is none.</summary>
    public sealed record DownloadClientNewsServerAnswer(DownloadClientNewsServer? Server, string? Problem);

    /// <summary>
    /// Asks a download client the app already sends to which news server it uses.
    ///
    /// <para>
    /// Only ever asked on the operator's say-so. The login is another program's secret:
    /// taking it is something a person decides, once, by pressing for it - not something
    /// the app does because it happens to hold the means.
    /// </para>
    /// </summary>
    public interface IDownloadClientNewsServerSource
    {
        Task<DownloadClientNewsServerAnswer> ReadAsync(CancellationToken ct = default);
    }
}
