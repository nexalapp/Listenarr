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

using Listenarr.Domain.Audiobooks.Audit;
using Listenarr.Domain.Common;

namespace Listenarr.Application.Audiobooks.Contracts.Repositories
{
    public sealed record AudiobookPathReferenceSnapshot(
        int AudiobookId,
        string? BasePath,
        string? FilePath);

    public interface IAudiobookRepository
    {
        Task<List<Audiobook>> GetAllAsync();

        /// <summary>
        /// Every narrator name the library already uses, once each. The spellings its own
        /// books carry are the dictionary a heard name is corrected against.
        /// </summary>
        Task<IReadOnlyList<string>> GetKnownNarratorsAsync(CancellationToken ct = default);
        Task<AudiobookPathReferenceSnapshot?> GetPathReferenceSnapshotAsync(
            int audiobookId,
            CancellationToken ct = default);
        Task<List<AudiobookPathReferenceSnapshot>> GetOtherPathReferenceSnapshotsAsync(
            int audiobookId,
            CancellationToken ct = default);
        Task<List<Audiobook>> GetLibraryAsync();
        Task<Dictionary<int, List<AudiobookSeriesMembership>>> GetAllSeriesMembershipsGroupedByAudiobookIdAsync(CancellationToken ct = default);

        /// <summary>
        /// How many digits each series needs to write its highest position, keyed by the
        /// series name folded for comparison.
        /// </summary>
        /// <remarks>
        /// The width has to come from the series rather than from the book being named,
        /// because a position only needs widening in the company of its siblings: a
        /// trilogy keeps 1, 2, 3 and only a series that actually reaches ten starts
        /// writing 01. Read from the membership rows and the books' own primary series
        /// together, since a book can carry one without the other.
        /// </remarks>
        Task<Dictionary<string, SeriesPositionStyle>> GetSeriesPositionStylesAsync(CancellationToken ct = default);
        Task<List<Audiobook>> GetByIdsWithFilesAsync(IEnumerable<int> ids, CancellationToken ct = default);
        Task<List<Audiobook>> GetMonitoredAudiobooksForSearchAsync(DateTime cutoff, CancellationToken ct = default);
        Task NormalizeJsonColumnsAsync(CancellationToken ct = default);
        Task<Audiobook?> GetByAsinAsync(string asin);
        Task<Audiobook?> GetByIsbnAsync(string isbn);

        /// <summary>
        /// Every audiobook carrying this identifier, not just the first.
        /// </summary>
        /// <remarks>
        /// An identifier is not unique in this library. Audible publishes several
        /// novellas under one collection ASIN, and two narrations of one book can be
        /// filed against the same product, so deciding whether an incoming book is
        /// already held means comparing against all of its namesakes rather than
        /// whichever one the database happened to return first.
        /// </remarks>
        Task<IReadOnlyList<Audiobook>> GetAllByAsinAsync(string asin);
        Task<IReadOnlyList<Audiobook>> GetAllByIsbnAsync(string isbn);

        /// <summary>
        /// Every audiobook whose title begins with these words, whatever follows them.
        /// For asking whether the library already has a book by something other than
        /// its identifier, without reading the whole library to find out.
        /// </summary>
        Task<IReadOnlyList<Audiobook>> GetByTitleStartAsync(string titleStart, CancellationToken ct = default);
        Task<Audiobook?> GetByIdAsync(int id);
        Task<Audiobook?> GetByIdSnapshotAsync(int id, CancellationToken ct = default);
        Task<Audiobook?> GetForUpdateSnapshotAsync(int id, CancellationToken ct = default);
        Task<Audiobook?> GetForScanAsync(int id, CancellationToken ct = default);
        Task<Audiobook?> GetForScanSnapshotAsync(int id, CancellationToken ct = default);
        Task<bool> TryUpdateBasePathAsync(
            int audiobookId,
            string expectedBasePath,
            string newBasePath,
            CancellationToken ct = default);
        Task<bool> TryUpdateImageUrlAsync(
            int audiobookId,
            string? expectedImageUrl,
            string? newImageUrl,
            CancellationToken ct = default) => Task.FromResult(false);
        /// <summary>
        /// The ids of books the shelf actually has audio for.
        ///
        /// <para>
        /// Owning a book and wanting one are different states, and until now nothing
        /// distinguished them here: a monitored record with no files read as held, so the
        /// book was hidden from the discovery tabs and dropped from the acquisition queue
        /// at once. Measured 2026-11-18: 107 books with a resolved, fetchable release were
        /// stranded that way, because adding the record was itself what made them "held".
        /// </para>
        /// </summary>
        Task<IReadOnlySet<int>> GetAudiobookIdsWithFilesAsync(CancellationToken ct = default);

