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

namespace Listenarr.Domain.FoundBooks
{
    /// <summary>
    /// Whether a found book may be imported without a person looking at it.
    ///
    /// <para>
    /// The operator's rule, 2026-12-11: only when the checks agree - all four to start -
    /// and configurable from there. The checks say the files are the matched book; they
    /// do not say the whole book is there, so the row must also read complete. Never a
    /// book the library already holds, and never one whose recording named another book,
    /// whichever checks are asked for.
    /// </para>
    /// </summary>
    public static class FoundBookAutoImportGate
    {
        public const string AllChecks = "names,length,heard,narrator";

        private static readonly string[] Known = [FoundBookCheckKeys.Names, FoundBookCheckKeys.Length, FoundBookCheckKeys.Heard, FoundBookCheckKeys.Narrator];

        /// <summary>The checks a setting asks for. Nothing recognisable is all four: an empty gate must not open to everything.</summary>
        public static IReadOnlySet<string> Required(string? setting)
        {
            var named = (setting ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(key => key.ToLowerInvariant())
                .Where(key => Known.Contains(key))
                .ToHashSet(StringComparer.Ordinal);
            return named.Count == 0 ? Known.ToHashSet(StringComparer.Ordinal) : named;
        }

        /// <param name="row">The row.</param>
        /// <param name="outcomes">Each check's outcome as stored on the row: key to "agrees", "disagrees", "partly" or "unknown".</param>
        /// <param name="required">The checks that must agree.</param>
        /// <returns>Null when the row may be imported, otherwise why not.</returns>
        public static string? WhyNot(FoundBook row, IReadOnlyDictionary<string, string> outcomes, IReadOnlySet<string> required)
        {
            ArgumentNullException.ThrowIfNull(row);
            if (row.State != FoundBookState.Pending)
            {
                return "not on offer";
            }

            if (row.Completeness != FoundBookCompleteness.Complete)
            {
                return "not known to be complete";
            }

            if (row.LibraryStatus == FoundBookLibraryStatus.InLibrary)
            {
                return "already in the library";
            }

            if (string.Equals(row.IdentityStanding, FoundBookStandingNames.Of(FoundBookStanding.DifferentBook), StringComparison.Ordinal))
            {
                return "the recording names another book";
            }

            var missing = required.Where(key => !outcomes.TryGetValue(key, out var outcome) || outcome != "agrees").ToList();
            return missing.Count == 0 ? null : $"{string.Join(", ", missing)} not agreeing";
        }
    }
}
