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
using Listenarr.Application.Audiobooks.Suggestions;
using Listenarr.Application.Search.AbookLink;
using Microsoft.Extensions.Logging;

namespace Listenarr.Application.Audiobooks.Covers
{
    /// <summary>What happened to one book.</summary>
    public enum AbookCoverOutcome
    {
        /// <summary>A post matched and its cover was stored on the book.</summary>
        Filled,

        /// <summary>A post matched; nothing was stored because only a preview was asked for.</summary>
        Found,

        /// <summary>The book already has a cover. Nothing was looked for.</summary>
        HasCover,

        /// <summary>No post on the forum is this book, or none of them shows a cover.</summary>
        NotFound,

        /// <summary>A post matched but its cover could not be fetched: the host has lost it, or refused.</summary>
        Unreachable,

        /// <summary>The book's cover changed while this ran, so what it found was not put over it.</summary>
        ChangedMeanwhile,

        /// <summary>The forum could not be asked.</summary>
        SearchFailed,
    }

    /// <param name="AudiobookId"></param>
    /// <param name="Title">The book as its record names it.</param>
    /// <param name="Outcome"></param>
    /// <param name="TopicId">The new forum's discussion the cover came from.</param>
    /// <param name="TopicTitle"></param>
    /// <param name="CoverUrl">The picture as the post links it.</param>
    /// <param name="ImageUrl">What the book's record now points at, when filled.</param>
    /// <param name="Reason">For anything not filled or found, why.</param>
    public sealed record AbookCoverResult(
        int AudiobookId,
        string? Title,
        AbookCoverOutcome Outcome,
        int? TopicId = null,
        string? TopicTitle = null,
        string? CoverUrl = null,
        string? ImageUrl = null,
        string? Reason = null);

