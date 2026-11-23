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
            IReadOnlyDictionary<string, int> order,
            TimeSpan notFoundRecheck,
            bool mayUseMeteredIndex = false,
            bool dueOnly = true)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return snapshot.Series.SelectMany(group => group.Missing)
                    .Select(book => (Book: book, Key: AutoGrabSources.Series))
                .Concat(snapshot.Authors.SelectMany(group => group.Missing)
                    .Select(book => (Book: book, Key: AutoGrabSources.Authors)))
                .Where(pair => !string.IsNullOrWhiteSpace(pair.Book.Asin) && seen.Add(pair.Book.Asin.Trim()))
                .Where(pair => !dueOnly
                    || IsDue(pair.Book.Asin!.Trim(), pair.Key, checks, now, order, notFoundRecheck)
                    || NeedsGrab(pair.Book.Asin!.Trim(), checks, mayUseMeteredIndex))
                .Select(pair => new AvailabilityCheckTarget(
                    pair.Book.Asin!.Trim(), pair.Book.Title, pair.Book.Authors,
                    pair.Book.SeriesNumber, pair.Book.Runtime, SourceKey: pair.Key,
                    Book: pair.Book,
                    NeedsCheck: IsDue(pair.Book.Asin!.Trim(), pair.Key, checks, now, order, notFoundRecheck)));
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
            IReadOnlyDictionary<string, int> order,
            TimeSpan notFoundRecheck,
            bool mayUseMeteredIndex = false,
            bool dueOnly = true)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return library
                .Where(item => item.Wanted || item.Unobtainable)
                .Where(item => !string.IsNullOrWhiteSpace(item.Asin) && seen.Add(item.Asin!.Trim()))
                .Where(item => !dueOnly
                    || IsDue(item.Asin!.Trim(), null, checks, now, order, notFoundRecheck)
                    || NeedsGrab(item.Asin!.Trim(), checks, mayUseMeteredIndex))
                .Select(item => new AvailabilityCheckTarget(
                    item.Asin!.Trim(),
                    item.Title ?? string.Empty,
                    item.Authors ?? [],
                    item.SeriesNumber,
                    item.Runtime,
                    item.Id,
                    NeedsCheck: IsDue(item.Asin!.Trim(), null, checks, now, order, notFoundRecheck)));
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
            IReadOnlyDictionary<string, int> order,
            TimeSpan notFoundRecheck,
            bool mayUseMeteredIndex = false,
            bool dueOnly = true)
        {
            // Deliberately not deduplicated here. Sections are what the grab order ranks,
            // so a book offered by two of them must reach InGrabOrder with both of its
            // sections intact for the order to choose between them. Removing the
            // duplicate here gave it to whichever section the feed happened to yield
            // first, which is the opposite of "the first section it appears in the grab
            // order".
            // Keyed by what the book actually offers, not by Audible alone. Requiring an
            // ASIN here dropped 607 of the 868 books the Newly posted boards carried -
            // postings whose titles hold a format or a narrator, which Amazon has no entry
            // for and which an indexer does not need one to find. The check searches on
            // title and authors; the key only has to name the book consistently.
            return discovered
                .Select(pair => (pair.Book, pair.SourceKey, Key: SuggestionKey.For(pair.Book)))
                .Where(pair => !string.IsNullOrWhiteSpace(pair.Key))
                .Where(pair => !dueOnly
                    || IsDue(pair.Key, pair.SourceKey, checks, now, order, notFoundRecheck)
                    || NeedsGrab(pair.Key, checks, mayUseMeteredIndex))
                .Select(pair => new AvailabilityCheckTarget(
                    pair.Key, pair.Book.Title, pair.Book.Authors,
                    pair.Book.SeriesNumber, pair.Book.Runtime, SourceKey: pair.SourceKey,
                    Book: pair.Book,
                    NeedsCheck: IsDue(pair.Key, pair.SourceKey, checks, now, order, notFoundRecheck)));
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
        /// <summary>
        /// Library first, then the followed lists in grab order, each book kept once and
        /// claimed by the first list that names it.
        ///
        /// <para>
        /// The ordering has to happen before the deduplication, not after. A book on two
        /// lists is claimed by whichever occurrence is seen first, so deduplicating an
        /// unsorted concatenation hands it to whatever happened to be concatenated
        /// first - and `authors` and `series` are not in the grab order at all, so they
        /// rank last and should claim nothing another list wants. Grouping first and
        /// ranking the groups afterwards looks equivalent and is not: the book has
        /// already been given away by then.
        /// </para>
        ///
        /// <para>
        /// One definition, called by both the work list and the forecast, because they
        /// had one each and drifted: the queue checked a book as part of the list the
        /// grab order put first while the page filed it under `authors`, so Science
        /// Fiction and Fantasy showed 6 of its 18 books.
        /// </para>
        /// </summary>
        /// <summary>
        /// When each book is expected to be reached, given what is ahead of it and how
        /// fast the checker is actually going.
        ///
        /// <para>
        /// The service order is the real one: a book is taken when it is due, and among
        /// books due at the same moment the grab order decides. So the list is walked in
        /// that order against a clock that cannot run before a book's due time and cannot
        /// serve two books in the same instant. The result increases down the list, which
        /// is what makes an order legible - a column of "due now" repeated ninety times
        /// says nothing about what happens first.
        /// </para>
        ///
        /// <para>
        /// The rate is measured, not assumed: how many checks actually completed in the
        /// last hour. A fresh process has none, so it falls back to a rate that is slow
        /// rather than flattering - an ETA that proves pessimistic is a better failure
        /// than one that promises a book in a minute and delivers it in a day.
        /// </para>
        /// </summary>
        internal static List<UpcomingBook> WithEta(
            IEnumerable<UpcomingBook> books,
            IReadOnlyDictionary<string, int> order,
            DateTime now,
            double checksPerHour)
        {
            var rate = checksPerHour > 0 ? checksPerHour : FallbackChecksPerHour;
            var service = TimeSpan.FromHours(1) / rate;
            var clock = now;
            var projected = new List<UpcomingBook>();
            foreach (var book in books
                .OrderBy(book => book.DueAt < now ? now : book.DueAt)
                .ThenBy(book => Rank(book.SourceKey, order)))
            {
                var startsAt = book.DueAt > clock ? book.DueAt : clock;
                projected.Add(book with { EtaAt = startsAt });
                clock = startsAt + service;
            }

            return projected;
        }

        /// <summary>The rate assumed before an hour of checks has been measured.</summary>
        private const double FallbackChecksPerHour = 60;

        internal static List<AvailabilityCheckTarget> InGrabOrder(
            IEnumerable<AvailabilityCheckTarget> fromLibrary,
            IEnumerable<AvailabilityCheckTarget> followed,
            IReadOnlyDictionary<string, int> order,
            IReadOnlyDictionary<string, SuggestionRelease>? checks = null)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return
            [
                // A release already resolved goes first, because sending it takes seconds.
                // Then everything else found, which has still to be resolved, and last the
                // books that have only to be asked about.
                //
                // "Needs no check" is not the same thing and was tried first: it is true of
                // every recently checked book, including the 2,491 sitting on "No index has
                // this release yet", so they all sorted to the front and each one spent a
                // full resolve - fetching the post and asking the indexes - while the 218
                // books whose answer was already in hand stayed buried behind them. Ordering
                // by rank alone was worse again: they sat wherever their section fell,
                // behind 4,500 unchecked books, which at 231 checks an hour is most of a day.
                // Both lists are ranked together. They used to be concatenated, the
                // library's books first, with the configured order applied only within
                // what followed - so a section ranked first still waited behind every book
                // the library wanted. Measured 2026-11-23: the queue was working "From
                // your series" while 957 newly posted books sat untouched, behind seven
                // thousand. A list the operator put fourteenth should not outrank one they
                // put first; the ordering in the settings is the whole statement of what
                // matters to them.
                //
                // Sendability still leads, because a release already in hand costs seconds
                // to send and a check costs a request. Rank decides within each tier, and a
                // target with no source - everything the library itself wants - ranks last
                // there, which is where "series" and "authors" sit in the settings anyway.
                .. fromLibrary
                    .Concat(followed)
                    .OrderBy(SendsNow)
                    .ThenBy(target => Rank(target.SourceKey, order))
                    .ThenBy(Sendability)
                    .Where(target => seen.Add(target.Asin))
            ];

            // A release already resolved is sent in seconds and costs no request, so it
            // goes first whatever list it came from. Everything else is work of comparable
            // cost, and the operator's ordering decides which work.
            //
            // Sendability used to lead outright, which quietly cancelled that ordering:
            // being "found but not yet resolved" is true of 24,340 books here, so all of
            // them outranked the 697 newly posted ones that had never been checked, in a
            // queue serving about nineteen an hour. The first list in the settings was
            // fifty days behind the fourteenth. It now breaks ties within a rank instead
            // of deciding before the rank is read.
            int SendsNow(AvailabilityCheckTarget target) => Sendability(target) == 0 ? 0 : 1;

            // 0: resolved and sendable now. 1: found, still to resolve. 2: wants a check.
            int Sendability(AvailabilityCheckTarget target) =>
                checks is not null
                && checks.TryGetValue(target.Asin, out var check)
                && check is { Status: SuggestionReleaseStatus.Found, Preparation: ReleasePreparationState.Ready }
                    ? 0
                    : target.NeedsCheck ? 2 : 1;
        }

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
        /// The step by which a ranked list's recheck grows: the first list in the grab
        /// order waits this long, the second twice as long, and so on.
        /// </summary>
        internal static readonly TimeSpan RankedRecheckStep = TimeSpan.FromHours(12);

        /// <summary>
        /// How long before this book is asked about again.
        ///
        /// <para>
        /// The grab order used to decide only who went first among books that had already
        /// fallen due, which in practice decided nothing: every list shared one flat
        /// window, so the list ranked first sat at 136 hours alongside everything else and
        /// its turn came round no sooner. A list the operator put first is asked again
        /// soonest - that is what putting it first means.
        /// </para>
        ///
        /// <para>
        /// Only a book nothing held is paced this way. A found release is confirmed on its
        /// own schedule and an unknown answer is retried quickly whatever list it came
        /// from, because neither is a question of priority. Lists the grab order does not
        /// name - the library's own books, followed authors and series - keep the full
        /// window, and the ranked step never exceeds it.
        /// </para>
        /// </summary>
        internal static TimeSpan RecheckWindow(
            string? sourceKey,
            SuggestionReleaseStatus status,
            IReadOnlyDictionary<string, int> order,
            TimeSpan notFoundRecheck)
        {
            if (status == SuggestionReleaseStatus.Found)
            {
                return FoundRecheck;
            }

            if (status == SuggestionReleaseStatus.Unknown)
            {
                return UnknownRecheck;
            }

            var rank = Rank(sourceKey, order);
            if (rank == int.MaxValue)
            {
                return notFoundRecheck;
            }

            var earned = RankedRecheckStep * (rank + 1);
            return earned < notFoundRecheck ? earned : notFoundRecheck;
        }

        /// <summary>
        /// When this ASIN next falls due. The past - or the minimum - for one that is due
        /// already, which sorts it to the front of a forecast without a special case.
        /// </summary>
        internal static DateTime DueAtFor(
            string asin,
            string? sourceKey,
            IReadOnlyDictionary<string, SuggestionRelease> checks,
            IReadOnlyDictionary<string, int> order,
            TimeSpan notFoundRecheck)
        {
            if (!checks.TryGetValue(asin, out var check))
            {
                return DateTime.MinValue;
            }

            return check.CheckedAt + RecheckWindow(sourceKey, check.Status, order, notFoundRecheck);
        }

        internal static bool IsDue(
            string asin,
            string? sourceKey,
            IReadOnlyDictionary<string, SuggestionRelease> checks,
            DateTime now,
            IReadOnlyDictionary<string, int> order,
            TimeSpan notFoundRecheck)
        {
            if (!checks.TryGetValue(asin, out var check))
            {
                return true;
            }

            return now - check.CheckedAt > RecheckWindow(sourceKey, check.Status, order, notFoundRecheck);
        }

        /// <summary>
        /// Whether this book still has to be grabbed.
        ///
        /// <para>
        /// A found release that is still being offered has not been taken: a book that
        /// had been would be in the library, and the library's own are listed only while
        /// they are monitored and empty. So Found and still here means the second half of
        /// the job is outstanding - which is the state 1,941 books were in when grabbing
        /// was a separate timed run that never got through its list.
        /// </para>
        ///
        /// <para>
        /// It is deliberately not a reason to ask the indexers again. The verdict is
        /// fresh; what is missing is the grab, and re-checking first would spend six
        /// queries to learn what is already written down.
        /// </para>
        /// </summary>
        internal static bool NeedsGrab(
            string asin,
            IReadOnlyDictionary<string, SuggestionRelease> checks,
            bool mayUseMeteredIndex) =>
            checks.TryGetValue(asin, out var check)
            && check.Status == SuggestionReleaseStatus.Found
            && Obtainable(check, mayUseMeteredIndex);

        /// <summary>
        /// Whether anything could actually send this release.
        ///
        /// <para>
        /// Only <see cref="ReleasePreparationState.Unresolvable"/> means that: no index
        /// holds the post's search string, or the post never yielded one, so there is
        /// nothing to fetch without an NZB supplied by hand.
        /// </para>
        ///
        /// <para>
        /// <see cref="ReleasePreparationState.NeedsMeteredIndex"/> is emphatically not
        /// the same thing and was wrongly treated as it here. It is set when the resolver
        /// reports <c>NotAsked</c> - the free indexes had nothing and the metered one was
        /// not allowed to be asked - so the book is unasked, not unavailable. Talus is
        /// the case that proved it: marked NeedsMeteredIndex, and sitting on NZBKing all
        /// along with 447 of 447 parts and an M4B in it. Excluding these stranded exactly
        /// the books that one search would have settled.
        /// </para>
        /// </summary>
        private static bool Obtainable(SuggestionRelease check, bool mayUseMeteredIndex) =>
            check.Preparation switch
            {
                // Nothing holds the post's search string. No setting changes that.
                ReleasePreparationState.Unresolvable => false,

                // The metered index was never asked. Whether that is work the queue can
                // do is exactly the question the setting answers: with it on, asking is
                // the next step; with it off, the runner would take the book, re-resolve
                // it, be told "not asked" again and put it back - three thousand times a
                // pass. So it waits for the switch rather than for nothing.
                ReleasePreparationState.NeedsMeteredIndex => mayUseMeteredIndex,
                _ => true
            };
    }
}
