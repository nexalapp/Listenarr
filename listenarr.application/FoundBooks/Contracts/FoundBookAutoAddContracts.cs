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
using Listenarr.Domain.FoundBooks;

namespace Listenarr.Application.FoundBooks.Contracts
{
    /// <summary>What the catalogue says a found book is, and how sure the match is.</summary>
    /// <param name="Metadata">The catalogue record the match points at.</param>
    /// <param name="HighConfidence">Whether this was certain enough to act on unattended.</param>
    /// <param name="Reason">Why this record, in words, for the page.</param>
    /// <param name="Source">
    /// Which catalogue answered, as the coordinator reports it.
    ///
    /// <para>
    /// Taken from the coordinator rather than from the record's own Source field, which
    /// is often unset: fifteen matched rows carried an ASIN and no source at all, and
    /// the page filled the gap by printing "Audible" regardless of who had answered.
    /// </para>
    /// </param>
    /// <param name="Region">Which regional catalogue it was found in; an edition one region sells is unknown to the others.</param>
    public sealed record FoundBookCatalogueMatch(
        AudibleBookMetadata Metadata,
        bool HighConfidence,
        string Reason,
        string? Source = null,
        string? Region = null);

    /// <summary>
    /// Finds the catalogue record for a found book without a person in the loop. High
    /// confidence means an ASIN carried in the files' own tags, or a title that agrees
    /// exactly with an author that agrees; anything looser is offered to a person, never
    /// added by itself.
    /// </summary>
    public interface IFoundBookCatalogueMatcher
    {
        Task<FoundBookCatalogueMatch?> MatchAsync(FoundBook row, CancellationToken cancellationToken = default);

        /// <summary>What the catalogue holds for one edition, or null when it did not answer.</summary>
        /// <param name="asin">The edition.</param>
        /// <param name="region">The regional catalogue the match came from; the configured one when null.</param>
        /// <param name="cancellationToken">Cancellation.</param>
        Task<AudibleBookMetadata?> FetchAsync(string asin, string? region = null, CancellationToken cancellationToken = default);
    }

    public sealed record FoundBookImportOutcome(bool Success, int ImportedCount, int TotalCount, string? Error);

    /// <summary>
    /// Moves a found book's audio into the library record it was matched to. Implemented
    /// by the host over the manual-import workflow; a host without one gets a
    /// null-object that reports the import as unavailable.
    /// </summary>
    public interface IFoundBookImporter
    {
        bool IsAvailable { get; }

        Task<FoundBookImportOutcome> ImportAsync(
            FoundBook row,
            int audiobookId,
            bool includeCompanions,
            CancellationToken cancellationToken = default);
    }

    public sealed record FoundBookAutoMatchSummary(int Considered, int Matched, int Listened, IReadOnlyList<string> Notes);

    /// <summary>
    /// Puts a catalogue match on every offered, complete, new row that has none: from
    /// the tags first, and when they are not enough, by listening to the spoken credits
    /// once. Runs after each scan, before the automatic add, so both a person and the
    /// add see the same answer.
    /// </summary>
    public interface IFoundBookAutoMatchService
    {
        Task<FoundBookAutoMatchSummary> RunAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// The same for one row, asked for by the listener once it has heard it: a row
        /// the tags could not place is matched from its spoken credits there and then,
        /// rather than at the next scan. Returns whether a match was written.
        /// </summary>
        Task<bool> IdentifyAsync(int id, CancellationToken cancellationToken = default);
    }

    public sealed record FoundBookAutoAddSummary(int Considered, int Added, int Skipped, IReadOnlyList<string> Notes);

    /// <summary>
    /// Adds every offered, complete, new book whose catalogue match is beyond doubt.
    /// Runs after each scan when the setting is on.
    /// </summary>
    public interface IFoundBookAutoAddService
    {
        Task<FoundBookAutoAddSummary> RunAsync(CancellationToken cancellationToken = default);
    }
}
