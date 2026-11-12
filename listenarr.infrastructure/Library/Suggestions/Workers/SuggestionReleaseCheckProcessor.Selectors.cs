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
using Listenarr.Application.Audiobooks.AutoGrab;
using Listenarr.Application.Audiobooks.Suggestions;

namespace Listenarr.Infrastructure.Library.Suggestions.Workers
{
    /// <summary>
    /// Which books are candidates, in what order, and when each next falls due.
    ///
    /// <para>
    /// Split from the cycle itself because the two answer different questions - one is
    /// "what runs now", these are "what counts and in what order" - and together they
    /// took the file past the length ActiveProductionSourceFiles_RemainFocused allows.
    /// </para>
    /// </summary>
    public partial class SuggestionReleaseCheckProcessor
    {

        /// <summary>
        /// The books to check: series gaps first, because a missing book in a series the
        /// library has started is the likeliest add and there are far fewer of them, then
        /// author catalogs, each in the order the page shows them. Each book once, however
        /// many groups list it.
        /// </summary>
        internal static IEnumerable<AvailabilityCheckTarget> Due(
            SuggestionSnapshot snapshot,
            IReadOnlyDictionary<string, SuggestionRelease> checks,
            DateTime now,
            TimeSpan notFoundRecheck,
            bool dueOnly = true)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return snapshot.Series.SelectMany(group => group.Missing)
                    .Select(book => (Book: book, Key: AutoGrabSources.Series))
                .Concat(snapshot.Authors.SelectMany(group => group.Missing)
                    .Select(book => (Book: book, Key: AutoGrabSources.Authors)))
                .Where(pair => !string.IsNullOrWhiteSpace(pair.Book.Asin) && seen.Add(pair.Book.Asin.Trim()))
                .Where(pair => !dueOnly || IsDue(pair.Book.Asin!.Trim(), checks, now, notFoundRecheck))
                .Select(pair => new AvailabilityCheckTarget(
                    pair.Book.Asin!.Trim(), pair.Book.Title, pair.Book.Authors,
                    pair.Book.SeriesNumber, pair.Book.Runtime, SourceKey: pair.Key));
        }

        /// <summary>
        /// The library's own books that are monitored and have no file: the ones whose
        /// answer decides whether they stand in the Wanted list or in the collapsed group
        /// of books nothing holds. A book with no ASIN cannot be asked about by ASIN and
        /// is left to a manual search.
        /// </summary>
        internal static IEnumerable<AvailabilityCheckTarget> DueInLibrary(
            IEnumerable<LibraryAudiobookListItem> library,
            IReadOnlyDictionary<string, SuggestionRelease> checks,
            DateTime now,
            TimeSpan notFoundRecheck,
            bool dueOnly = true)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return library
                .Where(item => item.Wanted || item.Unobtainable)
                .Where(item => !string.IsNullOrWhiteSpace(item.Asin) && seen.Add(item.Asin!.Trim()))
                .Where(item => !dueOnly || IsDue(item.Asin!.Trim(), checks, now, notFoundRecheck))
                .Select(item => new AvailabilityCheckTarget(
                    item.Asin!.Trim(),
                    item.Title ?? string.Empty,
                    item.Authors ?? [],
                    item.SeriesNumber,
                    item.Runtime,
                    item.Id));
        }

        /// <summary>
        /// The books the discovery tabs offer. They are asked about on the same terms as
        /// anything else; what kept them out was simply that nothing put them in the
        /// queue.
        /// </summary>
        internal static IEnumerable<AvailabilityCheckTarget> DueInDiscover(
            IEnumerable<(SuggestedBook Book, string SourceKey)> discovered,
            IReadOnlyDictionary<string, SuggestionRelease> checks,
            DateTime now,
            TimeSpan notFoundRecheck,
            bool dueOnly = true)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return discovered
                .Where(pair => !string.IsNullOrWhiteSpace(pair.Book.Asin) && seen.Add(pair.Book.Asin!.Trim()))
                .Where(pair => !dueOnly || IsDue(pair.Book.Asin!.Trim(), checks, now, notFoundRecheck))
                .Select(pair => new AvailabilityCheckTarget(
                    pair.Book.Asin!.Trim(), pair.Book.Title, pair.Book.Authors,
                    pair.Book.SeriesNumber, pair.Book.Runtime, SourceKey: pair.SourceKey));
        }

        /// <summary>A followed list's key, as auto-grab and the grab-order modal key it.</summary>
        private static string KeyOf(AutoGrabSource source) =>
            string.IsNullOrWhiteSpace(source.SectionId)
                ? source.Kind
                : $"{source.Kind}:{source.SectionId}";

        /// <summary>
        /// Where a book's list sits in the order. A list the order does not name goes
        /// after every list it does, rather than ahead of them: an unticked board should
        /// not outrank the ones somebody chose.
        /// </summary>
        private static int Rank(string? sourceKey, IReadOnlyDictionary<string, int> order) =>
            sourceKey is not null && order.TryGetValue(sourceKey, out var index)
                ? index
                : int.MaxValue;

        /// <summary>The recheck window for a book nothing held, as the settings ask for it.</summary>
        internal static TimeSpan NotFoundRecheckFrom(int configuredDays)
        {
            if (configuredDays <= 0)
            {
                return DefaultNotFoundRecheck;
            }

            var requested = TimeSpan.FromDays(configuredDays);
            return requested < MinimumNotFoundRecheck ? MinimumNotFoundRecheck : requested;
        }

        /// <summary>
        /// Whether this ASIN is due another check: never checked, or checked long enough
        /// ago for the answer it gave to be worth asking again.
        /// </summary>
        /// <summary>
        /// When this ASIN next falls due. The past - or the minimum - for one that is due
        /// already, which sorts it to the front of a forecast without a special case.
        /// </summary>
        internal static DateTime DueAtFor(
            string asin,
            IReadOnlyDictionary<string, SuggestionRelease> checks,
            TimeSpan notFoundRecheck)
        {
            if (!checks.TryGetValue(asin, out var check))
            {
                return DateTime.MinValue;
            }

            return check.CheckedAt + check.Status switch
            {
                SuggestionReleaseStatus.Found => FoundRecheck,
                SuggestionReleaseStatus.Unknown => UnknownRecheck,
                _ => notFoundRecheck
            };
        }

        internal static bool IsDue(
            string asin,
            IReadOnlyDictionary<string, SuggestionRelease> checks,
            DateTime now,
            TimeSpan notFoundRecheck)
        {
            if (!checks.TryGetValue(asin, out var check))
            {
                return true;
            }

            var after = check.Status switch
            {
                SuggestionReleaseStatus.Found => FoundRecheck,
                SuggestionReleaseStatus.Unknown => UnknownRecheck,
                _ => notFoundRecheck
            };

            return now - check.CheckedAt > after;
        }
    }
}
