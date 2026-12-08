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

using System.Text.Json;
using Listenarr.Application.Search.AbookLink;
using Microsoft.Extensions.Logging;

namespace Listenarr.Application.Audiobooks.Suggestions
{
    /// <summary>Checks suggested books for a release, and grabs a stored one.</summary>
    public interface ISuggestionReleaseService
    {
        /// <summary>Asks every enabled indexer for the book and stores what was found.</summary>
        Task<SuggestionRelease> CheckAsync(SuggestedBook book, CancellationToken cancellationToken = default);

        /// <summary>
        /// The same check for any book that carries an ASIN, suggested or already in the
        /// library. The question - does an indexer hold this book - is the same one, and
        /// the answer is stored against the ASIN either way.
        ///
        /// Given the library book the check is for, releases already blocked for it are
        /// passed over, so a book whose stored release turned out to be broken gets the
        /// next candidate rather than the same one again.
        /// </summary>
        Task<SuggestionRelease> CheckAsync(
            string asin,
            string title,
            IReadOnlyList<string> authors,
            CancellationToken cancellationToken = default,
            string? seriesNumber = null,
            int? runtimeMinutes = null,
            int? audiobookId = null,
            string? listedAt = null);

        /// <summary>
        /// Sends the release stored for the book's ASIN to a download client. Returns false,
        /// having done nothing, when no release was found for it.
        /// </summary>
        /// <remarks>
        /// <paramref name="automatic"/> says whether a timer chose this book or a person did.
        /// The backfill passes true; adding a book by hand leaves the default, because that
        /// failure is one the person is tracking.
        /// </remarks>
        /// <param name="audiobook"></param>
        /// <param name="cancellationToken"></param>
        /// <param name="automatic"></param>
        /// <param name="releaseKey">
        /// The key the check stored its answer under, where it is not the book's own ASIN -
        /// see SuggestionKey. A book abook.link carries that Audible has no entry for has
        /// no ASIN to look itself up by, and the release found for it would be unreachable.
        /// </param>
        Task<bool> GrabStoredAsync(
            Audiobook audiobook,
            CancellationToken cancellationToken = default,
            bool automatic = false,
            string? releaseKey = null);
    }

