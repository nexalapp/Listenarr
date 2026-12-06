/*
 * Listenarr - Audiobook Management System
 * Copyright (C) 2024-2025 Robbie Davis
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

using Listenarr.Application.Search.Nzb;

namespace Listenarr.Application.Audiobooks.Suggestions
{
    /// <summary>
    /// Turning what an attempt learned into rows, and deciding what a new row may
    /// replace. Kept free of storage so the rules can be read and tested by themselves.
    /// </summary>
    public static class ReleaseIndexLedger
    {
        private const int DetailLength = 512;

        /// <summary>
        /// One row for each index the resolver chain reached, or passed over with a
        /// reason. An index the chain never got to - because an earlier one had the
        /// release - is left without a row: it was not asked, and nothing needs it.
        /// </summary>
        public static List<ReleaseIndexAsk> FromResolution(
            string releaseKey,
            string? subject,
            IReadOnlyList<NzbResolverResult> attempts,
            DateTime now)
        {
            var rows = new List<ReleaseIndexAsk>(attempts.Count);
            foreach (var attempt in attempts)
            {
                // "(none)" stands in when there was no search string to ask anybody about.
                if (attempt.Failure == NzbResolutionFailure.NothingToResolve || string.IsNullOrWhiteSpace(attempt.Resolver))
                {
                    continue;
                }

                var answer = attempt.Succeeded
                    ? ReleaseIndexAnswers.Held
                    : attempt.Failure switch
                    {
                        NzbResolutionFailure.NotIndexed => attempt.Asked
                            ? ReleaseIndexAnswers.NotHeld
                            : ReleaseIndexAnswers.PastRetention,
                        NzbResolutionFailure.OnlyIncomplete => ReleaseIndexAnswers.Incomplete,
                        NzbResolutionFailure.Unavailable => ReleaseIndexAnswers.Unreachable,
                        _ => ReleaseIndexAnswers.NotAsked
                    };

                rows.Add(Row(releaseKey, ReleaseIndexAskKinds.Resolve, attempt.Resolver, answer, subject,
                    attempt.Succeeded ? null : attempt.Detail, now));
            }

            return rows;
        }

        /// <summary>
        /// "Not asked" for every index the attempt has no row for, with the reason.
        ///
        /// <para>
        /// Written when a release is given up on, so that it says something of every
        /// index there is. That is what makes the absence of a row mean one thing only -
        /// this index arrived after the release was last looked at - and it is why a
        /// release brought back for a new index is brought back once and not for ever.
        /// </para>
        /// </summary>
        public static List<ReleaseIndexAsk> Unasked(
            string releaseKey,
            string? subject,
            IEnumerable<string> indexNames,
            IReadOnlyCollection<ReleaseIndexAsk> recordedThisPass,
            string? reason,
            DateTime now) =>
            [
                .. indexNames
                    .Where(name => !recordedThisPass.Any(row =>
                        string.Equals(row.IndexName, name, StringComparison.OrdinalIgnoreCase)))
                    .Select(name => Row(releaseKey, ReleaseIndexAskKinds.Resolve, name, ReleaseIndexAnswers.NotAsked,
                        subject, reason, now))
            ];

        /// <summary>
        /// What an availability check learned: the indexer that had the book, the ones
        /// that answered without it, and the ones that failed. An indexer the check
        /// never reached, because an earlier one matched, gets no row.
        /// </summary>
        public static List<ReleaseIndexAsk> FromSearch(
            string releaseKey,
            IReadOnlyList<string> asked,
            IReadOnlyList<string> answered,
            string? heldBy,
            string? query,
            DateTime now) =>
            [
                .. asked
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(name =>
                    {
                        var held = string.Equals(name, heldBy, StringComparison.OrdinalIgnoreCase);
                        var answer = held
                            ? ReleaseIndexAnswers.Held
                            : answered.Contains(name, StringComparer.OrdinalIgnoreCase)
                                ? ReleaseIndexAnswers.NotHeld
                                : ReleaseIndexAnswers.Unreachable;
                        return Row(releaseKey, ReleaseIndexAskKinds.Search, name, answer, null,
                            held || string.IsNullOrWhiteSpace(query) ? null : $"Asked for \"{query}\".", now);
                    })
            ];

        /// <summary>
        /// Lays a new row over the one held, and says whether anything changed.
        ///
        /// <para>
        /// Something learned always replaces what was there. A record that nothing was
        /// learned - not asked, unreachable - replaces another such record, but not an
        /// answer about the same thing: "NZBKing does not hold this" must survive the
        /// next pass on which NZBKing is merely not allowed to be asked, or the token
        /// that bought the answer was spent for nothing. It gives way only when the
        /// question itself has changed, which is a post put up again under a new
        /// search string.
        /// </para>
        /// </summary>
        public static bool Merge(ReleaseIndexAsk held, ReleaseIndexAsk incoming)
        {
            ArgumentNullException.ThrowIfNull(held);
            ArgumentNullException.ThrowIfNull(incoming);

            var sameQuestion = incoming.Subject is null
                || string.Equals(held.Subject, incoming.Subject, StringComparison.Ordinal);
            if (!ReleaseIndexAnswers.IsAnswer(incoming.Answer)
                && ReleaseIndexAnswers.IsAnswer(held.Answer)
                && sameQuestion)
            {
                if (!ReleaseIndexAnswers.WasAsked(incoming.Answer))
                {
                    return false;
                }

                // It was asked again and did not answer: the answer stands, the request counts.
                held.Asks++;
                held.LastAskedAt = incoming.LastAskedAt ?? incoming.RecordedAt;
                return true;
            }

            held.Answer = incoming.Answer;
            held.Subject = incoming.Subject ?? held.Subject;
            held.Detail = incoming.Detail;
            held.RecordedAt = incoming.RecordedAt;
            if (ReleaseIndexAnswers.WasAsked(incoming.Answer))
            {
                held.Asks++;
                held.LastAskedAt = incoming.LastAskedAt ?? incoming.RecordedAt;
            }

            return true;
        }

        private static ReleaseIndexAsk Row(
            string releaseKey, string kind, string indexName, string answer, string? subject, string? detail, DateTime now) =>
            new()
            {
                ReleaseKey = releaseKey.Trim(),
                Kind = kind,
                IndexName = indexName.Trim(),
                Answer = answer,
                Subject = subject,
                Detail = string.IsNullOrWhiteSpace(detail)
                    ? null
                    : detail.Length > DetailLength ? detail[..DetailLength] : detail,
                RecordedAt = now,
                LastAskedAt = ReleaseIndexAnswers.WasAsked(answer) ? now : null,
                Asks = ReleaseIndexAnswers.WasAsked(answer) ? 1 : 0
            };
    }
}