        Task<string?> GetAuthorAsinByNameAsync(string name);
        /// <summary>
        /// The ASIN the catalogue cache holds for every author it has resolved, keyed by
        /// <see cref="Listenarr.Application.Audiobooks.Catalog.AuthorNameKey"/>.
        ///
        /// <para>
        /// Two columns and no cached catalog: an author's CatalogBooks runs to hundreds of
        /// books of JSON, and the library listing asks this once per request. The single-name
        /// form above reads every audiobook row to answer, which is why it is not used here.
        /// </para>
        /// </summary>
        Task<IReadOnlyDictionary<string, string>> GetAuthorAsinsByNameAsync(
            CancellationToken ct = default);
        Task<AuthorCacheEntry?> GetCachedAuthorByNameAsync(string name, string region);
        Task<AuthorCacheEntry?> GetCachedAuthorByAsinAsync(string asin, string region);
        Task<AuthorCacheEntry> UpsertCachedAuthorAsync(AuthorCacheEntry authorCacheEntry);
        Task<SeriesCacheEntry?> GetCachedSeriesByNameAsync(string name, string region);
        Task<SeriesCacheEntry?> GetCachedSeriesByAsinAsync(string asin, string region);
        Task<SeriesCacheEntry> UpsertCachedSeriesAsync(SeriesCacheEntry seriesCacheEntry);
        /// <summary>Every cached author catalog, for suggestions; read-only snapshots.</summary>
        Task<List<AuthorCacheEntry>> GetAllCachedAuthorsAsync(CancellationToken ct = default);
        /// <summary>Every cached series catalog, for suggestions; read-only snapshots.</summary>
        Task<List<SeriesCacheEntry>> GetAllCachedSeriesAsync(CancellationToken ct = default);
        Task<List<SuggestionDismissal>> GetSuggestionDismissalsAsync(CancellationToken ct = default);
        /// <summary>Records a dismissal; a repeat of the same key is a no-op.</summary>
        Task AddSuggestionDismissalAsync(SuggestionDismissal dismissal, CancellationToken ct = default);
        Task<bool> RemoveSuggestionDismissalAsync(string key, CancellationToken ct = default);
        Task<Audiobook> AddAsync(Audiobook audiobook);
        Task<bool> UpdateAsync(Audiobook audiobook);

        /// <summary>
        /// Record what the audio audit heard and decided. A dedicated write, as for the
        /// locks: the verdict is the only thing changing, and a whole-entity update
        /// would put every other column back on the wire for the sake of six.
        /// </summary>
        Task SetAudioAuditAsync(int audiobookId, AudioAuditRecord audit, CancellationToken ct = default);

        /// <summary>
        /// Record that someone has listened and vouched for the book as it stands, or
        /// withdraw that. Returns false when there is no such book, and when accepting a
        /// book that has never been audited or whose files are not measurable - there is
        /// nothing to pin the acceptance to.
        /// </summary>
        Task<bool> SetAudioAuditAcceptedAsync(int audiobookId, bool accepted, DateTime nowUtc, CancellationToken ct = default);

        /// <summary>Record what the audio-quality probe measured and decided. A dedicated write, like the audit's.</summary>
        Task SetAudioQualityAsync(int audiobookId, AudioQualityRecord quality, CancellationToken ct = default);

        /// <summary>
        /// Record whether a tag write or a rename would change anything, as the tag table
        /// last measured it. Writes only when something changed, so the index rebuild the
        /// scan hook runs on every import does not dirty a thousand rows.
        /// </summary>
        Task SetTagNamingHealthAsync(int audiobookId, TagNamingHealthRecord health, CancellationToken ct = default);

        /// <summary>
        /// Books with files but no audio-quality verdict under the current probe version:
        /// never probed, or probed before the probe last changed meaning. A book whose
        /// files changed is not found here — every file change arrives through a scan,
        /// and the scan hook re-probes it. Ordered by id so the sweep walks the library once.
        /// </summary>
        Task<List<int>> GetIdsNeedingAudioQualityProbeAsync(string currentVersionSuffix, int limit, CancellationToken ct = default);
        Task<bool> RewritePathReferencesAsync(
            int audiobookId,
            string? sourceBasePath,
            string targetBasePath,
            FileSystemPathSemantics sourceSemantics,
            FileSystemPathSemantics targetSemantics,
            CancellationToken ct = default,
            FileSystemCaseSensitivityMode targetCaseSensitivityMode = FileSystemCaseSensitivityMode.Auto);
        Task<bool> RewriteMovedPathReferencesAsync(
            int audiobookId,
            string? sourceBasePath,
            string targetBasePath,
            FileSystemPathSemantics sourceSemantics,
            FileSystemPathSemantics targetSemantics,
            IReadOnlyDictionary<string, string> targetPhysicalObjectIdentities,
            DateTime targetPhysicalIdentityObservedAtUtc,
            CancellationToken ct = default,
            FileSystemCaseSensitivityMode targetCaseSensitivityMode = FileSystemCaseSensitivityMode.Auto);
        Task<bool> DeleteByIdAsync(int id);
        Task SaveChangesAsync(CancellationToken ct = default);
        Task<bool> UpdateWithIdentifierReplaceAsync(Audiobook audiobook, List<AudiobookExternalIdentifier> newIdentifiers, CancellationToken ct = default);
    }

    /// <summary>The audit's outcome as it is stored on the book.</summary>
    public sealed record AudioAuditRecord(
        AudioAuditVerdict Verdict,
        string Reason,
        string? Heard,
        AudioCredits Credits,
        DateTime AuditedAtUtc,
        string? FileIdentity = null);

    /// <summary>The probe's outcome as it is stored on the book.</summary>
    public sealed record AudioQualityRecord(
        Listenarr.Domain.Audiobooks.Quality.AudioQuality Verdict,
        string Reason,
        string? MetricsJson,
        string? FileIdentity,
        DateTime ProbedAtUtc);

    /// <summary>The tag table's two health facts, as they are stored on the book.</summary>
    public sealed record TagNamingHealthRecord(
        bool? TagsClean,
        string? TagsReason,
        bool? NamingClean,
        string? NamingReason,
        DateTime CheckedAtUtc);
}