    public sealed partial class SuggestionReleaseService(
        ISearchService search,
        IIndexerRepository indexers,
        IQualityProfileService qualityProfiles,
        ISecretProtector secrets,
        ISuggestionReleaseRepository store,
        IDownloadService downloads,
        IAbookLinkBrowser abook,
        ILogger<SuggestionReleaseService> logger,
        IReleaseBlocklistRepository? releaseBlocklist = null,
        ICheckProgress? progress = null,
        IAbookForums? forums = null,
        IAbookReleaseGates? gates = null,
        IReleaseIndexAskRepository? indexAsks = null) : ISuggestionReleaseService
    {
        private const string AbookLinkImplementation = "AbookLink";

        /// <summary>
        /// How many of a check's matches are read in full. A search narrowed to the one
        /// book being asked about rarely answers with more than two or three posts of it,
        /// and a library of a thousand books is worth one request each, not sixteen.
        /// </summary>
        private const int MaxPostsReadPerCheck = 3;

        public Task<SuggestionRelease> CheckAsync(SuggestedBook book, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(book);
            if (string.IsNullOrWhiteSpace(book.Asin))
            {
                throw new ArgumentException("A suggested book is checked by its ASIN.", nameof(book));
            }

            return CheckAsync(
                book.Asin, book.Title, book.Authors, cancellationToken, book.SeriesNumber, book.Runtime);
        }

        public async Task<SuggestionRelease> CheckAsync(
            string asin,
            string title,
            IReadOnlyList<string> authors,
            CancellationToken cancellationToken = default,
            string? seriesNumber = null,
            int? runtimeMinutes = null,
            int? audiobookId = null,
            string? listedAt = null)
        {
            if (string.IsNullOrWhiteSpace(asin))
            {
                // Its key, which is its ASIN where it has one and something derived where
                // it does not - see SuggestionKey. Nothing below sends it to an indexer:
                // the query is built from the title and authors a few lines down. It names
                // the book so an answer can be stored against it and found again.
                throw new ArgumentException("A book is checked by its key.", nameof(asin));
            }

            var query = SuggestionReleaseMatch.QueryFor(title, authors);
            var enabled = await indexers.GetEnabledAsync(isAutomaticSearch: false, cancellationToken);
            var profile = await qualityProfiles.GetDefaultAsync();
            progress?.Step(asin, CheckSteps.Blocklist);

            // What this book has already tried and lost. Without it the check re-finds the
            // release that just failed and stores it again, which is how one unrepairable
            // release was grabbed nine times in two days.
            var blocked = audiobookId is int bookId && bookId > 0 && releaseBlocklist != null
                ? new ReleaseBlocklist(await releaseBlocklist.GetForAudiobookAsync(bookId, cancellationToken))
                : ReleaseBlocklist.Empty;

            // The own index before anybody: it is a file on this machine, so asking it
            // spends nothing - no request to a forum, no indexer's allowance - and a
            // release found there is fetched without a thank, which is the one quota a
            // grab can run out of. It is held to the same title-and-author rule as the
            // Newznab indexers. Then abook.link: a post that names the book's ASIN is the
            // most certain match there is, and when it answers the Newznab indexers'
            // allowances are not spent.
            var ordered = enabled
                .OrderBy(indexer => Listenarr.Application.Search.Usenet.UsenetIndexRow.Is(indexer) ? 0 : IsAbookLink(indexer) ? 1 : 2)
                .ThenBy(indexer => indexer.Priority)
                .ToList();

            // A book listed from a forum post has its release already: that post. It
            // is read, not searched for.
            var (listed, notUsed) = await FromThePostItWasListedAtAsync(
                asin, title, authors, seriesNumber, listedAt, enabled, blocked, profile, runtimeMinutes, cancellationToken);
            if (listed is not null)
            {
                progress?.Step(asin, CheckSteps.Saving, listed.IndexerName);
                return await SaveCheckedAsync(listed, [listed.IndexerName!], [listed.IndexerName!], query, cancellationToken);
            }

            var asked = new List<string>();
            var answered = new List<string>();
            progress?.Indexers(asin, 0, ordered.Count);
            foreach (var indexer in ordered)
            {
                cancellationToken.ThrowIfCancellationRequested();
                asked.Add(indexer.Name);
                progress?.Step(asin, CheckSteps.Searching, indexer.Name);
                progress?.Indexers(asin, asked.Count, ordered.Count);

                List<IndexerSearchResult> results;
                try
                {
                    results = await search.SearchIndexerResultsAsync(
                        indexer.Id.ToString(), query, null, AvailabilityRequest(query));
                }
                catch (Exception ex) when (ex is not OperationCanceledException && ex is not OutOfMemoryException && ex is not StackOverflowException)
                {
                    logger.LogWarning(ex, "Suggestion release check: {Indexer} failed for {Query}", indexer.Name, query);
                    continue;
                }

                // Only an indexer that answered can be evidence of absence.
                answered.Add(indexer.Name);

                var plausible = results
                    .Where(result => SuggestionReleaseMatch.CouldBeTheRecording(result.Size, runtimeMinutes))
                    .ToList();

                if (IsAbookLink(indexer))
                {
                    progress?.Step(asin, CheckSteps.Matching, indexer.Name);
                }

                var matching = IsAbookLink(indexer)
                    ? await ConfirmAbookMatchesAsync(
                        AbookShortlist(plausible, asin, title, authors, seriesNumber),
                        asin, title, authors, seriesNumber, runtimeMinutes, cancellationToken)
                    : [.. plausible.Where(result =>
                        SuggestionReleaseMatch.TitleAndAuthorMatch(
                            result.Title, title, authors, seriesNumber))];

                progress?.Step(asin, CheckSteps.Choosing, indexer.Name);
                var best = await BestAsync(matching, profile, blocked, runtimeMinutes);
                if (best != null)
                {
                    progress?.Step(asin, CheckSteps.Saving, indexer.Name);
                    return await SaveCheckedAsync(new SuggestionRelease
                    {
                        Asin = asin,
                        Status = SuggestionReleaseStatus.Found,
                        IndexerName = indexer.Name,
                        ReleaseTitle = best.Title,
                        SizeBytes = best.Size > 0 ? best.Size : null,
                        ProtectedResult = secrets.Protect(JsonSerializer.Serialize(best)),
                        Detail = !IsAbookLink(indexer)
                            ? "Title and author match."
                            : string.IsNullOrWhiteSpace(best.Asin) ? "The post's title and author match." : "The post names this ASIN.",
                        CheckedAt = DateTime.UtcNow
                    }, asked, answered, query, cancellationToken);
                }
            }

            // "Nobody has it" is a claim about the indexers' catalogs, so it may only be
            // made by an indexer that actually answered. When none did, the honest answer
            // is that nothing was learned - see SuggestionReleaseStatus.Unknown.
            var learnedNothing = asked.Count > 0 && answered.Count == 0;
            progress?.Step(asin, CheckSteps.Saving);
            return await SaveCheckedAsync(new SuggestionRelease
            {
                Asin = asin,
                Status = learnedNothing ? SuggestionReleaseStatus.Unknown : SuggestionReleaseStatus.NotFound,
                Detail = (asked.Count == 0
                    ? "No indexer is enabled."
                    : learnedNothing
                        ? $"No indexer could be reached: {string.Join(", ", asked)} all failed."
                        : $"No confident match from {string.Join(", ", answered)} for \"{query}\".")
                    + (notUsed is null ? string.Empty : ListedPostTried + notUsed),
                CheckedAt = DateTime.UtcNow
            }, asked, answered, query, cancellationToken);
        }

        /// <summary>
        /// What the check asks a source for: the posts, not what is inside them. abook.link
        /// reads this as permission to judge every hit from its topic title and open none,
        /// which turns a check from sixteen requests to its forum into one.
        /// </summary>
        private static SearchRequest AvailabilityRequest(string query) => new()
        {
            Query = query,
            IncludeEnrichment = false
        };

        /// <summary>
        /// The posts worth reading, best first. A post is a candidate on its parsed fields
        /// or, failing that, on its title line carrying the book's title and its author's
        /// surname - which is the looser rule, and is allowed here because a shortlist is
        /// not a verdict: every one of these is read and judged again before it counts.
        /// A post that already declares an ASIN is exempt: it has said which edition it
        /// is, and its title line cannot argue with that.
        ///
        /// It is needed because the title line is not always the "Author - Series NN -
        /// Title (Year)" the parser is built for. "SERRAted Edge 10 - Breaking Silence by
        /// Mercedes Lackey, Cody Martin" parses to an author of "SERRAted Edge 10", so the
        /// book is not recognised in any field - but both its title and its author are
        /// plainly there in the line. Such a post used to be rescued by being opened, back
        /// when the first fifteen hits always were.
        /// </summary>
        private static List<IndexerSearchResult> AbookShortlist(
            List<IndexerSearchResult> results,
            string asin,
            string title,
            IReadOnlyList<string> authors,
            string? seriesNumber)
        {
            bool ParsedFieldsMatch(IndexerSearchResult result) =>
                SuggestionReleaseMatch.AbookPostMatchesAllowingBranding(
                    result.Asin, result.Album, result.Artist, result.SeriesName,
                    result.SeriesPosition, asin, title, authors, seriesNumber);

            return
            [
                .. results.Where(ParsedFieldsMatch),
                .. results.Where(result => !ParsedFieldsMatch(result)
                    && string.IsNullOrWhiteSpace(result.Asin)
                    && SuggestionReleaseMatch.TitleAndAuthorMatch(result.Title, title, authors))
            ];
        }

        /// <summary>
        /// Reads the posts behind the shortlist and judges them again on what the post
        /// says. The titles can only narrow: an ASIN lives in the post, and a post that
        /// declares one is held to it, so a title that looks right is a candidate and
        /// nothing more until the post has been read. Reading the shortlist rather than
        /// the search means two or three topics opened per check instead of fifteen, and
        /// none at all for a book nothing on the forum is even titled after.
        ///
        /// A post that could not be read falls back to the fields the search itself gave,
        /// which is the same answer a hit past the old inspection limit always got.
        /// </summary>
        private async Task<List<IndexerSearchResult>> ConfirmAbookMatchesAsync(
            List<IndexerSearchResult> shortlist,
            string asin,
            string title,
            IReadOnlyList<string> authors,
            string? seriesNumber,
            int? runtimeMinutes,
            CancellationToken cancellationToken)
        {
            var confirmed = new List<IndexerSearchResult>();

            // A post nobody could read is judged on the fields the search gave, which is
            // the answer a hit past the old inspection limit always got. A hit that was
            // only shortlisted because its title line reads right does not survive that.
            void KeepIfAlreadyAMatch(IndexerSearchResult result)
            {
                if (SuggestionReleaseMatch.AbookPostMatchesAllowingBranding(
                    result.Asin, result.Album, result.Artist, result.SeriesName,
                    result.SeriesPosition, asin, title, authors, seriesNumber))
                {
                    confirmed.Add(result);
                }
            }

            foreach (var result in shortlist.Take(MaxPostsReadPerCheck))
            {
                // The post is read on the forum that numbered it: the same number on
                // the other one is a different book.
                if (AbookTopicRef.Parse(result.DownloadReference) is not { } reference
                    || (reference.Site == AbookSite.Old ? abook : forums?.For(reference.Site)) is not { } forum)
                {
                    KeepIfAlreadyAMatch(result);
                    continue;
                }

                var topicId = reference.Id;
                AbookBrowseResult topic;
                try
                {
                    topic = await forum.GetTopicAsync(topicId, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException && ex is not OutOfMemoryException && ex is not StackOverflowException)
                {
                    logger.LogWarning(ex, "Suggestion release check: could not read abook.link topic {TopicId}", topicId);
                    KeepIfAlreadyAMatch(result);
                    continue;
                }

                if (!topic.Succeeded || topic.Candidates.Count == 0)
                {
                    KeepIfAlreadyAMatch(result);
                    continue;
                }

                var post = topic.Candidates[0].Post;
                result.Size = post.SizeBytes ?? result.Size;
                result.Files = post.FileCount ?? result.Files;
                result.Format = post.Format ?? result.Format;
                result.Quality = post.Format ?? result.Quality;
                result.Narrator = post.Narrator ?? result.Narrator;
                result.Publisher = post.Publisher ?? result.Publisher;
                result.Asin = post.Asin ?? result.Asin;
                result.SeriesName = post.SeriesName ?? result.SeriesName;
                result.SeriesPosition = post.SeriesPosition ?? result.SeriesPosition;
                result.Album = post.Title ?? result.Album;
                result.Artist = post.Author ?? result.Artist;

                // The size is one of the things the post was read for, so a release too
                // small to be the recording is only visible now.
                if (SuggestionReleaseMatch.AbookPostMatchesAllowingBranding(
                        result.Asin, result.Album, result.Artist, result.SeriesName,
                        result.SeriesPosition, asin, title, authors, seriesNumber)
                    && SuggestionReleaseMatch.CouldBeTheRecording(result.Size, runtimeMinutes))
                {
                    confirmed.Add(result);
                }
            }

            return confirmed;
        }

        /// <summary>
        /// The match to keep: the highest scoring one the default quality profile does not
        /// reject, or with no profile the largest, which for a book is the complete one.
        /// </summary>
        private async Task<IndexerSearchResult?> BestAsync(
            List<IndexerSearchResult> matching,
            QualityProfile? profile,
            ReleaseBlocklist blocked,
            int? runtimeMinutes)
        {
            // A release this book already failed on is not a candidate, however it scores.
            var candidates = matching
                .Where(result => !blocked.IsBlocked(result.Title, result.Id, result.Size))
                .ToList();
            if (candidates.Count == 0)
            {
                return null;
            }

            if (profile == null)
            {
                // Without a profile this used to take the largest file, which selects for
                // padding and for par2-heavy sets rather than for the recording. The size
                // a runtime implies is a better guess, and when the runtime is unknown the
                // largest is as good a tie-break as any.
                return ClosestToExpected(candidates, runtimeMinutes);
            }

            IndexerSearchResult? best = null;
            var bestScore = int.MinValue;
            foreach (var result in candidates)
            {
                var score = await qualityProfiles.ScoreSearchResult(SearchResultConverters.ToSearchResult(result), profile);
                if (!score.IsRejected && score.TotalScore > bestScore)
                {
                    best = result;
                    bestScore = score.TotalScore;
                }
            }

            return best;
        }

        /// <summary>
        /// The release whose size sits closest to what the runtime implies, at the bit rate
        /// this library's books actually come in. A recording twice the expected size is
        /// usually padded, re-encoded or carrying a second edition; one far under it is
        /// abridged or incomplete.
        /// </summary>
        private static IndexerSearchResult ClosestToExpected(
            List<IndexerSearchResult> candidates,
            int? runtimeMinutes)
        {
            if (runtimeMinutes is not > 0)
            {
                return candidates.OrderByDescending(result => result.Size).First();
            }

            // 64 kbps, the rate most of this library is in, in bytes per minute.
            const double expectedBytesPerMinute = 64_000 / 8.0 * 60;
            var expected = runtimeMinutes.Value * expectedBytesPerMinute;
            return candidates
                .OrderBy(result => result.Size > 0 ? Math.Abs(result.Size - expected) : double.MaxValue)
                .First();
        }

        private static bool IsAbookLink(Indexer indexer) =>
            string.Equals(indexer.Implementation, AbookLinkImplementation, StringComparison.OrdinalIgnoreCase);
    }
}
