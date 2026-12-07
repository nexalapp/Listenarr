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
using Listenarr.Application.Audiobooks.Discover;
using Listenarr.Application.Audiobooks.Suggestions;
using Listenarr.Domain.Audiobooks.Discover;
using Microsoft.Extensions.Logging;

namespace Listenarr.Application.Audiobooks.AutoGrab
{
    /// <summary>
    /// Adds the books the Suggested page offers, in the order the lists are followed,
    /// and lets the add path send the release the background check already found.
    ///
    /// <para>
    /// Nothing here searches or resolves anything: a book is a candidate only when a
    /// check has already found a release for it, and adding it is the same call the Add
    /// button makes, which grabs that stored release as a post-commit step. So this is
    /// the Add button, run down a list, with a limit on how many it presses.
    /// </para>
    /// </summary>
    public interface IAutoGrabService
    {
        /// <summary>
        /// What a run would add right now, in order, capped. Nothing is added and no
        /// source is contacted.
        /// </summary>
        Task<AutoGrabPlan> PreviewAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Adds one suggested book and sends the release already found for it.
        ///
        /// <para>
        /// One book, not a list. This used to be a run that walked every candidate from
        /// end to end on a timer, which is a batch pretending to be a queue: measured on
        /// the live instance, a run twenty-seven minutes old had added two books and
        /// nothing could say which of the nineteen hundred behind them was next. The
        /// queue serves books now, one per runner, and this is what a runner does when
        /// the check it just made found something.
        /// </para>
        /// </summary>
        Task<AutoGrabOutcome> GrabAsync(
            AutoGrabCandidate candidate, CancellationToken cancellationToken = default);
    }

    public sealed partial class AutoGrabService(
        IConfigurationService configuration,
        ISuggestionService suggestions,
        IDiscoverService discover,
        ISuggestionReleaseRepository releases,
        IAudiobookRepository audiobooks,
        IAutoGrabBackfillService backfill,
        ILibraryAddService library,
        IAbookThankBudget thanks,
        TimeProvider timeProvider,
        ILogger<AutoGrabService> logger) : IAutoGrabService
    {
        public async Task<AutoGrabPlan> PreviewAsync(CancellationToken cancellationToken = default)
        {
            var settings = AutoGrabSettingsJson.Read(
                (await configuration.GetApplicationSettingsAsync()).AutoGrabSettingsJson);

            if (settings.Sources.All(source => !source.Enabled))
            {
                return new AutoGrabPlan(settings.Enabled, 0, [], [], "No list is ticked.");
            }

            var found = await releases.GetAllAsync(cancellationToken);
            var candidates = new List<AutoGrabCandidate>();
            var counts = new List<AutoGrabSourceCount>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var source in settings.Active)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (label, books) = await BooksForAsync(source, cancellationToken);

                var fromThisSource = 0;
                foreach (var book in books)
                {
                    // By key, so a book Audible has no entry for is still a candidate.
                    var key = SuggestionKey.For(book);
                    if (string.IsNullOrWhiteSpace(key) || !seen.Add(key))
                    {
                        continue;
                    }

                    if (!found.TryGetValue(key, out var release)
                        || release.Status != SuggestionReleaseStatus.Found)
                    {
                        continue;
                    }

                    fromThisSource++;
                    candidates.Add(new AutoGrabCandidate(
                        key,
                        book,
                        source.Kind,
                        label,
                        release.ReleaseTitle,
                        release.IndexerName,
                        release.SizeBytes));
                }

                counts.Add(new AutoGrabSourceCount(source.Kind, source.SectionId, label, fromThisSource));
            }

