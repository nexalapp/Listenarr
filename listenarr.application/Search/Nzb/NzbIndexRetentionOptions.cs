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
namespace Listenarr.Application.Search.Nzb
{
    /// <summary>
    /// How long each free index keeps what it lists, in days.
    ///
    /// <para>
    /// An index drops a post once it is older than this, so asking it about one is a
    /// request whose answer is known - and, where the post has to be thanked before it
    /// shows its search string, a thank pressed in public for nothing. The figures are
    /// the indexes' own and they do change, which is why they are settings rather than
    /// numbers in the code: put a <c>NzbIndexRetention</c> section in
    /// <c>config/appsettings/appsettings.json</c> to override one. Nought, or less,
    /// means no limit is assumed and the index is always asked.
    /// </para>
    /// </summary>
    public sealed class NzbIndexRetentionOptions
    {
        /// <summary>The configuration section these are read from.</summary>
        public const string Section = "NzbIndexRetention";

        /// <summary>nzbindex.com and nzbindex.nl, which are one index.</summary>
        public int NzbIndexDays { get; set; } = 1000;

        /// <summary>binsearch.info.</summary>
        public int BinsearchDays { get; set; } = 700;

        /// <summary>A figure in days as a span, or null where it sets no limit.</summary>
        public static TimeSpan? Span(int days) => days > 0 ? TimeSpan.FromDays(days) : null;
    }
}