    public interface IAbookCoverService
    {
        /// <summary>
        /// Looks on the forum for a cover for each book that has none, and with
        /// <paramref name="apply"/> stores it. A book that has a cover is never touched.
        /// </summary>
        /// <param name="audiobookIds">The books to look for; null means every book without a cover.</param>
        /// <param name="apply">False to report what would be stored without storing it.</param>
        /// <param name="limit">The most books to search for in one call.</param>
        /// <param name="cancellationToken"></param>
        Task<IReadOnlyList<AbookCoverResult>> FillAsync(
            IReadOnlyCollection<int>? audiobookIds,
            bool apply,
            int limit,
            CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Covers from abook.link for books no catalogue has a picture of.
    ///
    /// <para>
    /// The record's cover is filled, never replaced. A book counts as having one when its
    /// record points at an image or the cache holds one under its ASIN; either way it is
    /// skipped before anything is searched. The store itself is conditional on the field
    /// still being what was read (<see cref="IAudiobookRepository.TryUpdateImageUrlAsync"/>),
    /// so a cover set by hand or by a metadata refresh while this runs wins.
    /// </para>
    /// <para>
    /// A post is this book only by the rule the grabs use
    /// (<see cref="SuggestionReleaseMatch.AbookPostMatches"/>): the title and the author's
    /// surname both agree. A post's ASIN is trusted only when the book has one to compare
    /// with; a book without an ASIN is exactly the case this is for, and rejecting every
    /// post that names one would reject most of the forum.
    /// </para>
    /// </summary>
    public sealed class AbookCoverService(
        IAudiobookRepository audiobooks,
        IAbookForums forums,
        IImageCacheService images,
        ILogger<AbookCoverService> logger) : IAbookCoverService
    {
        public async Task<IReadOnlyList<AbookCoverResult>> FillAsync(
            IReadOnlyCollection<int>? audiobookIds,
            bool apply,
            int limit,
            CancellationToken cancellationToken = default)
        {
            var books = audiobookIds is { Count: > 0 }
                ? await audiobooks.GetByIdsWithFilesAsync(audiobookIds, cancellationToken)
                : await audiobooks.GetAllAsync();

            var results = new List<AbookCoverResult>();
            var searched = 0;
            var forum = forums.For(AbookSite.New);

            foreach (var book in books.OrderBy(book => book.Id))
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (await HasCoverAsync(book))
                {
                    if (audiobookIds is { Count: > 0 })
                    {
                        results.Add(new AbookCoverResult(book.Id, book.Title, AbookCoverOutcome.HasCover));
                    }

                    continue;
                }

                if (searched >= limit)
                {
                    break;
                }

                searched++;
                results.Add(await FillOneAsync(book, forum, apply, cancellationToken));
            }

            return results;
        }

        private async Task<bool> HasCoverAsync(Audiobook book) =>
            !string.IsNullOrWhiteSpace(book.ImageUrl)
            || (!string.IsNullOrWhiteSpace(book.Asin)
                && !string.IsNullOrWhiteSpace(await images.GetCachedImagePathAsync(book.Asin)));

        private async Task<AbookCoverResult> FillOneAsync(
            Audiobook book,
            IAbookForum forum,
            bool apply,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(book.Title) || book.Authors is not { Count: > 0 })
            {
                return new AbookCoverResult(
                    book.Id, book.Title, AbookCoverOutcome.NotFound, Reason: "The record has no title or no author to look for.");
            }

            var search = await forum.SearchAsync(
                SuggestionReleaseMatch.QueryFor(book.Title, book.Authors), 0, cancellationToken);
            if (!search.Succeeded)
            {
                return new AbookCoverResult(
                    book.Id, book.Title, AbookCoverOutcome.SearchFailed, Reason: search.Reason);
            }

            var match = search.Candidates.FirstOrDefault(candidate => IsThisBook(candidate, book));
            if (match is null)
            {
                return new AbookCoverResult(
                    book.Id,
                    book.Title,
                    AbookCoverOutcome.NotFound,
                    Reason: search.Candidates.Count == 0
                        ? "The forum has no post for it."
                        : $"None of the forum's {search.Candidates.Count} hit(s) is this book with a cover.");
            }

            var coverUrl = match.Post.CoverUrl!;
            if (!apply)
            {
                return new AbookCoverResult(
                    book.Id, book.Title, AbookCoverOutcome.Found, match.TopicId, match.TopicTitle, coverUrl);
            }

            // Keyed by the post, not the book: the cache answers an existing key with the
            // file it already holds, so a key derived from the title could hand back some
            // other book's picture of the same name.
            var key = $"img-abook-{match.TopicId}";
            string? stored = null;
            foreach (var source in AbookPostCover.Sources(coverUrl))
            {
                try
                {
                    stored = await images.MoveToLibraryStorageAsync(key, source);
                }
                catch (Exception ex) when (
                    ex is HttpRequestException
                    || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
                {
                    // A host that does not answer is this book's problem, not the run's.
                    logger.LogInformation(
                        "Cover for audiobook {AudiobookId} could not be fetched from {Url}: {Reason}",
                        book.Id,
                        source,
                        ex.Message);
                    stored = null;
                }

                if (!string.IsNullOrWhiteSpace(stored))
                {
                    break;
                }
            }

            if (string.IsNullOrWhiteSpace(stored))
            {
                return new AbookCoverResult(
                    book.Id,
                    book.Title,
                    AbookCoverOutcome.Unreachable,
                    match.TopicId,
                    match.TopicTitle,
                    coverUrl,
                    Reason: "The picture could not be fetched; its host may have lost it.");
            }

            var imageUrl = "/" + stored.TrimStart('/');
            if (!await audiobooks.TryUpdateImageUrlAsync(book.Id, book.ImageUrl, imageUrl, cancellationToken))
            {
                return new AbookCoverResult(
                    book.Id,
                    book.Title,
                    AbookCoverOutcome.ChangedMeanwhile,
                    match.TopicId,
                    match.TopicTitle,
                    coverUrl,
                    Reason: "The book's cover changed while this ran; it was left as it is.");
            }

            logger.LogInformation(
                "Cover for audiobook {AudiobookId} taken from abook.link discussion {TopicId}",
                book.Id,
                match.TopicId);

            return new AbookCoverResult(
                book.Id, book.Title, AbookCoverOutcome.Filled, match.TopicId, match.TopicTitle, coverUrl, imageUrl);
        }

        private static bool IsThisBook(AbookCandidate candidate, Audiobook book)
        {
            var post = candidate.Post;
            if (string.IsNullOrWhiteSpace(post.CoverUrl)
                || post.Outcome is AbookParseOutcome.NotARelease or AbookParseOutcome.ArchiveSpot)
            {
                return false;
            }

            // A title can be shared across a series: "Confessor" is Sword of Truth 11, and
            // a post whose own text says "Title: Confessor" was Sword of Truth 00, The First
            // Confessor. Where both say where in the series they stand, they must agree.
            if (PositionsDisagree(post.SeriesPosition, book.SeriesNumber))
            {
                return false;
            }

            return SuggestionReleaseMatch.AbookPostMatches(
                string.IsNullOrWhiteSpace(book.Asin) ? null : post.Asin,
                post.Title,
                post.Author,
                book.Asin,
                book.Title,
                book.Authors,
                post.SeriesName,
                post.SeriesPosition,
                book.SeriesNumber);
        }

        private static bool PositionsDisagree(string? postPosition, string? bookPosition) =>
            decimal.TryParse(postPosition, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var post)
            && decimal.TryParse(bookPosition, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var book)
            && post != book;
    }
}
