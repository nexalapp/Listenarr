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
using System.ComponentModel.DataAnnotations;

namespace Listenarr.Domain.FoundBooks
{
    /// <summary>
    /// Whether the files on disk are the whole book. Decided by
    /// <see cref="FoundBookCompletenessAnalyzer"/> from what the files say about
    /// themselves; nothing here consults a catalogue.
    /// </summary>
    public enum FoundBookCompleteness
    {
        /// <summary>Nothing in the files says how many parts there should be, and nothing says any are missing.</summary>
        Unknown,

        /// <summary>At least one positive signal (a numbered run that closes, a declared length that matches) and no negative one.</summary>
        Complete,

        /// <summary>A numbered run with a gap, or a declared length the files fall short of.</summary>
        Incomplete,

        /// <summary>ffprobe could not read at least one audio file.</summary>
        Corrupt,

        /// <summary>
        /// Far more audio than the declared length: the files are more than one book.
        /// A pack of a whole series imported against one record looks exactly like this,
        /// and it is the only verdict that says "too much" rather than "not enough".
        /// </summary>
        Overrun
    }

    /// <summary>Whether the library already holds what this looks like.</summary>
    public enum FoundBookLibraryStatus
    {
        /// <summary>No record matched by identifier or by title and author.</summary>
        New,

        /// <summary>A matching record has a file already.</summary>
        InLibrary,

        /// <summary>A matching record is monitored and has no file yet: this is what it is waiting for.</summary>
        Wanted
    }

    /// <summary>Why a <see cref="FoundBookState.Blocked"/> row is not offered.</summary>
    public enum FoundBookBlockedKind
    {
        None,

        /// <summary>The files changed since the last scan, or were written too recently.</summary>
        Settling,

        /// <summary>A download client is still writing into the folder.</summary>
        Downloading,

        /// <summary>
        /// A Listenarr download record still owns the files: the import pipeline has not
        /// finished with them, or they are a copy kept for seeding. Nothing here may
        /// move or delete them.
        /// </summary>
        OwnedByDownload
    }

    public enum FoundBookState
    {
        /// <summary>Offered on the Found tab and waiting for a decision.</summary>
        Pending,

        /// <summary>
        /// Seen but not offered: the files are still changing, or something else still
        /// owns them. <see cref="FoundBook.BlockedReason"/> says which.
        /// </summary>
        Blocked,

        /// <summary>The operator said no. Remembered by cluster key so it does not come back.</summary>
        Ignored,

        /// <summary>An import is in flight.</summary>
        Importing,

        /// <summary>Imported into the library; kept until the next scan confirms the files are gone.</summary>
        Imported,

        /// <summary>The files were deleted at the operator's request.</summary>
        Discarded
    }

    /// <summary>
    /// One book's worth of files found in a watch folder, waiting to be added, ignored
    /// or discarded.
    ///
    /// A row is identified by <see cref="ClusterKey"/>, which hashes the audio files'
    /// relative paths and nothing else, so a file still being written keeps its row
    /// across scans while <see cref="Signature"/> — which also covers size and mtime —
    /// is what says whether it has settled.
    /// </summary>
    public class FoundBook
    {
        [Key]
        public int Id { get; set; }

        [MaxLength(64)]
        public string ClusterKey { get; set; } = string.Empty;

        [MaxLength(64)]
        public string Signature { get; set; } = string.Empty;

        [MaxLength(2000)]
        public string WatchFolder { get; set; } = string.Empty;

        /// <summary>The deepest directory that holds every one of the cluster's files.</summary>
        [MaxLength(2000)]
        public string BookFolder { get; set; } = string.Empty;

        /// <summary>
        /// The files as a JSON array of <see cref="FoundBookFileEntry"/>, audio first in
        /// playback order, then companions. Probe results ride along so an unchanged
        /// file is not read again on the next scan.
        /// </summary>
        public string FilesJson { get; set; } = "[]";

        public int AudioFileCount { get; set; }
        public long TotalBytes { get; set; }
        public double TotalDurationSeconds { get; set; }

        [MaxLength(16)]
        public string? Format { get; set; }

        [MaxLength(500)]
        public string? DetectedTitle { get; set; }

        [MaxLength(500)]
        public string? DetectedAuthor { get; set; }

        [MaxLength(500)]
        public string? DetectedSeries { get; set; }

        [MaxLength(32)]
        public string? DetectedSeriesPosition { get; set; }

        [MaxLength(500)]
        public string? DetectedNarrator { get; set; }

        [MaxLength(16)]
        public string? DetectedYear { get; set; }

        [MaxLength(32)]
        public string? DetectedAsin { get; set; }

        public FoundBookCompleteness Completeness { get; set; } = FoundBookCompleteness.Unknown;

        [MaxLength(1000)]
        public string? CompletenessReason { get; set; }

        public FoundBookLibraryStatus LibraryStatus { get; set; } = FoundBookLibraryStatus.New;

        /// <summary>The library record that <see cref="LibraryStatus"/> refers to, when there is one.</summary>
        public int? MatchedAudiobookId { get; set; }

        public FoundBookState State { get; set; } = FoundBookState.Blocked;

        public FoundBookBlockedKind BlockedKind { get; set; } = FoundBookBlockedKind.None;

        [MaxLength(500)]
        public string? BlockedReason { get; set; }

        public DateTime FirstSeenAt { get; set; } = DateTime.UtcNow;
        public DateTime LastSeenAt { get; set; } = DateTime.UtcNow;

