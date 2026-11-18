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

namespace Listenarr.Application.Audiobooks.Contracts
{
    public interface ILibraryAddService
    {
        Task<LibraryAddOperationResult> AddToLibraryAsync(
            LibraryAddOperationRequest request,
            CancellationToken cancellationToken = default);
    }

    public sealed class LibraryAddOperationRequest
    {
        public AudibleBookMetadata Metadata { get; set; } = new();

        public bool Monitored { get; set; } = true;

        public int? QualityProfileId { get; set; }

        public bool AutoSearch { get; set; }

        /// <summary>
        /// Whether a timer added this book rather than a person.
        ///
        /// AutoGrabService adds from the lists this library follows with AutoSearch on, so
        /// the grab that follows is as automatic as the backfill's - but it reaches the
        /// client through the add path, which had no way to say so. That left every book a
        /// followed list brought in stamped as asked-for by hand, and its failure never
        /// left the queue: thirteen Kris Longknife rows arrived in one sweep that way.
        /// </summary>
        public bool Automatic { get; set; }

        /// <summary>
        /// The key a stored release for this book was filed under, when it is not the
        /// book's own ASIN. Set by the auto-grab path for a suggestion that carries no
        /// ASIN; null everywhere else, where the ASIN answers for it.
        /// </summary>
        public string? ReleaseKey { get; set; }

        public string? DestinationPath { get; set; }

        /// <summary>
        /// Adds the book even when the library already holds an edition that looks
        /// identical. One product identifier can legitimately describe more than one
        /// book - a collection ASIN covers every novella in it - and a record can be
        /// wrong about which book it holds. Neither case should be able to lock a real
        /// file out of the library permanently, so the caller may state that this is a
        /// distinct book and be believed.
        /// </summary>
        public bool AllowDuplicateEdition { get; set; }

        public SearchResult? SearchResult { get; set; }

        public string HistorySource { get; set; } = "AddNew";

        public string? HistoryMessage { get; set; }
    }

    public sealed class LibraryAddOperationResult
    {
        public bool Added { get; set; }

        public bool AlreadyExists { get; set; }

        public bool ValidationFailed { get; set; }

        public string Message { get; set; } = string.Empty;

        public string? ValidationMessage { get; set; }

        public string? ValidationCode { get; set; }

        public string? ValidationField { get; set; }

        public string? ResolvedDestination { get; set; }

        /// <summary>
        /// Whether a release was actually sent to the download client. Adding and
        /// downloading are two steps, and a caller that reports the first as though it
        /// were the second cannot see a book that was added and then never fetched.
        /// </summary>
        public bool DownloadSent { get; set; }

        public Audiobook? Audiobook { get; set; }
    }
}
