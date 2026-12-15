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

        /// <summary>Every check the setting names must agree.</summary>
        public const string EveryNamedCheck = "checks";

        /// <summary>
        /// Length agrees, at least three of the four agree, and neither the recording's
        /// title nor its narrator disagrees. The operator's rule of 2026-12-15: a transcript
        /// that misheard something should not hold back a book the rest of the evidence
        /// settles, and the length - to 2% - is what says it is this recording.
        /// </summary>
        public const string LengthPlusTwo = "length-plus-two";

        /// <param name="row">The row.</param>
        /// <param name="outcomes">Each check's outcome as stored on the row: key to "agrees", "disagrees", "partly" or "unknown".</param>
        /// <param name="required">The checks that must agree, under <see cref="EveryNamedCheck"/>.</param>
        /// <param name="rule">Which rule: <see cref="EveryNamedCheck"/> or <see cref="LengthPlusTwo"/>.</param>
        /// <param name="otherRecordingOnOffer">Whether another row on offer is a recording of the same book.</param>
        /// <returns>Null when the row may be imported, otherwise why not.</returns>
        public static string? WhyNot(
            FoundBook row,
            IReadOnlyDictionary<string, string> outcomes,
            IReadOnlySet<string> required,
            string? rule = EveryNamedCheck,
            bool otherRecordingOnOffer = false)
        {
            ArgumentNullException.ThrowIfNull(row);
            if (row.State != FoundBookState.Pending)
            {
                return "not on offer";
            }

            if (row.LibraryStatus == FoundBookLibraryStatus.InLibrary)
            {
                return "already in the library";
            }

            if (string.Equals(row.IdentityStanding, FoundBookStandingNames.Of(FoundBookStanding.DifferentBook), StringComparison.Ordinal))
            {
                return "the recording names another book";
            }

            string Outcome(string key) => outcomes.TryGetValue(key, out var outcome) ? outcome : "unknown";

            // Files that run to the edition's length within 2% are all there, whatever
            // their numbering could not say - "numbered 1-37 with no total" is complete
            // when 37 parts make the whole running time.
            var complete = row.Completeness == FoundBookCompleteness.Complete
                || (row.Completeness == FoundBookCompleteness.Unknown && Outcome(FoundBookCheckKeys.Length) == "agrees");
            if (!complete)
            {
                return "not known to be complete";
            }

            // Which of two readings to keep is the operator's choice, not a guess.
            if (otherRecordingOnOffer)
            {
                return "another recording of this book is on offer";
            }

            if (string.Equals(rule, LengthPlusTwo, StringComparison.OrdinalIgnoreCase))
            {
                // A recording no catalogue sells, vouched for by an unabridged Open Library
                // listing: no length is to be had, so the narrator and the book stand in -
                // the narrator heard is the listing's, and the title agrees by name or by ear.
                // The files have to be complete by their own numbering; nothing else can say so.
                if (!string.IsNullOrWhiteSpace(row.MatchEditionJson) && Outcome(FoundBookCheckKeys.Length) == "unknown")
                {
                    if (row.Completeness != FoundBookCompleteness.Complete)
                    {
                        return "not known to be complete";
                    }

                    var corroborated = Outcome(FoundBookCheckKeys.Names) == "agrees" || Outcome(FoundBookCheckKeys.Heard) == "agrees";
                    return Outcome(FoundBookCheckKeys.Narrator) == "agrees" && corroborated && Outcome(FoundBookCheckKeys.Heard) != "disagrees"
                        ? null
                        : "the listed recording is not confirmed by its narrator and its title";
                }

                if (Outcome(FoundBookCheckKeys.Length) != "agrees")
                {
                    return "length not agreeing";
                }

                if (Outcome(FoundBookCheckKeys.Heard) == "disagrees" || Outcome(FoundBookCheckKeys.Narrator) == "disagrees")
                {
                    return "the recording disagrees with the match";
                }

                var agreeing = Known.Count(key => Outcome(key) == "agrees");
                return agreeing >= 3 ? null : $"only {agreeing} checks agreeing";
            }

            var missing = required.Where(key => Outcome(key) != "agrees").ToList();
            return missing.Count == 0 ? null : $"{string.Join(", ", missing)} not agreeing";
        }
    }
}