        /// <summary>When <see cref="Signature"/> last changed; the stability gate reads this.</summary>
        public DateTime SignatureChangedAt { get; set; } = DateTime.UtcNow;

        public DateTime? DecidedAt { get; set; }

        /// <summary>Imported by the automatic add rather than by a person.</summary>
        public bool AutoAdded { get; set; }

        /// <summary>
        /// The catalogue match chosen for this row — by a lookup, by a person, or by the
        /// automatic add — kept here so it survives a page refresh and a scan.
        /// </summary>
        [MaxLength(32)]
        public string? MatchAsin { get; set; }

        [MaxLength(500)]
        public string? MatchTitle { get; set; }

        [MaxLength(500)]
        public string? MatchAuthor { get; set; }

        [MaxLength(64)]
        public string? MatchSource { get; set; }

        [MaxLength(2000)]
        public string? MatchImageUrl { get; set; }

        /// <summary>How sure the match is, 0–1, as judged by whoever chose it.</summary>
        public double? MatchConfidence { get; set; }

        /// <summary>
        /// Which regional catalogue the match was found in, when not the configured one.
        /// An edition one region sells is unknown to the others - "Second Son" read by
        /// Kerry Shale resolves under "uk" and as nothing at all under "us" - so the
        /// import has to ask the catalogue the match came from.
        /// </summary>
        [MaxLength(8)]
        public string? MatchRegion { get; set; }

        /// <summary>
        /// What the matched edition says it runs to, kept so the files' length can be held
        /// against it without asking the catalogue again. Null is not yet asked; zero is
        /// asked and the catalogue gives none, so the question is not put on every scan.
        /// </summary>
        public int? MatchRuntimeSeconds { get; set; }

        /// <summary>Who the matched edition says reads it, "; " between names.</summary>
        [MaxLength(500)]
        public string? MatchNarrators { get; set; }

        /// <summary>
        /// The recording the match describes, when it came from somewhere other than the
        /// edition's own catalogue entry - an Open Library listing of the reading on disk,
        /// which the catalogue no longer sells. JSON: narrators, publisher, date, ISBN.
        /// The ASIN and title stay the catalogue's: they are what the import looks up.
        /// </summary>
        public string? MatchEditionJson { get; set; }

        /// <summary>
        /// How sure the match is once every check has been counted, 0–1; null without a
        /// match. Decided by <see cref="FoundBookIdentityJudge"/> and nowhere else.
        /// <see cref="MatchConfidence"/> is a different thing: how the match was arrived
        /// at, which the automatic match reads to know its own work.
        /// </summary>
        public double? IdentityConfidence { get; set; }

        /// <summary>The word for it, as <see cref="FoundBookStandingNames"/> spells it. Text, not an enum mapping, so a renamed member cannot orphan a row.</summary>
        [MaxLength(24)]
        public string? IdentityStanding { get; set; }

        /// <summary>The checks behind the confidence, as JSON: key, outcome, a sentence.</summary>
        public string? IdentityChecksJson { get; set; }

        /// <summary>What the narrator said in the opening credits, when someone asked to listen.</summary>
        [MaxLength(500)]
        public string? HeardTitle { get; set; }

        [MaxLength(500)]
        public string? HeardAuthor { get; set; }

        [MaxLength(500)]
        public string? HeardNarrator { get; set; }

        public string? HeardTranscript { get; set; }

        public DateTime? HeardAt { get; set; }

        /// <summary>
        /// What was listened to and with which ears: the lengths of the files heard, the
        /// model, the listening version. A row whose files or model have changed since is
        /// listened to again; one that has not is never asked twice.
        /// </summary>
        [MaxLength(200)]
        public string? HeardIdentity { get; set; }

        /// <summary>
        /// When the row entered <see cref="FoundBookState.Importing"/>. Null in every
        /// other state. A row importing for longer than any import takes, with no
        /// request queued, was stranded by a process that did not put it back.
        /// </summary>
        public DateTime? ImportStartedAt { get; set; }

        /// <summary>
        /// A person's Add, queued for the import worker: the request as JSON. The row
        /// is the queue — a restart finds the request here and runs it — so the import
        /// does not depend on the request that asked for it staying open. Null while
        /// the scanner's own add holds the row, and once the import is done.
        /// </summary>
        public string? ImportRequestJson { get; set; }

        /// <summary>Not before this time: a retry after a transient failure waits here.</summary>
        public DateTime? ImportNotBefore { get; set; }

        /// <summary>How many times the queued request has been run.</summary>
        public int ImportAttempts { get; set; }

        /// <summary>Why the last import of this row failed, shown on the row until the next one succeeds.</summary>
        [MaxLength(1000)]
        public string? LastImportError { get; set; }
    }

    /// <summary>One file of a found book, as stored in <see cref="FoundBook.FilesJson"/>.</summary>
    public sealed record FoundBookFileEntry(
        string Path,
        long Length,
        DateTime LastWriteUtc,
        bool IsAudio,
        FoundBookProbeSnapshot? Probe);

    /// <summary>
    /// What one probe of an audio file said, kept with the file so a scan only reads
    /// files it has not seen at this size and mtime before.
    /// </summary>
    public sealed record FoundBookProbeSnapshot(
        bool Succeeded,
        string? Error,
        double DurationSeconds,
        int ChapterCount,
        int? TrackNumber,
        int? TrackTotal,
        string? Title,
        string? Album,
        string? Artist,
        string? AlbumArtist,
        string? Narrator,
        string? Series,
        string? SeriesPosition,
        string? Year,
        string? Asin,
        double? DeclaredDurationSeconds);
}
