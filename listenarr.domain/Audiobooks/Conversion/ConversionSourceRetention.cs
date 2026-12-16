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
using Listenarr.Domain.Configuration;

namespace Listenarr.Domain.Audiobooks.Conversion
{
    /// <summary>
    /// Whether a finished conversion may delete its sources.
    ///
    /// The converter proves the M4B holds everything the sources did. It cannot prove the
    /// sources were one book: a series imported whole against a single record converts
    /// perfectly into one file holding every novel, and the separate files are then the
    /// only practical way to take it apart again. The record's runtime is what tells them
    /// apart, so a conversion that runs well past it archives its sources instead.
    /// </summary>
    public static class ConversionSourceRetention
    {
        /// <summary>
        /// How far past its listed runtime a book may run and still be taken for one book.
        /// Another edition or a slower reading fits inside this; a second novel does not.
        /// </summary>
        public const double LongestPlausibleRatio = 1.2;

        /// <summary>
        /// The longest a book with no listed runtime may run before it is doubted. Some
        /// single novels are longer, and archiving those costs only disk space.
        /// </summary>
        public static readonly TimeSpan LongestWithoutRuntime = TimeSpan.FromHours(40);

        public static bool RunsPastOneBook(TimeSpan converted, int? runtimeMinutes)
            => runtimeMinutes is > 0
                ? converted.TotalMinutes > runtimeMinutes.Value * LongestPlausibleRatio
                : converted > LongestWithoutRuntime;

        /// <summary>
        /// The disposition to apply. Only deletion is ever overridden: archiving and
        /// keeping both leave the sources recoverable already.
        /// </summary>
        public static ConversionSourceDisposition Resolve(
            ConversionSourceDisposition configured,
            TimeSpan converted,
            int? runtimeMinutes)
            => configured == ConversionSourceDisposition.Delete && RunsPastOneBook(converted, runtimeMinutes)
                ? ConversionSourceDisposition.Archive
                : configured;
    }
}
