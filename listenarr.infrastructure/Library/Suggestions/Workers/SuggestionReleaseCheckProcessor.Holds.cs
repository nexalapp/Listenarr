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
using Listenarr.Application.Audiobooks.Discover;
using Listenarr.Application.Audiobooks.Suggestions;
using Listenarr.Application.Search.Guards;
using Listenarr.Domain.Audiobooks.Discover;
using Microsoft.Extensions.DependencyInjection;

namespace Listenarr.Infrastructure.Library.Suggestions.Workers
{
    /// <summary>
    /// Which found releases the queue should take now, and which it should leave alone.
    ///
    /// <para>
    /// Apart from the selectors because it answers a narrower question than they do -
    /// not "what counts" but "what is held, and by what" - and because together they
    /// were past the length ActiveProductionSourceFiles_RemainFocused allows.
    /// </para>
    /// </summary>
    public partial class SuggestionReleaseCheckProcessor
    {
        /// <summary>
        /// Which quotas are open, read once when the list is built.
        ///
        /// <para>
        /// The metered index is usable when the setting allows it and it is answering:
        /// during an outage the releases waiting on it are left out of the list, instead
        /// of being taken, turned away without a request and put back. Thanks are open
        /// when the allowance has room and the thanks being pressed are still fetching
        /// books.
        /// </para>
        /// </summary>
        private async Task<(bool MeteredUsable, bool ThanksOpen)> GatesAsync(
            IServiceProvider services,
            ApplicationSettings settings,
            DateTime now,
            CancellationToken cancellationToken)
        {
            var meteredUsable = settings.PrepareReleasesMayUseMeteredIndexes
                && settings.NzbKingEnabled
                && !services.GetRequiredService<NzbKingOutage>().IsResting(now);
            var thanks = await services.GetRequiredService<IAbookThankBudget>().CheckAsync(cancellationToken);
            return (meteredUsable, thanks.Allowed);
        }

        /// <summary>
        /// Whether this release has to wait for a thank that cannot be pressed now.
        ///
        /// <para>
        /// Asked again when the book is taken, because the list was built minutes ago
        /// and the allowance may have been spent since. Held here it costs two local
        /// reads; let through, it costs a request to the forum to be told the same.
        /// </para>
        /// </summary>
        private static async Task<bool> HeldForAThankAsync(
            IServiceProvider services,
            SuggestionRelease release,
            CancellationToken cancellationToken) =>
            NeedsAThank(release)
            && !(await services.GetRequiredService<IAbookThankBudget>().CheckAsync(cancellationToken)).Allowed;

        /// <summary>
        /// What the discovery tabs offer, each book with the list it belongs to, and
        /// when each forum post went up.
        /// </summary>
        private static async Task<(
            List<(SuggestedBook Book, string SourceKey)> Books,
            Dictionary<string, DateTime> PostedAt,
            Dictionary<string, string> ListedAt)>
            DiscoveredAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            var discover = services.GetRequiredService<IDiscoverService>();
            var discovered = new List<(SuggestedBook Book, string SourceKey)>();
            var postedAt = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

            // Where each book was listed. Kept beside the book and not read off it: once
            // the catalogue has been asked, the book's own link is the catalogue's page.
            var listedAt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in DiscoverSources.All)
            {
                // The section is kept, not flattened away: it is what ties a
                // discovered book to the followed list the grab order names.
                var kind = AutoGrabSources.KindOf(source);
                var feed = await discover.GetFeedAsync(source, cancellationToken);
                foreach (var section in feed.Sections)
                {
                    foreach (var entry in section.Books)
                    {
                        discovered.Add((entry.Book, $"{kind}:{section.SectionId}"));
                        // Only a post's address: a chart that lists the same book says
                        // where the chart is, and must not write over the post.
                        if (Listenarr.Application.Search.AbookLink.AbookTopicRef.FromUrl(entry.SourceUrl) is not null
                            && SuggestionKey.For(entry.Book) is { Length: > 0 } listed)
                        {
                            listedAt[listed] = entry.SourceUrl!;
                        }

                        if (entry.PostedAt is { } posted && SuggestionKey.For(entry.Book) is { Length: > 0 } key)
                        {
                            // The newest, where a book is listed twice: a repost is what
                            // makes it worth asking about again.
                            postedAt[key] = postedAt.TryGetValue(key, out var seen) && seen > posted ? seen : posted;
                        }
                    }
                }
            }

