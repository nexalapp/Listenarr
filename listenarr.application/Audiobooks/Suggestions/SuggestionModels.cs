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
namespace Listenarr.Application.Audiobooks.Suggestions
{
    /// <summary>
    /// Everything the Suggested page shows, computed from what the database already holds.
    ///
    /// Nothing here reaches the network. The catalogs it reads were cached when someone
    /// opened an author or series page, when a book was added, or when a refresh was
    /// asked for; <see cref="Coverage"/> says how much of the library those cover so the
    /// page can be honest about what it has not looked at.
    /// </summary>
    public sealed record SuggestionSnapshot(
        IReadOnlyList<AuthorSuggestionGroup> Authors,
        IReadOnlyList<SeriesSuggestionGroup> Series,
        IReadOnlyList<RelatedAuthorSuggestion> RelatedAuthors,
        SuggestionCoverage Coverage,
        IReadOnlyList<IgnoredSuggestion> Ignored,
        SuggestionReleaseCoverage? Releases = null);

    /// <summary>A book the user said no to, listed so the decision can be undone.</summary>
    public sealed record IgnoredSuggestion(string Key, string Title, string? Author, DateTime DismissedAt);

    /// <summary>What the page sends to ignore a book: enough to build its key and label it.</summary>
    public sealed record IgnoreSuggestionRequest(string? Asin, string Title, IReadOnlyList<string>? Authors);

    /// <summary>Books an author in the library has that the library does not.</summary>
    public sealed record AuthorSuggestionGroup(
        string Author,
        string? AuthorAsin,
        string? ImageUrl,
        int LibraryCount,
        bool Monitored,
        IReadOnlyList<SuggestedBook> Missing);

    /// <summary>Books in a series the library has started that it is missing.</summary>
    public sealed record SeriesSuggestionGroup(
        string Series,
        string? SeriesAsin,
        int LibraryCount,
        bool Monitored,
        IReadOnlyList<SuggestedBook> Missing);

    /// <summary>An author Audible lists as similar to one or more the library holds.</summary>
    public sealed record RelatedAuthorSuggestion(
        string Name,
        string? Asin,
        IReadOnlyList<string> Because);

    /// <summary>
    /// A book to offer. Carries the same fields as a catalog entry so the page can hand
    /// it straight to the add flow the author and series pages already use.
    /// </summary>
    public sealed record SuggestedBook(
        string? Asin,
        string Title,
        string? Subtitle,
        IReadOnlyList<string> Authors,
        IReadOnlyList<string> Narrators,
        string? ImageUrl,
        int? Runtime,
        string? Language,
        string? Publisher,
        IReadOnlyList<string> Genres,
        string? Series,
        string? SeriesNumber,
        string? PublishedDate,
        string? Isbn,
        string? Link,
        string? MetadataSource,
        double? RatingOverall,
        int? RatingCount,
        double? RatingStory,
        string? Description,
        SuggestedRelease? Release = null);

    /// <summary>
    /// What the background check found for a suggested book. Null on the book means it
    /// has not been checked yet.
    /// </summary>
    /// <param name="Found">Whether an indexer holds a release that is this book.</param>
    /// <param name="Indexer">Where it was found.</param>
    /// <param name="Title">The release as that indexer lists it.</param>
    /// <param name="SizeBytes">The release's size, when the indexer says.</param>
    /// <param name="CheckedAt">When the indexers were last asked.</param>
    /// <param name="Fetchable">
    /// Whether anything could send it as things stand: false only when no index holds
    /// the post's search string at all.
    /// </param>
    /// <param name="Unasked">
    /// True when the free indexes had nothing and the metered one was not allowed to be
    /// asked, so nobody has actually looked.
    ///
    /// <para>
    /// Worth its own flag because it reads exactly like the other two states and is
    /// neither. Talus sat on a card saying a release existed, was marked as needing the
    /// metered index, and was on NZBKing the whole time with 447 of 447 parts - the book
    /// was never unavailable, it was never searched for.
    /// </para>
    /// </param>
    public sealed record SuggestedRelease(
        bool Found,
        string? Indexer,
        string? Title,
        long? SizeBytes,
        DateTime CheckedAt,
        bool Fetchable = true,
        bool Unasked = false);

    /// <summary>How far the background check has got through the suggested books.</summary>
    public sealed record SuggestionReleaseCoverage(int Total, int Checked, int Found);

    /// <summary>How much of the library the cached catalogs cover.</summary>
    public sealed record SuggestionCoverage(
        int AuthorsInLibrary,
        int AuthorsWithCatalog,
        int SeriesInLibrary,
        int SeriesWithCatalog);

    /// <summary>What a refresh is doing, for the page to show.</summary>
    public sealed record SuggestionRefreshStatus(
        bool Running,
        int Completed,
        int Total,
        string? Current,
        DateTime? StartedAt,
        DateTime? FinishedAt,
        int Failed);
}
