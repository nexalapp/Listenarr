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
using Listenarr.Application.Common;
using Listenarr.Application.FoundBooks.Contracts;
using Listenarr.Domain.Common;
using Listenarr.Domain.FoundBooks;
using Microsoft.Extensions.Logging;

namespace Listenarr.Application.FoundBooks.Services
{
    /// <summary>
    /// The automatic add. Every row the gate lets through - complete, not already held,
    /// and every required check agreeing with its match (<see cref="FoundBookAutoImportGate"/>)
    /// - is added as the edition it was checked against, moved through the same import a
    /// person's Add uses, and finished as auto-added. Everything else waits on the Found tab.
    /// </summary>
    public sealed class FoundBookAutoAddService(
        IFoundBookRepository repository,
        IConfigurationService configurationService,
        IFoundBookCatalogueMatcher matcher,
        IFoundBookImporter importer,
        IFoundBookImportRunner runner,
        IRootFolderRepository rootFolderRepository,
        ILogger<FoundBookAutoAddService> logger,
        IAudiobookRepository? audiobooks = null) : IFoundBookAutoAddService
    {

        public async Task<FoundBookAutoAddSummary> RunAsync(CancellationToken cancellationToken = default)
        {
            var notes = new List<string>();
            var settings = await configurationService.GetApplicationSettingsAsync();
            if (!settings.FoundBooksAutoAdd)
            {
                return new FoundBookAutoAddSummary(0, 0, 0, notes);
            }

            if (!importer.IsAvailable)
            {
                notes.Add("Automatic add is on but no importer is available in this host.");
                logger.LogWarning("{Note}", notes[^1]);
                return new FoundBookAutoAddSummary(0, 0, 0, notes);
            }

            var root = await rootFolderRepository.GetDefaultAsync()
                ?? (await rootFolderRepository.GetAllAsync()).FirstOrDefault();
            if (root == null)
            {
                notes.Add("Automatic add is on but no library root folder is configured.");
                logger.LogWarning("{Note}", notes[^1]);
                return new FoundBookAutoAddSummary(0, 0, 0, notes);
            }

            var rows = await repository.GetAllAsync(cancellationToken);
            var shared = FoundBookFolderSharing.SharedRows(rows);
            var required = FoundBookAutoImportGate.Required(settings.FoundBooksAutoAddChecks);
            var several = SeveralRecordings(rows);
            var candidates = rows
                .Where(r => FoundBookAutoImportGate.WhyNot(r, Outcomes(r), required, settings.FoundBooksAutoAddRule, several.Contains(r.Id)) == null)
                .ToList();

            var added = 0;
            var skipped = 0;
            foreach (var row in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (await TryAddAsync(row, root.Path, includeCompanions: !shared.Contains(row.Id), notes, cancellationToken))
                    {
                        added++;
                    }
                    else
                    {
                        skipped++;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException && WorkerExceptionClassifier.IsNonFatal(ex))
                {
                    skipped++;
                    notes.Add($"{Describe(row)}: {ex.Message}");
                    logger.LogError(ex, "Automatic add failed for found book {Id}", row.Id);
                }
            }

            return new FoundBookAutoAddSummary(candidates.Count, added, skipped, notes);
        }

        private async Task<bool> TryAddAsync(
            FoundBook row,
            string rootPath,
            bool includeCompanions,
            List<string> notes,
            CancellationToken cancellationToken)
        {
            // The edition the checks were made against, and no other. Asking the catalogue
            // afresh could answer with a different one, which nothing has checked.
            var asin = row.MatchAsin;
            if (string.IsNullOrWhiteSpace(asin) && row.MatchedAudiobookId is { } recordId && audiobooks != null)
            {
                asin = (await audiobooks.GetByIdSnapshotAsync(recordId, cancellationToken))?.Asin;
            }

            var metadata = string.IsNullOrWhiteSpace(asin) ? null : await matcher.FetchAsync(asin, row.MatchRegion, cancellationToken);
            if (metadata == null)
            {
                notes.Add($"{Describe(row)}: the matched edition could not be read from the catalogue — left for review.");
                logger.LogInformation("Found book {Id} not auto-added: {Reason}", row.Id, notes[^1]);
                return false;
            }

            var match = new FoundBookCatalogueMatch(metadata, true, $"every required check agrees with {asin}");
            var result = await runner.RunAsync(row, match.Metadata, new FoundBookImportOptions(
                RootPath: rootPath,
                Monitored: true,
                AllowDuplicateEdition: false,
                IncludeCompanions: includeCompanions,
                AutoAdded: true), cancellationToken);
            if (!result.Success)
            {
                notes.Add($"{Describe(row)}: {result.Error}");
                return false;
            }

            logger.LogInformation("Automatically added found book {Id} as audiobook {AudiobookId} ({Reason})", row.Id, result.AudiobookId, match.Reason);
            return true;
        }

        /// <summary>
        /// Rows that share their book with another row on offer: the same matched edition,
        /// or the same title by the same author. The Le Guin pack holds five readings of
        /// some titles, and importing whichever came first would choose for the operator.
        /// </summary>
        internal static HashSet<int> SeveralRecordings(IReadOnlyList<FoundBook> rows)
        {
            var offered = rows.Where(r => r.State is FoundBookState.Pending or FoundBookState.Blocked && r.LibraryStatus != FoundBookLibraryStatus.InLibrary).ToList();
            string? Book(FoundBook r)
            {
                var title = FoundBookLibraryMatcher.TitleKey(r.MatchTitle ?? r.DetectedTitle);
                var author = FileUtils.NormalizeComparisonValue((r.MatchAuthor ?? r.DetectedAuthor)?.Split(',')[0]);
                return title.Length == 0 ? null : $"{title}|{author}";
            }

            var shared = new HashSet<int>();
            foreach (var group in offered.Where(r => !string.IsNullOrWhiteSpace(r.MatchAsin)).GroupBy(r => r.MatchAsin!.ToUpperInvariant()).Where(g => g.Count() > 1))
            {
                shared.UnionWith(group.Select(r => r.Id));
            }

            foreach (var group in offered.Select(r => (Row: r, Book: Book(r))).Where(x => x.Book != null).GroupBy(x => x.Book!).Where(g => g.Count() > 1))
            {
                shared.UnionWith(group.Select(x => x.Row.Id));
            }

            return shared;
        }

        private static Dictionary<string, string> Outcomes(FoundBook row) =>
            FoundBookIdentityService.Checks(row.IdentityChecksJson)
                .GroupBy(check => check.Key, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First().Outcome, StringComparer.Ordinal);

        private static string Describe(FoundBook row) =>
            string.IsNullOrWhiteSpace(row.DetectedTitle) ? row.BookFolder : row.DetectedTitle;
    }
}