            return new AutoGrabPlan(
                settings.Enabled,
                candidates.Count,
                // Free first. A Newznab release costs nothing to grab, an abook.link post
                // costs a public thank and is rationed; leaving them in one queue put
                // eighty books that could all be done in a minute behind eight hundred
                // that cannot. The sort is stable, so the followed lists keep their order
                // within each lane.
                [.. candidates.OrderBy(candidate => candidate.NeedsThank ? 1 : 0)],
                counts,
                candidates.Count == 0 ? "Nothing to grab: every followed list is empty or already in the library." : null);
        }

        public async Task<AutoGrabOutcome> GrabAsync(
            AutoGrabCandidate candidate, CancellationToken cancellationToken = default)
        {
            // Ask before adding, not during the grab. A thank refused halfway through an
            // add leaves a book in the library that nothing will download, which is how a
            // backlog of eighty-two of them accumulated unnoticed.
            //
            // A book held back here is not a failure and is not retried in place: it
            // stays found and un-grabbed, so the queue offers it again once the allowance
            // has come round. Books that need nothing carry on being served meanwhile.
            // The switch, read fresh. The worker used to be what honoured it; with the
            // grab moved onto the queue's runners this is the only thing standing
            // between "off" and a library filling itself.
            var settings = AutoGrabSettingsJson.Read(
                (await configuration.GetApplicationSettingsAsync()).AutoGrabSettingsJson);
            if (!settings.Enabled)
            {
                return new AutoGrabOutcome(
                    candidate.Asin, candidate.Title, candidate.SourceLabel, false, false,
                    "Auto-grab is switched off.");
            }

            // Before anything is spent on it: a book the library already has a record
            // for, under an identifier the add would not recognise, is not added again.
            if (await FindLookAlikeAsync(MetadataFor(candidate), cancellationToken) is { } alike)
            {
                await SettleLookAlikeAsync(candidate, alike, cancellationToken);
                return new AutoGrabOutcome(
                    candidate.Asin, candidate.Title, candidate.SourceLabel, false, false, null);
            }

            if (candidate.NeedsThank)
            {
                var budget = await thanks.CheckAsync(cancellationToken);
                if (!budget.Allowed)
                {
                    logger.LogDebug(
                        "Holding '{Title}': {Reason}", candidate.Title, budget.Reason);
                    return new AutoGrabOutcome(
                        candidate.Asin, candidate.Title, candidate.SourceLabel, false, false, budget.Reason);
                }
            }

            var startedAt = timeProvider.GetUtcNow().UtcDateTime;

            try
            {
                // Monitored and AutoSearch both on: that pair is what makes the add path
                // send the release the check found, which is the whole point.
                var result = await library.AddToLibraryAsync(
                    new LibraryAddOperationRequest
                    {
                        Metadata = MetadataFor(candidate),
                        // What the check filed its answer under, which for a book with no
                        // ASIN is not anything the new library row can be looked up by.
                        ReleaseKey = candidate.Asin,
                        Monitored = true,
                        AutoSearch = true,
                        // Nobody asked for this book; a followed list offered it. Its
                        // failure answers for itself and then leaves the queue.
                        Automatic = true
                    },
                    cancellationToken);

                // Already in the library and already holding its audio is the end of
                // this release, not a quiet no-op. Left unrecorded it stays Ready and is
                // offered again on every pass: measured 2026-11-28, 5,158 of 7,777 Ready
                // releases were for books that already have files, and each one came back
                // round, re-read its metadata and said nothing - 624,675 of those reads in
                // a day. The runners were never idle; they were doing this.
                if (result.AlreadyExists && result.Audiobook is { } existing)
                {
                    await SettleAlreadyInLibraryAsync(candidate, existing, cancellationToken);
                }

                // Already in the library counts as nothing to do rather than a failure:
                // two lists offering one book is ordinary.
                if (result.Added)
                {
                    logger.LogInformation(
                        "Grabbed {Title} from {List} in {Seconds:F1}s (sent: {Sent})",
                        candidate.Title,
                        candidate.SourceLabel,
                        (timeProvider.GetUtcNow().UtcDateTime - startedAt).TotalSeconds,
                        result.DownloadSent);
                }

                return new AutoGrabOutcome(
                    candidate.Asin,
                    candidate.Title,
                    candidate.SourceLabel,
                    result.Added,
                    result.DownloadSent,
                    result.Added || result.AlreadyExists ? null : Reason(result));
            }
            catch (Exception ex) when (ex is not OperationCanceledException && ex is not OutOfMemoryException && ex is not StackOverflowException)
            {
                // One book that will not add is not a reason to stop the queue; the next
                // one is unrelated to it.
                logger.LogWarning(ex, "Could not grab {Title} ({Asin})", candidate.Title, candidate.Asin);
                return new AutoGrabOutcome(
                    candidate.Asin, candidate.Title, candidate.SourceLabel, false, false, ex.Message);
            }
        }


        /// <summary>What one followed list is offering, and what to call it on the page.</summary>
        private async Task<(string Label, IReadOnlyList<SuggestedBook> Books)> BooksForAsync(
            AutoGrabSource source,
            CancellationToken cancellationToken)
        {
            switch (source.Kind)
            {
                case AutoGrabSources.Authors:
                    {
                        var snapshot = await suggestions.GetAsync(cancellationToken);
                        return ("From your authors",
                            snapshot.Authors.SelectMany(group => group.Missing).ToList());
                    }

                case AutoGrabSources.Series:
                    {
                        var snapshot = await suggestions.GetAsync(cancellationToken);
                        return ("From your series",
                            snapshot.Series.SelectMany(group => group.Missing).ToList());
                    }

                case AutoGrabSources.Discover:
                case AutoGrabSources.AbookLink:
                    {
                        var feed = await discover.GetFeedAsync(
                            source.Kind == AutoGrabSources.Discover
                                ? DiscoverSources.AudibleCharts
                                : DiscoverSources.AbookLink,
                            cancellationToken);
                        var section = feed.Sections
                            .FirstOrDefault(candidate => candidate.SectionId == source.SectionId);
                        return (section?.SectionName ?? source.SectionId ?? source.Kind,
                            section?.Books.Select(entry => entry.Book).ToList() ?? []);
                    }

                default:
                    return (source.Kind, []);
            }
        }

        /// <summary>
        /// The record the add path wants. The same fields the Add button sends, because
        /// a book added by a run and the same book added by hand must not differ.
        /// </summary>
        private static AudibleBookMetadata MetadataFor(AutoGrabCandidate candidate)
        {
            var book = candidate.Book;
            return new AudibleBookMetadata
            {
                // The book's own ASIN, never the candidate's key: a derived key names the
                // suggestion for the queue's bookkeeping and must not be written into the
                // library as though Audible had issued it.
                Asin = book.Asin,
                Title = book.Title,
                Subtitle = book.Subtitle,
                Authors = [.. book.Authors ?? []],
                Narrators = [.. book.Narrators ?? []],
                Genres = [.. book.Genres ?? []],
                ImageUrl = book.ImageUrl,
                Runtime = book.Runtime,
                Language = book.Language,
                Publisher = book.Publisher,
                Series = book.Series,
                SeriesNumber = book.SeriesNumber,
                PublishedDate = book.PublishedDate,
                PublishYear = Year(book.PublishedDate),
                Isbn = book.Isbn is { Length: > 0 } isbn ? [isbn] : [],
                Description = book.Description,
                Source = book.MetadataSource ?? "Audible"
            };
        }

        private static string Reason(LibraryAddOperationResult result) =>
            result.ValidationMessage is { Length: > 0 } validation
                ? validation
                : result.Message is { Length: > 0 } message
                    ? message
                    : "The book could not be added.";

        /// <summary>The year out of a published date, which the catalogue writes as a full date.</summary>
        private static string? Year(string? publishedDate) =>
            publishedDate is { Length: >= 4 } date && int.TryParse(date[..4], out _) ? date[..4] : null;
        /// <summary>
        /// Takes a release out of the queue when the book it offers is already held.
        ///
        /// <para>
        /// Owned means the audio is actually there - a tracked file, or the legacy path
        /// for a row written before those were kept. A monitored book with no files is
        /// still waiting and is left alone; only a book that needs nothing is retired.
        /// </para>
        /// </summary>
        private async Task SettleAlreadyInLibraryAsync(
            AutoGrabCandidate candidate,
            Audiobook existing,
            CancellationToken cancellationToken)
        {
            var withFiles = await audiobooks.GetByIdAsync(existing.Id) ?? existing;
            var owned = withFiles.Files is { Count: > 0 }
                || !string.IsNullOrWhiteSpace(withFiles.FilePath);
            if (!owned)
            {
                // In the library and still empty. The add was the only thing that ever
                // sent a download, so a book that was already there got nothing: the
                // release stayed Ready and came round again on every pass. Measured
                // 2026-11-30, that was the queue - 2,279 of these, drained and rebuilt
                // every ninety seconds, each one finishing in milliseconds, which is why
                // four runners could only ever show one busy.
                await backfill.SendForAsync(
                    withFiles.Id, cancellationToken, releaseKey: candidate.Asin);
                return;
            }

            var release = await releases.GetAsync(candidate.Asin, cancellationToken);
            if (release is null || release.Preparation == ReleasePreparationState.Unresolvable)
            {
                return;
            }

            release.Preparation = ReleasePreparationState.Unresolvable;
            release.PreparationDetail =
                "The library already holds this book, so there is nothing to fetch.";
            await releases.SaveAsync(release, cancellationToken);

            logger.LogInformation(
                "Retiring the release for '{Title}': the library already holds it.",
                candidate.Title);
        }

    }
}
