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

using System.Collections.Concurrent;
using Listenarr.Application.FoundBooks.Contracts;
using Listenarr.Application.FoundBooks.Services;
using Listenarr.Domain.FoundBooks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.FoundBooks.Workers
{
    /// <summary>
    /// Re-matches found books that are the right book and the wrong recording - the
    /// recording credits another narrator, or runs off the edition's length - to the
    /// edition the files are (<see cref="IFoundBookEditionFinder"/>). One row a minute: a
    /// row costs a search and a few full catalogue lookups in each region.
    ///
    /// <para>
    /// Only rows the recording has confirmed as the book: one whose recording named some
    /// other book has the wrong book, not the wrong edition, and is the matcher's to put
    /// right. Not rows the library is waiting for: their record is an edition already, and
    /// moving the match would import them as a second book beside it. A row is asked about
    /// once for each match and narrator it has.
    /// </para>
    /// </summary>
    public sealed class FoundBookEditionBackgroundService(
        IServiceScopeFactory scopeFactory,
        IWorkerCycleRunner cycleRunner,
        ILogger<FoundBookEditionBackgroundService> logger) : BackgroundService
    {
        public const string WorkerName = "found-editions";

        private readonly ConcurrentDictionary<int, string> _asked = new();

        protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
            cycleRunner.RunPeriodicAsync(
                WorkerName,
                initialDelay: TimeSpan.FromMinutes(4),
                intervalProvider: () => TimeSpan.FromMinutes(1),
                runCycle: RunCycleAsync,
                cancellationToken: stoppingToken);

        internal static bool WrongRecording(FoundBook row)
        {
            if (row.State != FoundBookState.Pending
                || row.LibraryStatus != FoundBookLibraryStatus.New
                || string.IsNullOrWhiteSpace(row.MatchAsin)
                || string.Equals(row.IdentityStanding, FoundBookStandingNames.Of(FoundBookStanding.DifferentBook), StringComparison.Ordinal))
            {
                return false;
            }

            var checks = FoundBookIdentityService.Checks(row.IdentityChecksJson).ToDictionary(c => c.Key, c => c.Outcome, StringComparer.Ordinal);
            var bookConfirmed = checks.GetValueOrDefault(FoundBookCheckKeys.Heard) is "agrees" or "partly"
                || checks.GetValueOrDefault(FoundBookCheckKeys.Names) == "agrees";
            var recordingOff = checks.GetValueOrDefault(FoundBookCheckKeys.Narrator) == "disagrees"
                || checks.GetValueOrDefault(FoundBookCheckKeys.Length) is "disagrees" or "partly";
            return bookConfirmed && recordingOff;
        }

        private static string AskedBy(FoundBook row) => $"{row.MatchAsin}|{row.HeardNarrator}|{row.TotalDurationSeconds:F0}";

        internal async Task RunCycleAsync(CancellationToken cancellationToken)
        {
            using var scope = scopeFactory.CreateScope();
            var repository = scope.ServiceProvider.GetRequiredService<IFoundBookRepository>();
            var row = (await repository.GetAllAsync(cancellationToken))
                .Where(WrongRecording)
                .Where(r => !(_asked.TryGetValue(r.Id, out var by) && by == AskedBy(r)))
                .OrderBy(r => r.Id)
                .FirstOrDefault();
            if (row == null)
            {
                return;
            }

            _asked[row.Id] = AskedBy(row);
            try
            {
                var edition = await scope.ServiceProvider.GetRequiredService<IFoundBookEditionFinder>().FindAsync(row, cancellationToken);
                if (edition == null)
                {
                    return;
                }

                if (edition.OpenLibrary is { } listed)
                {
                    // The book stays the catalogue's - its ASIN is what the import looks up - and
                    // the recording becomes Open Library's: its narrator, no known length.
                    await scope.ServiceProvider.GetRequiredService<IFoundBookMatchService>().SetMatchAsync(row.Id, new FoundBookMatchChoice(
                        row.MatchAsin,
                        row.MatchTitle,
                        row.MatchAuthor,
                        "Open Library",
                        row.MatchImageUrl,
                        FoundBookAutoMatchService.SureConfidence,
                        0,
                        listed.Narrators,
                        row.MatchRegion,
                        FoundBookOpenLibraryEdition.Serialize(listed)), cancellationToken);
                    logger.LogInformation("Found book {Id} filed under the Open Library recording: {Reason}", row.Id, edition.Reason);
                    return;
                }

                var metadata = edition.Metadata!;
                await scope.ServiceProvider.GetRequiredService<IFoundBookMatchService>().SetMatchAsync(row.Id, new FoundBookMatchChoice(
                    metadata.Asin,
                    metadata.Title,
                    FoundBookIdentityService.JoinAuthors(metadata.Authors),
                    metadata.Source,
                    metadata.ImageUrl,
                    FoundBookAutoMatchService.SureConfidence,
                    metadata.Runtime is > 0 ? metadata.Runtime.Value * 60 : null,
                    metadata.Narrators,
                    edition.Region), cancellationToken);
                logger.LogInformation("Found book {Id} re-matched from {Old} to {New}: {Reason}", row.Id, row.MatchAsin, metadata.Asin, edition.Reason);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && WorkerExceptionClassifier.IsNonFatal(ex))
            {
                logger.LogWarning(ex, "Could not look for the edition of found book {Id}", row.Id);
            }
        }
    }
}