            return (discovered, postedAt, listedAt);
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
            bool mayUseMeteredIndex,
            DateTime now,
            bool thanksOpen = true,
            DateTime? postedAt = null) =>
            checks.TryGetValue(asin, out var check)
            && check.Status == SuggestionReleaseStatus.Found
            && Obtainable(check, mayUseMeteredIndex, now, thanksOpen, postedAt);

        /// <summary>
        /// How long a release that could not be resolved is left before it is offered
        /// again.
        ///
        /// <para>
        /// There was no wait at all. A release left unresolved for a reason that passes -
        /// no thank allowance, no token, an index not answering - went straight back into
        /// the next list, and the list is rebuilt thirty seconds after it drains. Measured
        /// 2026-12-01: 200,784 resolves in one day over 1,559 releases, 129 passes each,
        /// every pass reading the forum post and asking both free indexes before being
        /// turned away at the same budget as the pass before. For five days that was two
        /// requests a second at abook.link, NZBIndex and Binsearch for nothing.
        /// </para>
        ///
        /// <para>
        /// Six hours covers everything that passes by itself: the thank allowance and a
        /// token both return within the hour, and an index that is down for longer is
        /// not helped by being asked more often.
        /// </para>
        /// </summary>
        internal static readonly TimeSpan RetryUnresolvedAfter = TimeSpan.FromHours(6);

        /// <summary>
        /// The wait for a post that only just went up. An hour, because the likeliest
        /// reason nothing holds it is that the indexes have not crawled it yet, and that
        /// is over in hours rather than days.
        /// </summary>
        internal static readonly TimeSpan RetryFreshAfter = TimeSpan.FromHours(1);

        /// <summary>
        /// Whether anything could actually send this release, now.
        ///
        /// <para>
        /// Only <see cref="ReleasePreparationState.Unresolvable"/> is never: no index
        /// holds the post's search string, or the post never yielded one, so there is
        /// nothing to fetch without an NZB supplied by hand.
        /// </para>
        ///
        /// <para>
        /// <see cref="ReleasePreparationState.NeedsMeteredIndex"/> is emphatically not
        /// the same thing and was wrongly treated as it here. It is set when the free
        /// indexes had nothing and the metered one was not asked or did not answer - so
        /// the book is unasked, not unavailable. Talus is the case that proved it: marked
        /// NeedsMeteredIndex, and sitting on NZBKing all along with 447 of 447 parts and
        /// an M4B in it. Excluding these stranded exactly the books that one search would
        /// have settled.
        /// </para>
        ///
        /// <para>
        /// Everything else is a question of when. A blocked quota holds the book it
        /// blocks and nothing else: a release waiting on the metered index waits for
        /// that index to be usable, one that would need a thank waits for the thank
        /// allowance, and one that has just been tried waits out
        /// <see cref="RetryUnresolvedAfter"/>. None of them is offered meanwhile, so a
        /// runner is never spent finding out again what is already known.
        /// </para>
        /// </summary>
        private static bool Obtainable(
            SuggestionRelease check,
            bool mayUseMeteredIndex,
            DateTime now,
            bool thanksOpen,
            DateTime? postedAt) =>
            check.Preparation switch
            {
                // Nothing holds the post's search string. No setting changes that.
                ReleasePreparationState.Unresolvable => false,

                // Resolved: sending it costs seconds and, with one exception, no request
                // to anything that is rationed or resting. The exception is a release
                // the metered index resolved - its NZB is fetched from that index, so it
                // waits for the index like everything else that needs it.
                ReleasePreparationState.Ready => mayUseMeteredIndex || !ResolvedByTheMeteredIndex(check),

                // The metered index was never asked. Whether that is work the queue can
                // do is exactly the question the setting answers: with it on, asking is
                // the next step; with it off, the runner would take the book, re-resolve
                // it, be told "not asked" again and put it back - three thousand times a
                // pass. So it waits for the switch rather than for nothing.
                ReleasePreparationState.NeedsMeteredIndex =>
                    mayUseMeteredIndex && Rested(check, now, postedAt),

                _ => Rested(check, now, postedAt) && (thanksOpen || !NeedsAThank(check))
            };

        /// <summary>Whether long enough has passed since this release was last tried.</summary>
        private static bool Rested(SuggestionRelease check, DateTime now, DateTime? postedAt)
        {
            if (check.PreparedAt is not { } tried)
            {
                return true;
            }

            var wait = postedAt is { } posted && now - posted < ReleasePreparationService.FreshFor
                ? RetryFreshAfter
                : RetryUnresolvedAfter;
            return now - tried >= wait;
        }

        /// <summary>
        /// Whether resolving this release would mean pressing thank.
        ///
        /// <para>
        /// A forum post whose payload has never been read here. Once it has - whether or
        /// not the release then resolved - the fingerprint is written and the post stays
        /// readable, so a second attempt costs no thank. Nothing else on the record says
        /// so, and reading the post to find out is the request this exists to avoid.
        /// </para>
        /// </summary>
        /// <summary>
        /// Whether the release's NZB lives on the metered index, which makes sending it a
        /// request to that index.
        /// </summary>
        internal static bool ResolvedByTheMeteredIndex(SuggestionRelease check) =>
            string.Equals(check.ResolvedVia, NzbKingOutage.ResolverName, StringComparison.OrdinalIgnoreCase);

        internal static bool NeedsAThank(SuggestionRelease check) =>
            check.PayloadFingerprint is null
            && string.Equals(
                check.IndexerName, AutoGrabCandidate.AbookLinkIndexerName, StringComparison.OrdinalIgnoreCase);
    }
}
