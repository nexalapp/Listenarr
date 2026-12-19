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
/** One series a book belongs to, as the Audible mapper returns it. */
export interface AudibleSeriesMembership {
  asin?: string
  name?: string
  region?: string
  position?: string
}

export interface BaseSearchResult {
  id: string
  title: string
  artist: string
  album: string
  category: string
  source: string
  sourceLink?: string
  publishedDate: string
  format: string
  score?: number
}

export interface OpenLibraryBook {
  key: string
  title: string
  // OpenLibrary sometimes returns `author_name` as an array, other times a single string
  author_name?: string[] | string
  author_key?: string[]
  first_publish_year?: number
  isbn?: string[]
  edition_key?: string[]
  cover_edition_key?: string
  publisher?: string[]
  cover_i?: number
  edition_count?: number
  language?: string[]
  subject?: string[]
  ebook_access?: 'public' | 'borrowable' | 'printdisabled' | 'no_ebook'
  has_fulltext?: boolean
  public_scan_b?: boolean
  seriesList?: string[]
}

export interface IndexerSearchResult extends BaseSearchResult {
  downloadReference?: string
  size: number
  seeders?: number
  leechers?: number
  magnetLink: string
  torrentUrl: string
  nzbUrl: string
  downloadType: string // "Torrent", "Usenet", or "DDL"
  quality?: string
  resultUrl?: string // Canonical indexer page for the result
}

export interface MetadataSearchResult extends BaseSearchResult {
  description?: string
  subtitle?: string
  publisher?: string
  language?: string
  runtime?: number
  narrator?: string
  imageUrl?: string
  asin?: string
  isbn?: string
  /**
   * Either a plain name or the structured memberships, depending on which mapper
   * answered: an indexer result carries the string an indexer declared, an Audible
   * one carries every series the book belongs to. Typed as a string alone, the
   * second rendered as "[object Object]" in the match modal's byline.
   *
   * Prefer `seriesList`, which both paths fill with display-ready text.
   */
  series?: string | AudibleSeriesMembership[]
  seriesNumber?: string
  seriesAsin?: string
  /** Display-ready, one entry per series: "The Scot Harvath Series #14". */
  seriesList?: string[]
  genres?: string[] // Genres from metadata sources (e.g., Audible)
  productUrl?: string // Direct link to Amazon/Audible product page
  isEnriched?: boolean
  metadataSource?: string // Which metadata API enriched this result
  // Audible-style fields (when backend returns Audible-shaped JSON)
  authors?: AudibleAuthor[]
  narrators?: AudibleNarrator[]
  lengthMinutes?: number
  link?: string
  releaseDate?: string
  publishDate?: string
}

// Legacy SearchResult interface - kept for backwards compatibility
// Combines both indexer and metadata properties
export interface SearchResult extends BaseSearchResult {
  downloadReference?: string
  // Indexer-specific properties
  thumbnailRetentionDays?: number
  size: number
  seeders?: number
  leechers?: number
  grabs?: number
  files?: number
  magnetLink: string
  torrentUrl: string
  nzbUrl: string
  downloadType: string // "Torrent", "Usenet", or "DDL"
  quality?: string
  resultUrl?: string // Canonical indexer page for the result

  // Metadata-specific properties
  description?: string
  subtitle?: string
  publisher?: string
  language?: string
  runtime?: number
  narrator?: string
  imageUrl?: string
  asin?: string
  isbn?: string
  series?: string
  seriesNumber?: string
  seriesAsin?: string
  seriesList?: string[]
  genres?: string[] // Genres from metadata sources (e.g., Audible)
  productUrl?: string // Direct link to Amazon/Audible product page
  isEnriched?: boolean
  metadataSource?: string // Which metadata API enriched this result
  // Audible-style fields
  authors?: AudibleAuthor[]
  narrators?: AudibleNarrator[]
  lengthMinutes?: number
  link?: string
  releaseDate?: string
  publishDate?: string
}

export interface Download {
  id: string
  title: string
  artist: string
  album: string
  originalUrl: string
  status:
    | 'Queued'
    | 'Downloading'
    | 'Paused'
    | 'Completed'
    | 'Failed'
    | 'Processing'
    | 'Ready'
    | 'Moved'
    | 'ImportPending'
    | 'ImportBlocked'
  progress: number
  totalSize: number
  downloadedSize: number
  downloadPath: string
  finalPath: string
  startedAt: string
  completedAt?: string
  errorMessage?: string
  /** Why it failed, classified: 'Health', 'Damaged', 'Password', 'Duplicate', … */
  failureReason?: DownloadFailureReason
  downloadClientId: string
  metadata: Record<string, unknown>
  // Optional link to an audiobook record when the download was queued for a specific audiobook
  audiobookId?: number
  // Why an import stopped, and what it tried, for a download in ImportBlocked
  importBlockReason?: string
  importBlockMessages?: string[]
  importAttempts?: number
}

/**
 * What went wrong with a download, as the backend classifies it. "Failed" on its own
 * tells nobody whether to wait, retry or go looking for another copy.
 */
export type DownloadFailureReason =
  | 'Unknown'
  | 'Health'
  | 'Damaged'
  | 'Password'
  | 'Duplicate'
  | 'DiskSpace'
  | 'PostProcessing'
  | 'MissingFiles'
  | 'ImportRefused'

export interface QueueItem {
  id: string
  title: string
  audiobookId?: number
  author?: string
  series?: string
  seriesNumber?: string
  quality: string
  language?: string
  status: string // downloading, paused, queued, completed, failed
  progress: number // 0-100
  size: number // in bytes
  downloaded: number // in bytes
  downloadSpeed: number // bytes per second
  eta?: number // seconds remaining
  indexer?: string
  /**
   * What is being done to the book, for the activity row: "Download",
   * "Convert to M4B", "Write tags", "Library move". Without it a row says which
   * book and how far along, but never which of those is happening.
   */
  actionLabel?: string
  /** The current phase or client behind {@link actionLabel}, e.g. "Encoding". */
  actionDetail?: string
  downloadClient: string
  downloadClientId: string
  downloadClientType: string
  addedAt: string
  errorMessage?: string
  /** Why it failed, classified: 'Health', 'Damaged', 'Password', 'Duplicate', … */
  failureReason?: DownloadFailureReason
  // Set when a blocked import can be retried from the activity row
  canRetryImport?: boolean
  isStaleSnapshot?: boolean
  snapshotState?: string
  snapshotFailureReason?: string
  snapshotAgeSeconds?: number
  snapshotRefreshedAt?: string
  canPause: boolean
  canRemove: boolean
  /** A job the operator may stop before it finishes. */
  canCancel?: boolean
  /** A finished job the operator may clear out of Activity. */
  canDismiss?: boolean
  seeders?: number
  leechers?: number
  ratio?: number
  remotePath?: string // Path as seen by download client
  localPath?: string // Path translated for Listenarr
}

export interface QueueClientStatus {
  clientId: string
  clientName: string
  clientType: string
  snapshotState: string
  isStaleSnapshot: boolean
  isUnavailable: boolean
  snapshotFailureReason?: string
  snapshotAgeSeconds?: number
  snapshotRefreshedAt?: string
  itemCount: number
}

export interface QueueSnapshot {
  items: QueueItem[]
  clients: QueueClientStatus[]
  generatedAt: string
  hasStaleData: boolean
  hasUnavailableClients: boolean
}

export type QueueUpdatePayload = QueueSnapshot | QueueItem[]

export interface ApiConfiguration {
  id: string
  name: string
  baseUrl: string
  apiKey: string
  type: 'torrent' | 'nzb' | 'metadata' | 'search' | 'other'
  isEnabled: boolean
  priority: number
  headers: Record<string, string>
  parameters: Record<string, string>
  rateLimitPerMinute?: string
  createdAt: string
  lastUsed?: string
}

export interface DownloadClientConfiguration {
  id: string
  name: string
  type: 'qbittorrent' | 'transmission' | 'sabnzbd' | 'nzbget'
  host: string
  port: number
  username: string
  password: string
  downloadPath: string
  useSSL: boolean
  isEnabled: boolean
  removeCompletedDownloads?: string // "none", "remove", "remove_and_delete"
  // Client-specific settings. Use `DownloadClientSettings` for typed access
  settings: DownloadClientSettings
  // Optional persisted last test result (true = success, false = failure)
  lastTestSuccessful?: boolean
}

export interface DownloadClientSettings {
  apiKey?: string
  urlBase?: string
  category?: string
  tags?: string
  recentPriority?: string
  olderPriority?: string
  removeCompleted?: boolean
  removeFailed?: boolean
  initialState?: string
  sequentialOrder?: boolean
  firstAndLastFirst?: boolean
  contentLayout?: string
  // Optional mapping to one or more remote path mapping IDs
  remotePathMappingIds?: number[]
  [key: string]: unknown
}

export interface RemotePathMapping {
  id: number
  downloadClientId: string
  name?: string
  remotePath: string
  localPath: string
  createdAt: string
  updatedAt: string
}

export interface RootFolder {
  id: number
  name: string
  path: string
  pathSyntax?: 'Windows' | 'Unix' | null
  isDefault: boolean
  createdAt?: string
  updatedAt?: string | null
  caseSensitivityMode?: 'Auto' | 'Sensitive' | 'Insensitive'
  resolvedCaseSensitivity?: 'Unknown' | 'Sensitive' | 'Insensitive'
  pathIdentityState?: 'Valid' | 'Conflict' | 'Unavailable'
  storageState?:
    | 'Healthy'
    | 'Limited'
    | 'Missing'
    | 'Changed'
    | 'Unavailable'
    | 'Unconfirmed'
    | 'Initializing'
    | 'InitializationFailed'
  storageReason?:
    | 'None'
    | 'PathMissing'
    | 'ForeignPathSyntax'
    | 'AccessDenied'
    | 'IdentityUnsupported'
    | 'IdentityMismatch'
    | 'IdentityUnstable'
    | 'FilesystemSemanticsUnavailable'
    | 'FilesystemSemanticsChanged'
    | 'MutationSemanticsUnproven'
    | 'ReadOnlyFilesystem'
    | 'MutationCapabilityUnavailable'
    | 'NoAuthorizedIdentity'
    | 'InvalidPath'
    | 'Initializing'
    | 'InitializationFailed'
    | 'Unknown'
  storageMessage?: string | null
  storageDetail?: string | null
  canConfirmCurrentFolder?: boolean
  canChangePath?: boolean
  canReadFilesystem?: boolean
  canScanFilesystem?: boolean
  canPublishNewFiles?: boolean
  canMutateFilesystem?: boolean
  hasLibraryMarker?: boolean
  confirmationToken?: string | null
  activeRelocation?: RootFolderPathChangeResult | null
}

export type RootFolderRelocationSkipReasonCode =
  | 'Unknown'
  | 'InvalidStoredPath'
  | 'SourceSemanticsUnavailable'
  | 'TargetPathInvalid'
  | 'TargetIdentityCollision'
  | 'TargetIdentityUnresolvedConflict'

export interface RootFolderRelocationSkippedItem {
  audiobookId: number
  reasonCode: RootFolderRelocationSkipReasonCode
}

export interface RootFolderMetadataRepairCollisionFile {
  audiobookFileId: number
  audiobookId: number
  relativePath: string
  canRemove: boolean
}

export interface RootFolderMetadataRepairCollisionGroup {
  targetRelativePath: string
  files: RootFolderMetadataRepairCollisionFile[]
}

export interface RootFolderMetadataRepairDetails {
  relocationId: string
  audiobookId: number
  audiobookTitle: string
  reasonCode: RootFolderRelocationSkipReasonCode
  collisionGroups: RootFolderMetadataRepairCollisionGroup[]
}

export interface RootFolderPathChangeResult {
  relocationId?: string | null
  rootFolderId: number | null
  currentPath: string
  targetPath: string
  status: 'Pending' | 'Running' | 'NeedsAttention' | 'Completed' | 'Failed'
  totalJobs: number
  completedJobs: number
  error?: string | null
  targetIdentityEnrollmentState: 'NotRequired' | 'Authorized' | 'Unavailable'
  skippedAudiobookIds?: number[] | null
  mode?: 'Relocate' | 'MetadataOnly'
  skippedItems?: RootFolderRelocationSkippedItem[] | null
  canAbandon?: boolean
}

export interface TranslatePathRequest {
  downloadClientId: string
  remotePath: string
}

export interface TranslatePathResponse {
  downloadClientId: string
  remotePath: string
  localPath: string
  translated: boolean
}

export type ConversionJobStatus =
  | 'Queued'
  | 'Running'
  | 'RetryScheduled'
  | 'Completed'
  | 'Failed'
  | 'Cancelled'
  | 'Superseded'

/** One MP3-to-M4B conversion, as the server reports it over SignalR and REST. */
export interface ConversionJobUpdate {
  jobId: string
  audiobookId: number
  status: ConversionJobStatus | string
  phase?: string
  progress?: number
  trigger?: string
  /** 'Convert' or 'Repair': same queue, different work and labels. */
  kind?: string
  sourceFileCount?: number
  /** Repair only: how many source files have finished enhancement. */
  completedSourceFiles?: number
  chapterCount?: number
  error?: string | null
  failureKind?: string | null
  canRetry?: boolean
  attemptCount?: number
  enqueuedAt?: string
  /** When the work began, as opposed to when it joined the queue. Drives the estimate. */
  startedAt?: string | null
  completedAt?: string | null
}

/** Why one book in a bulk conversion request was or was not queued. */
export type ConversionEnqueueOutcome =
  | 'Queued'
  | 'AlreadyQueued'
  | 'NothingToConvert'
  | 'EncoderUnavailable'
  | 'Disabled'
  | 'NotFound'

export interface BulkConversionResult {
  audiobookId: number
  outcome: ConversionEnqueueOutcome | string
  jobId?: string | null
  reason?: string | null
}

/**
 * What a bulk conversion request did, book by book.
 *
 * `queuedCount` is rarely the whole selection: books already in M4B and books already
 * queued are ordinary members of a selection, not errors, so the per-book results are
 * what the UI summarises.
 */
export interface BulkConversionResponse {
  requestedCount: number
  queuedCount: number
  results: BulkConversionResult[]
}

/** One tag-writing run, as the server reports it over SignalR and REST. */
export interface TagJobUpdate {
  jobId: string
  audiobookId: number
  status: ConversionJobStatus | string
  phase?: string
  progress?: number
  trigger?: string
  fileCount?: number
  tagsWritten?: number
  error?: string | null
  failureKind?: string | null
  canRetry?: boolean
  /**
   * The job removed a library file and is holding its only replacement. Retrying is
   * what puts it back, so this is not an ordinary failure and must not read like one.
   */
  holdingUnpublishedFile?: boolean
  /** `Tags` or `Chapters`: what the job writes. */
  kind?: string
  attemptCount?: number
  enqueuedAt?: string
  completedAt?: string | null
}

/** Whether a tag may be overwritten. Serialised by enum name. */
export type TagWriteMode = 'Never' | 'WhenEmpty' | 'Always'

/** What will happen to one tag, and why. Serialised by enum name. */
export type TagChangeAction =
  | 'Write'
  | 'Unchanged'
  | 'NotConfigured'
  | 'Deselected'
  | 'Preserved'
  | 'NoValue'

/** One tag Listenarr can write, with its current mapping. */
export interface TagDefinition {
  tag: string
  label: string
  description: string
  defaultPattern: string
  defaultMode: TagWriteMode
  isLongText: boolean
  pattern: string
  mode: TagWriteMode
}

/** One tag's before and after. */
export interface TagChangePreview {
  tag: string
  label: string
  current?: string | null
  proposed?: string | null
  action: TagChangeAction
  reason: string
  /** A blurb needs a textarea; an album name does not. */
  isLongText?: boolean
}

export interface TagPreviewFile {
  fileId: number
  name: string
  error?: string | null
  changes: TagChangePreview[]
}

/** What writing tags to one book would change, before anything is written. */
export interface TagPreview {
  audiobookId: number
  title?: string | null
  canWrite: boolean
  hasChanges: boolean
  reason?: string | null
  files: TagPreviewFile[]
}

/** One column of the library tag table: a catalog tag, as a heading. */
export interface LibraryTagColumn {
  tag: string
  label: string
  isLongText: boolean
}

/**
 * One audio file in the library tag table.
 *
 * `tags` is what the file really carries, read back off the disk. `expected` is what
 * Listenarr's mapping would put there, and `mismatched` names the tags where a write
 * would actually change something — which is the difference between "these disagree"
 * and "this file is wrong".
 *
 * `writable` is false for MP3 files. They are listed anyway: which books still carry
 * ID3, and so still have no description a player will read, is one of the things the
 * table is for.
 *
 * `lockedTags` names the tags no write may touch on this file. `expectedPath` is where
 * organizing would put it — null when organizing could not answer, which the table has
 * to show as unknown rather than as agreement.
 */
/**
 * What a file's chapter marks are worth, as the server judged them. `unknown` is an MP3
 * or a file not yet re-read since chapters were recorded; the rest are verdicts.
 */
export type ChapterHealth =
  | 'unknown'
  | 'healthy'
  | 'corrupt'
  | 'oversegmented'
  | 'generic-titles'
  | 'none'

export interface LibraryTagRow {
  audiobookId: number
  fileId: number
  bookTitle: string
  fileName: string
  path?: string | null
  extension: string
  writable: boolean
  tags: Record<string, string>
  expected: Record<string, string>
  mismatched: string[]
  error?: string | null
  lockedTags: string[]
  /** The folder holding the file, with its library root trimmed off. */
  displayPath?: string | null
  expectedPath?: string | null
  pathMismatched: boolean
  /** Whether organizing may move or rename this file. Pins its book's folder too. */
  pathLocked: boolean
  expectedFileName?: string | null
  fileNameMismatched: boolean
  chapterHealth: ChapterHealth
  /** Why the verdict, in a sentence. */
  chapterReason?: string | null
  chapterCount: number
  chapterRepairable?: boolean
  chapterPlanPending?: boolean
  /** The book's audio-audit verdict, repeated on each of its rows; null until audited. */
  audioAudit?: AudioAuditVerdict | null
  audioAuditReason?: string | null
  /** Someone listened and overruled the verdict for these files. */
  audioAuditAccepted?: boolean
  audioAuditHeardNarrator?: string | null
  /** The book is worth a generative audio repair (the probe's verdict, at the offer threshold). */
  audioRepairRecommended?: boolean
}

/** One chapter as a repair would write it. */
export interface ChapterRepairChapter {
  title: string | null
  startSeconds: number
  endSeconds: number
  /** What the narrator said at this mark, when the plan came from listening. Segments are newline-separated. */
  heard?: string | null
}

/** One file in a chapter-repair preview: the list a repair would write, or why there is none. */
export interface ChapterRepairFile {
  fileId: number
  name: string
  chapterHealth: ChapterHealth
  chapterReason?: string | null
  repairable: boolean
  rejection?: string | null
  /** The fix has not been worked out yet; a planning job has been queued for it. */
  planPending?: boolean
  /** `Played`, `Audnexus`, `RecoveredAtom` or `Announcements`. */
  source?: string | null
  /** The list is missing its opening chapters and one was synthesised. */
  partial: boolean
  note?: string | null
  chapters?: ChapterRepairChapter[] | null
}

/** One chapter as a file carries it. */
export interface BookChapter {
  title: string | null
  startSeconds: number
  endSeconds: number
  /** The title is a ripping tool's — "Chapter 001 - 00:06:20" — not the author's. */
  placeholder: boolean
}

/** One file's chapters, verdict, and what its atoms say. */
export interface BookChapterFile {
  fileId: number
  name: string
  chapterHealth: ChapterHealth
  chapterReason?: string | null
  /** A repair likely has a source to fix this file from; the proposal is definitive. */
  chapterRepairable?: boolean
  /** The fix is being worked out in the background; reload when the Plan job completes. */
  planPending?: boolean
  /** The fix worked out for this file, once it has been. */
  proposal?: {
    repairable: boolean
    rejection?: string | null
    source?: string | null
    partial: boolean
    note?: string | null
    chapters?: ChapterRepairChapter[] | null
  } | null
  error?: string | null
  durationSeconds: number
  /** `ok`, `broken` or `missing`; null when the container was not inspected. */
  neroAtom?: 'ok' | 'broken' | 'missing' | null
  neroAtomError?: string | null
  chapterTrack?: boolean | null
  chapters: BookChapter[]
}

export interface BookChapters {
  audiobookId: number
  files: BookChapterFile[]
}

export interface ChapterRepairPreview {
  audiobookId: number
  repairable: boolean
  files: ChapterRepairFile[]
}

/** One whisper model as the settings page shows it. */
export interface TranscriptionModelStatus {
  model: string
  state: 'missing' | 'downloading' | 'ready' | 'failed'
  /** Bytes on disk when ready; bytes so far when downloading. */
  sizeBytes: number | null
  error?: string | null
}

/** The whole library's tags, with the columns to show them under. */
export interface LibraryTagTable {
  generatedAt: string
  /** Files probed on this call rather than answered from the cache. */
  filesRead: number
  columns: LibraryTagColumn[]
  rows: LibraryTagRow[]
}

/** What goes into one tag and whether it may be overwritten. */
export interface TagMapping {
  tag: string
  pattern: string
  mode: TagWriteMode
}

export interface ApplicationSettings {
  version: number
  outputPath: string
  /**
   * The books page's saved custom filters, as the JSON array the filter editor defines.
   * Server-side so a filter built on one machine is there on the next one; localStorage
   * is per-browser, which is why a laptop and a desktop showed different filters.
   */
  libraryCustomFiltersJson?: string
  /** JSON array of Audible language names the library is read in; empty = the default language. */
  libraryLanguagesJson?: string
  /** JSON array of words dropped from the end of a series name in paths and tags ("Series", "Trilogy", …). */
  seriesNameDropWordsJson?: string
  /** JSON array of series names written in full even when they end in a drop word. */
  seriesNamesKeptWholeJson?: string
  authorAliasesJson?: string
  maxNarratorsInNames?: number
  fileSeriesUnderFirstAuthor?: boolean
  seriesAuthorOverridesJson?: string
  folderNamingPattern: string
  fileNamingPattern: string
  multiFileNamingPattern: string
  enableMetadataProcessing: boolean
  enableCoverArtDownload: boolean
  audnexusApiUrl: string
  maxConcurrentDownloads: number
  unmatchedScanConcurrency?: number
  pollingIntervalSeconds?: number
  // How many seconds a download must be observed as complete by the client before finalization begins
  downloadCompletionStabilitySeconds?: number
  // Retry/backoff settings used by the server when a finalized download's source file is not yet present
  missingSourceRetryInitialDelaySeconds?: number
  missingSourceMaxRetries?: number
  enableNotifications: boolean
  allowedFileExtensions: string[]
  importBlacklistExtensions?: string[]
  // Action to perform for completed downloads.
  completedFileAction?: 'none' | 'move' | 'copy' | 'hardlink/copy'
  // Show completed external downloads (torrents/NZBs) in the Activity view
  showCompletedExternalDownloads?: boolean
  // Convert imported MP3 audiobooks into a single chaptered M4B
  convertMp3ToM4b?: boolean
  // Judge a completed download against the book's runtime before importing it, and
  // refuse the batch when the files are unreadable, short, or far longer than the book
  gateImportOnCompleteness?: boolean
  // What happens to the source MP3s once a conversion has been verified.
  // Serialised by enum name, so these are the exact values the API emits.
  conversionSourceDisposition?: 'Archive' | 'Keep' | 'Delete'
  // Where archived source MP3s are moved to
  conversionArchivePath?: string
  // Write the library's metadata into a book's M4B files once it lands
  writeMetadataTags?: boolean
  /** Plex's address as the server reaches it. Empty means no media server is told anything. */
  plexServerUrl?: string
  /** X-Plex-Token. Comes back as REDACTED to callers that may not see secrets. */
  plexToken?: string
  /** Whether a chapter repair may listen to the audio (whisper). */
  transcriptionEnabled?: boolean
  /** Which whisper model: `tiny.en`, `base.en` or `small.en`. */
  transcriptionModel?: string
  /** Whether every newly scanned book is listened to and judged against its record. */
  audioAuditOnImport?: boolean
  /** Probe what each recording sounds like (hiss, muffle, codec damage); feeds the health score. */
  audioQualityProbeEnabled?: boolean
  /** How many dB darker than natural before the generative repair is suggested. */
  generativeOfferThresholdDb?: number
  /** Whether audio repair exists on this install; enabling it downloads the model (~4 GB, once). */
  repairEnabled?: boolean
  /** What happens to the originals once a repair is verified and published. */
  repairSourceDisposition?: 'Archive' | 'Keep' | 'Delete'
  /** Splice the original back where the model deleted a loud passage (what it does to music). */
  repairMusicProtectionEnabled?: boolean
  /** Apply an imported book's chapter fix as soon as it is worked out. */
  autoRepairChapters?: boolean
  /** Queue an audio repair for an imported book the probe recommends one for. */
  autoRepairAudio?: boolean
  foundBooksWatchFolders?: string[]
  foundBooksScanIntervalMinutes?: number
  foundBooksAutoAdd?: boolean
  /** Which checks must agree before a found book is imported without asking; comma-separated. */
  foundBooksAutoAddChecks?: string
  /** `checks` (every named check agrees) or `length-plus-two`. */
  foundBooksAutoAddRule?: string
  suggestionsBackgroundFetchIntervalMinutes?: number
  /** Do everything a download needs except the sending, when a release is found. */
  prepareReleasesEnabled?: boolean
  /** Whether that automatic preparation may spend an NZBKing token. */
  prepareReleasesMayUseMeteredIndexes?: boolean
  /** False stops every request to NZBKing: searches, key keep-alives and NZB fetches. */
  nzbKingEnabled?: boolean
  historyRetentionDays?: number
  // Embed the book's cover into a file that carries none
  embedCoverArtInTags?: boolean
  // What goes into each tag and whether it may be overwritten. Absent means the
  // shipped defaults, which mirror the library's own bracket convention.
  tagMappings?: TagMapping[]
  // Failed download handling
  failedDownloadHandlingEnabled?: boolean
  failedDownloadAutoSearch?: boolean
  // Optional admin credentials used when saving settings to create/update an initial admin user
  adminUsername?: string
  adminPassword?: string

  // Notification settings
  webhookUrl?: string
  enabledNotificationTriggers?: string[]
  // New webhook format (multiple webhooks)
  webhooks?: Array<{
    id: string
    name: string
    url: string
    type: 'Pushbullet' | 'Telegram' | 'Slack' | 'Discord' | 'Pushover' | 'NTFY' | 'Zapier'
    triggers: string[]
    isEnabled: boolean
  }>

  // Discord bot integration settings (optional)
  discordBotEnabled?: boolean
  discordApplicationId?: string
  discordGuildId?: string
  // Optional Discord channel id to restrict commands to a single channel
  discordChannelId?: string
  // Stored token (if provided via Settings). Note security implications.
  discordBotToken?: string
  // Command group and subcommand names, resulting in `/group subcommand` usage
  discordCommandGroupName?: string
  discordCommandSubcommandName?: string
  // Optional bot appearance customization
  discordBotUsername?: string
  discordBotAvatar?: string

  // Search behavior settings
  // Enable OpenLibrary augmentation/search
  enableOpenLibrarySearch?: boolean
  defaultSearchRegion?: string
  defaultSearchLanguage?: string
}

export interface ProwlarrImportConnectionSettings {
  url: string
  port?: number
  tagFilter?: string
  hasSavedApiKey: boolean
}

export interface StartupConfig {
  logLevel?: string
  enableSsl?: boolean
  port?: number
  sslPort?: number
  urlBase?: string
  bindAddress?: string
  apiKey?: string
  authenticationMethod?: string
  updateMechanism?: string
  launchBrowser?: boolean
  branch?: string
  instanceName?: string
  syslogPort?: number
  analyticsEnabled?: boolean
  authenticationRequired?: string | boolean
  // PascalCase variant is accepted for compatibility with some server responses
  AuthenticationRequired?: string | boolean
  apiVersion?: string | number
  ApiVersion?: string | number
  sslCertPath?: string
  sslCertPassword?: string
}

export interface StartupConfigDto {
  authenticationRequired?: string | boolean
  AuthenticationRequired?: string | boolean
  apiVersion?: string | number
  ApiVersion?: string | number
}

/** One abook.link post as the forum parses it, without revealing its payload. */
/**
 * Which abook.link forum a topic is on. They number their topics separately: `old` is
 * the archive at old.abook.link, `new` the forum at abook.link.
 */
export type AbookSite = 'old' | 'new'

export interface AbookTopic {
  topicId: number
  topicTitle: string
  outcome: string
  title?: string
  author?: string
  narrator?: string
  seriesName?: string
  seriesPosition?: string
  year?: number
  asin?: string
  format?: string
  fileCount?: number
  sizeBytes?: number
  duration?: string
  genre?: string
}

export interface AudibleBookMetadata {
  title: string
  subtitle?: string
  authors: string[]
  publishedDate?: string
  publishYear?: string
  series?: string
  seriesNumber?: string
  seriesAsin?: string
  seriesMemberships?: AudiobookSeriesMembership[]
  seriesList?: string[]
  description?: string
  genres?: string[]
  tags?: string[]
  narrators?: string[]
  isbn?: string
  asin: string
  searchResult?: SearchResult
  publisher?: string
  language?: string
  runtime?: number
  edition?: string
  version?: string
  imageUrl?: string
  explicit?: boolean
  abridged?: boolean
  source?: string
  sourceLink?: string
  region?: string
  openLibraryId?: string
  metadataSource?: string
  /** Listener ratings, as the metadata source reports them. Absent for sources that have none. */
  rating?: AudibleMetadataRating
  // Optional local mapping to a quality profile ID when viewing in the UI
  qualityProfileId?: number
}

/** One of Audible's three rating distributions: the average, and how many rated it. */
export interface AudibleRatingDistribution {
  averageRating?: number
  numRatings?: number
}

/** What Audible reports about how a book was received. */
export interface AudibleMetadataRating {
  overall?: AudibleRatingDistribution
  performance?: AudibleRatingDistribution
  story?: AudibleRatingDistribution
  /** Written reviews, as opposed to star ratings. */
  numReviews?: number
}

export interface AuthorCatalogBook {
  asin?: string
  title: string
  subtitle?: string
  authors?: string[]
  imageUrl?: string
  runtime?: number
  language?: string
  publisher?: string
  narrators?: string[]
  genres?: string[]
  series?: string
  seriesNumber?: string
  publishedDate?: string
  isbn?: string
  link?: string
  metadataSource?: string
}

export interface AuthorCatalogResponse {
  author: {
    asin?: string
    name: string
    image?: string
  }
  books: AuthorCatalogBook[]
  totalBooks: number
}

// ---- Suggestions -------------------------------------------------------------
// The Suggested page: what the library is missing, read from cached catalogs.

export interface SuggestedBook extends AuthorCatalogBook {
  authors: string[]
  narrators: string[]
  genres: string[]
  ratingOverall?: number
  ratingCount?: number
  ratingStory?: number
  description?: string
  /** What the background release check found; absent until the book has been checked. */
  release?: SuggestedRelease
}

/** Whether an indexer holds a release that is this book, with high confidence. */
export interface SuggestedRelease {
  found: boolean
  indexer?: string
  title?: string
  sizeBytes?: number
  checkedAt: string
  /** False only when no index holds the post's search string at all. */
  fetchable?: boolean
  /**
   * True when the free indexes had nothing and the metered one was not allowed to be
   * asked, so nobody has looked. Not the same as unavailable.
   */
  unasked?: boolean
}

/** How far the background release check has got through the suggested books. */
export interface SuggestionReleaseCoverage {
  total: number
  checked: number
  found: number
}

export interface AuthorSuggestionGroup {
  author: string
  authorAsin?: string
  imageUrl?: string
  libraryCount: number
  monitored: boolean
  missing: SuggestedBook[]
}

export interface SeriesSuggestionGroup {
  series: string
  seriesAsin?: string
  libraryCount: number
  monitored: boolean
  missing: SuggestedBook[]
}

export interface RelatedAuthorSuggestion {
  name: string
  asin?: string
  because: string[]
}

export interface SuggestionCoverage {
  authorsInLibrary: number
  authorsWithCatalog: number
  seriesInLibrary: number
  seriesWithCatalog: number
}

export interface IgnoredSuggestion {
  key: string
  title: string
  author?: string
  dismissedAt: string
}

export interface SuggestionSnapshot {
  authors: AuthorSuggestionGroup[]
  series: SeriesSuggestionGroup[]
  relatedAuthors: RelatedAuthorSuggestion[]
  coverage: SuggestionCoverage
  ignored: IgnoredSuggestion[]
  releases?: SuggestionReleaseCoverage
}

export interface SuggestionRefreshStatus {
  running: boolean
  completed: number
  total: number
  current?: string
  startedAt?: string
  finishedAt?: string
  failed: number
}

/** A Suggested list auto-grab can draw from. */
export interface BackgroundTask {
  name: string
  label: string
  description: string
  /** Lane keys this task queues behind, e.g. ['abook:read', 'prowlarr']. */
  lanes: string[]
  /**
   * 'finishing' - completes work already started, and takes a contended place first.
   * 'exploring' - goes looking for books nobody has asked for yet, and waits.
   */
  priority: 'finishing' | 'exploring'
  intervalSeconds: number
  lastStartedAt: string | null
  lastDurationSeconds: number | null
  lastOutcome: 'NotYetRun' | 'Completed' | 'Failed' | 'Stopped'
  nextDueAt: string | null
  running: boolean
}

export interface JobPriorityEntry {
  name: string
  label: string
  description: string
  /** What this job contends for; two jobs race only where these overlap. */
  lanes: string[]
  position: number
  /** False for a job this build has that has not started its loop yet. */
  registered: boolean
  running: boolean
}

export interface JobPriorityOrder {
  /** True once somebody has saved an order of their own. */
  customised: boolean
  jobs: JobPriorityEntry[]
}

export interface WorkLane {
  key: string
  label: string
  /** How many may run at once; null when only a rate or another component limits it. */
  limit: number | null
  /** 'enforced' - the lane holds the limit. 'observed' - something else does. */
  control: 'enforced' | 'observed'
  detail: string
  running: number
  waiting: number
  /** Of those waiting, how many are finishing something rather than exploring. */
  waitingToFinish: number
  note: string | null
  tasks: Array<{
    name: string
    label: string
    running: boolean
    priority: 'finishing' | 'exploring'
  }>
}

export interface AbookThankBudget {
  thisHour: number
  today: number
  perHour: number
  allowed: boolean
  reason: string | null
  nextAllowedAt: string | null
}

/**
 * What the acquisition pipeline is doing this second, and what is holding it.
 *
 * Served whole rather than assembled from the budget endpoints it overlaps with: the
 * question the page answers is "why is this book not moving", and an answer stitched
 * from four requests taken at four moments cannot be relied on to be consistent with
 * itself.
 */
/** One book that is ready to grab, and what sending it will cost. */
export interface AcquisitionQueueBook {
  asin: string
  title: string
  /** Which followed list put it in the queue; absent for the library's own books. */
  sourceKey?: string | null
  /** The release that would be sent, once one has been found. */
  releaseTitle: string | null
  indexer: string | null
  sizeBytes: number | null
  /** Whether taking it will spend a thank, as far as anything knows yet. */
  needsThank: boolean
  /** Its place in the queue. */
  position: number
  /**
   * When a runner is expected to reach it. Absent, not null, when nothing will: the
   * API omits nulls, so a `=== null` test would miss it.
   */
  etaAt?: string | null
}

/** A page of one list's ready books. */
export interface AcquisitionQueuePage {
  total: number
  skip: number
  books: AcquisitionQueueBook[]
}

/**
 * What one index has been asked, over every release it could be asked about. Each
 * count is releases, by the latest answer the index gave.
 */
export interface IndexCoverage {
  /** Which question: finding the book ("Search") or fetching a forum post's NZB ("Resolve"). */
  kind: 'Search' | 'Resolve'
  indexName: string
  /** Whether it is asked today: an enabled indexer, or an index in the resolver chain. */
  inUse: boolean
  held: number
  notHeld: number
  incomplete: number
  pastRetention: number
  unreachable: number
  notAsked: number
  /** Releases it could be asked about and has no record for at all. */
  neverAsked: number
  /** When it last had anything recorded, or null when it never has. */
  latest: string | null
}

export interface AcquisitionQueue {
  /** Whether auto-grab is switched on at all. */
  enabled: boolean
  /** How many books are waiting their turn. */
  queued: number
  /** False when the background loops are off, which is a real state and not an error. */
  checking: boolean
  inFlight: Array<{
    asin: string
    title: string
    sourceKey: string | null
    step: string
    detail: string | null
    startedAt: string | null
    stepAt: string | null
    indexersAsked: number
    indexersTotal: number
  }>
  concurrency: number
  budgets: {
    abookThanks: {
      usedThisHour: number
      usedToday: number
      perHour: number
      allowed: boolean
      reason: string | null
      nextAllowedAt: string | null
    }
    nzbKing: {
      keys: number
      tokens: number
      perHour: number
      nextRefillAt: string | null
    }
    lanes: Array<{
      key: string
      label: string
      /** Absent, not null, when a lane is unlimited: the API omits nulls. */
      limit?: number | null
      running: number
      waiting: number
      note?: string | null
    }>
  }
  rates: {
    checkedLastHour: number
    foundLastHour: number
    /** Books the runners finished in the last hour; absent when none have. */
    servedLastHour?: number | null
  }
  /** The front of the queue, in the order the runners will take it. */
  queue: AcquisitionQueueBook[]
  /** The queue's groups, in the order the runners reach them. */
  lists: Array<{
    key: string
    /** Its place in the order, counting the library's own books as the first group. */
    position: number
    /** Where the group starts in the queue's one numbering. */
    from: number
    waiting: number
  }>
}

export type AutoGrabKind = 'authors' | 'series' | 'discover' | 'abook' | 'usenet'

export interface AutoGrabSource {
  kind: AutoGrabKind
  /** The chart category or board, for the two tabs that have sections. */
  sectionId?: string | null
  enabled: boolean
}

export interface AutoGrabSettings {
  enabled: boolean
  intervalMinutes: number
  /** In the order a run draws from them. */
  sources: AutoGrabSource[]
}

export interface AutoGrabCandidate {
  asin: string
  book: SuggestedBook
  sourceKind: string
  sourceLabel: string
  releaseTitle?: string
  indexerName?: string
  sizeBytes?: number
  title: string
  author?: string
}

export interface AutoGrabSourceCount {
  kind: string
  sectionId?: string
  label: string
  available: number
}

export interface AutoGrabPlan {
  enabled: boolean
  /** How many could be grabbed in total, before the cap. */
  available: number
  candidates: AutoGrabCandidate[]
  bySource: AutoGrabSourceCount[]
  unavailable?: string
}

/** The news server the own index is read from. The password never leaves the server. */
export interface NewsServerView {
  host: string
  port: number
  useTls: boolean
  username: string
  hasPassword: boolean
  group: string
  indexing: boolean
}

export interface UsenetIndexStatus {
  /** off | reading | caught-up | failing */
  state: string
  problem?: string | null
  group?: string | null
  low?: number | null
  high?: number | null
  groupLow?: number | null
  groupHigh?: number | null
  fraction?: number | null
  articlesRead: number
  bytesRead: number
  files: number
  storeBytes: number
  readBackTo?: string | null
  readToTheStart: boolean
  articlesPerSecond?: number | null
  updatedUtc?: string | null
}

export interface UsenetIndexView {
  server: NewsServerView
  status: UsenetIndexStatus
}

/** The index after the download client's server was copied in, and one line on what was copied. */
export interface CopiedNewsServer {
  view: UsenetIndexView
  note: string
}

/** What the provider holds for the group, and what reading all of it would take. */
export interface UsenetIndexProbeResult {
  reached: boolean
  problem?: string | null
  group: string
  articles: number
  low: number
  high: number
  oldestPostedUtc?: string | null
  newestPostedUtc?: string | null
  sampleArticles: number
  sampleFiles: number
  sampleBytes: number
  sampleSeconds: number
  estimatedDownloadBytes?: number | null
  estimatedHours?: number | null
  estimatedFiles?: number | null
  estimatedStoreBytes?: number | null
}

export interface AutoGrabOutcome {
  asin: string
  title: string
  sourceLabel: string
  added: boolean
  error?: string
}

/** One of the discovery tabs' sources, as the API addresses it. */
export type DiscoverSource = 'charts' | 'abook' | 'usenet'

/**
 * The auto-grab list a section of each discovery tab is followed as. The two names
 * differ for the first of them, which is why this is a table and not the same word.
 */
export const GRAB_KIND_OF: Record<DiscoverSource, AutoGrabKind> = {
  charts: 'discover',
  abook: 'abook',
  usenet: 'usenet',
}

/** A chart category or a forum board the user can follow. */
export interface DiscoverSectionOption {
  id: string
  name: string
  slug?: string
  group?: string
  count?: number
}

/** What a source offers to follow, and what is followed now. */
export interface DiscoverSectionCatalog {
  source: string
  options: DiscoverSectionOption[]
  selected: string[]
  pagesPerSection: number
  available: boolean
  unavailable?: string
}

export interface DiscoverSelectedSection {
  id: string
  name: string
  slug?: string
}

export interface DiscoverSelection {
  sections: DiscoverSelectedSection[]
  pagesPerSection: number
}

/** A book a source offered, with what the source said that a catalogue cannot know. */
export interface DiscoverEntry {
  rank: number
  postedAt?: string
  sourceUrl?: string
  sourceNote?: string
  /** False while a forum post is still only the words of its title. */
  resolved: boolean
  book: SuggestedBook
}

export interface DiscoverSectionFeed {
  sectionId: string
  sectionName: string
  pagesFetched: number
  totalItems?: number
  lastFetchedAt?: string
  lastError?: string
  /** How many of the section's books are already in the library. */
  held: number
  books: DiscoverEntry[]
}

export interface DiscoverFeed {
  source: string
  sections: DiscoverSectionFeed[]
  pagesPerSection: number
  available: boolean
  unavailable?: string
  status: DiscoverRefreshStatus
}

/** How many books a discovery tab holds, for the badge on its button. */
export interface DiscoverCounts {
  source: string
  /** What the tab lists as it stands: all but the books no indexer holds. */
  ready: number
  /** Every book it would list with "show books with no release found" ticked. */
  total: number
}

export type DiscoverRefreshStatus = SuggestionRefreshStatus

export interface RelatedAuthorItem {
  asin?: string
  name: string
}

export interface AuthorLookupResponse {
  asin?: string
  name: string
  image?: string
  cachedPath?: string
  description?: string
  similarAuthors?: RelatedAuthorItem[]
}

export interface SeriesCatalogBook {
  asin?: string
  title: string
  subtitle?: string
  authors?: string[]
  imageUrl?: string
  runtime?: number
  language?: string
  publisher?: string
  narrators?: string[]
  genres?: string[]
  series?: string
  seriesNumber?: string
  publishedDate?: string
  isbn?: string
  link?: string
  metadataSource?: string
}

export interface SeriesCatalogResponse {
  series: {
    asin?: string
    name: string
    image?: string
    description?: string
  }
  books: SeriesCatalogBook[]
  totalBooks: number
}

export interface SeriesLookupResponse {
  asin?: string
  name: string
  image?: string
  cachedPath?: string
  description?: string
  totalBooks?: number
}

export interface MonitoredAuthor {
  id: number
  authorName: string
  authorAsin?: string
  region: string
  language: string
  createdAt: string
  updatedAt: string
  lastCheckedAt?: string
  lastSuccessfulSyncAt?: string
  lastError?: string
}

export interface AuthorMonitoringStatusResponse {
  isMonitored: boolean
  monitoredAuthor?: MonitoredAuthor | null
}

export interface MonitorAuthorResponse {
  message: string
  monitoredAuthor: MonitoredAuthor
  addedCount: number
  existingCount: number
  failedCount: number
  errorMessage?: string
}

export interface AudibleSeriesSearchItem {
  asin?: string | null
  name: string
  region?: string | null
  description?: string | null
  image?: string | null
}

export interface MonitoredSeries {
  id: number
  seriesName: string
  seriesAsin?: string
  region: string
  language: string
  createdAt: string
  updatedAt: string
  lastCheckedAt?: string
  lastSuccessfulSyncAt?: string
  lastError?: string
}

export interface SeriesMonitoringStatusResponse {
  isMonitored: boolean
  monitoredSeries?: MonitoredSeries | null
}

export interface MonitorSeriesResponse {
  message: string
  monitoredSeries: MonitoredSeries
  addedCount: number
  existingCount: number
  failedCount: number
  errorMessage?: string
}

export type AudiobookExternalIdentifierType = 'Asin' | 'Isbn' | 'OpenLibraryId'
export type AudiobookExternalIdentifierSource = 'Provider' | 'Imported' | 'Manual'

export interface AudiobookSeriesMembership {
  id?: number
  seriesName: string
  seriesNumber?: string
  seriesAsin?: string
  isPrimary?: boolean
  sortOrder?: number
}

export interface AudiobookExternalIdentifier {
  id: number
  type: AudiobookExternalIdentifierType
  value: string
  valueNormalized: string
  region?: string | null
  isPrimary: boolean
  source: AudiobookExternalIdentifierSource
  createdAt?: string
  updatedAt?: string
}

export interface AudiobookExternalIdentifierInput {
  type: AudiobookExternalIdentifierType
  value: string
  region?: string | null
  isPrimary?: boolean
  source?: AudiobookExternalIdentifierSource
}

// 'announced' is a fileless book whose release date has not arrived: derived from
// PublishedDate server-side, not persisted. See ReleaseDateWindow.
export type AudiobookStatus =
  | 'downloading'
  | 'announced'
  | 'no-file'
  | 'quality-mismatch'
  | 'quality-match'

export interface Audiobook {
  /** Distinct container formats of the book's files, uppercase, e.g. ['MP3'] or ['M4B']. */
  formats?: string[]
  id: number
  title: string
  subtitle?: string
  authors?: string[]
  publishedDate?: string
  publishYear?: string
  series?: string
  seriesNumber?: string
  seriesMemberships?: AudiobookSeriesMembership[]
  description?: string
  genres?: string[]
  tags?: string[]
  /** Fields pinned against a metadata rescan. */
  lockedFields?: LockableField[]
  narrators?: string[]
  isbn?: string
  asin?: string
  openLibraryId?: string
  publisher?: string
  language?: string
  runtime?: number
  edition?: string
  version?: string
  imageUrl?: string
  explicit?: boolean
  abridged?: boolean
  /**
   * Listener ratings, refreshed by a metadata rescan rather than edited.
   *
   * Audible scores the book, the narration and the writing separately, so the three are
   * kept apart: a well-written book read badly averages to an unremarkable overall score
   * that hides the reason. Counts are star ratings; `audibleReviewCount` counts written
   * reviews and is a much smaller number.
   *
   * `audnexusRating` is a fallback, set only when Audnexus answered instead of Audible.
   * It is Audible's overall average rounded to one decimal, with no count.
   */
  audibleRatingOverall?: number
  audibleRatingOverallCount?: number
  audibleRatingPerformance?: number
  audibleRatingPerformanceCount?: number
  audibleRatingStory?: number
  audibleRatingStoryCount?: number
  audibleReviewCount?: number
  audnexusRating?: number
  monitored?: boolean
  filePath?: string
  fileSize?: number
  fileCount?: number
  basePath?: string
  files?: {
    id: number
    path?: string
    size?: number
    durationSeconds?: number
    format?: string
    container?: string
    codec?: string
    bitrate?: number
    sampleRate?: number
    channels?: number
    createdAt?: string
    source?: string
    chapterHealth?: ChapterHealth
    chapterReason?: string | null
    chapterCount?: number
    /** A repair has a source to fix this file from: amber when true, red when false. */
    chapterRepairable?: boolean
    /** Set while a scan cannot find the file at its path; the row is kept until removed. */
    notFoundSince?: string | null
  }[]
  quality?: string
  qualityProfileId?: number
  // Optional list of author ASINs (populated by backend when available)
  authorAsins?: string[]
  identifiers?: AudiobookExternalIdentifier[]
  // Server-computed flag indicating if this audiobook is wanted (monitored and missing
  // files). A book no indexer holds is `unobtainable` instead, so it does not stand in
  // the Wanted list as work waiting to be done.
  wanted?: boolean

  /** Monitored and missing, but every indexer was asked and none holds it. */
  unobtainable?: boolean

  /** Which indexers were asked and came back empty. */
  unobtainableReason?: string

  /** When the indexers were last asked. */
  unobtainableCheckedAt?: string
  // Server-computed list status used by slim /library responses.
  status?: AudiobookStatus
  /** The worst chapter verdict among the book's files; absent until a file has been judged. */
  chapterHealth?: ChapterHealth | null
  chapterRepairable?: boolean
  /** How many of the book's files a scan last failed to find at their paths. */
  notFoundFiles?: number
  /** Whether the audio introduces itself as this book; absent until an audit has run. */
  audioAudit?: AudioAuditVerdict | null
  audioAuditReason?: string | null
  audioAuditAccepted?: boolean
  /** What was heard, segments newline-separated. */
  audioAuditHeard?: string | null
  audioAuditHeardTitle?: string | null
  audioAuditHeardAuthor?: string | null
  audioAuditHeardNarrator?: string | null
  audioAuditedAt?: string | null
  /** What the recording sounds like; absent until a probe has run. */
  audioQuality?: AudioQualityVerdict | null
  audioQualityReason?: string | null
  audioQualityProbedAt?: string | null
  /** The book summed up as a number, 0–100 over the checks that have run; null while none have. */
  /** The book is worth a generative audio repair (the probe's verdict, at the offer threshold). */
  audioRepairRecommended?: boolean
  healthScore?: number | null
  /** Each category's state, list responses only; the detail response carries `health` instead. */
  healthTags?: HealthState | null
  healthTagsReason?: string | null
  healthNaming?: HealthState | null
  healthNamingReason?: string | null
  healthChapters?: HealthState | null
  healthChaptersReason?: string | null
  healthAudio?: HealthState | null
  healthAudioReason?: string | null
  /** The four categories and the score, detail responses only. */
  health?: AudiobookHealth | null
}

/** What the recording sounds like, as the API spells it. */
export type AudioQualityVerdict =
  | 'clean'
  | 'hiss'
  | 'muffled'
  | 'hiss-and-muffled'
  | 'codec-damaged'
  | 'production-audio'

export type HealthState = 'unknown' | 'good' | 'warn' | 'bad'

export interface HealthCategoryView {
  state: HealthState
  reason: string | null
}

export interface AudiobookHealth {
  score: number | null
  tags: HealthCategoryView
  naming: HealthCategoryView
  chapters: HealthCategoryView
  audio: HealthCategoryView
  checkedAt: string | null
}

/** Where the audio-repair enhancement model stands on this install. */
export interface EnhancerStatusView {
  state: 'NotProvisioned' | 'Provisioning' | 'Ready' | 'Failed' | string
  provisionProgress: number
  provisionStep?: string | null
  pipelineVersion?: string | null
  diskBytes?: number | null
  error?: string | null
}

/** One repair preview's standing; its clips are fetched by URL once ready. */
export interface RepairPreviewView {
  previewId: string
  audiobookId: number
  state: 'Pending' | 'Enhancing' | 'Ready' | 'Failed' | string
  detail?: string | null
  ready: boolean
}

/** The audio audit's verdict as the API spells it. */
export type EditionMatchOutcome =
  | 'unknown'
  | 'agrees'
  | 'other-edition'
  | 'ambiguous'
  | 'contested'
  | 'no-candidate'

export interface EditionCandidateView {
  asin: string
  title: string | null
  narrators: string[]
  publisher: string | null
  runtimeMinutes: number | null
}

export interface EditionCheck {
  outcome: EditionMatchOutcome
  reason: string
  narratorAgrees: boolean | null
  best: EditionCandidateView | null
  runnerUp: EditionCandidateView | null
}

export type AudioAuditVerdict =
  | 'match'
  | 'narrator-mismatch'
  | 'incomplete'
  | 'mismatch'
  | 'inconclusive'

/**
 * A field that can be pinned against a metadata rescan.
 *
 * Mirrors `LockableFields` on the server, which is the authority — it is exactly the set
 * of fields a rescan overwrites. `AudiobookFieldLockTests` asserts the server list, so a
 * field added there fails a test that names this file.
 */
export type LockableField =
  | 'title'
  | 'subtitle'
  | 'description'
  | 'authors'
  | 'narrators'
  | 'series'
  | 'publisher'
  | 'publishYear'
  | 'publishedDate'
  | 'language'
  | 'runtime'
  | 'genres'
  | 'cover'

export interface AudiobookUpdateRequest {
  title?: string
  subtitle?: string
  authors?: string[]
  imageUrl?: string
  publishYear?: string
  publishedDate?: string
  series?: string
  seriesNumber?: string
  seriesMemberships?: AudiobookSeriesMembership[]
  description?: string
  genres?: string[]
  tags?: string[]
  /**
   * The complete set of pinned fields, or omitted to leave the book's locks alone.
   * Any field this request also changes is locked on top by the server.
   */
  lockedFields?: LockableField[]
  narrators?: string[]
  isbn?: string[]
  asin?: string
  openLibraryId?: string
  publisher?: string
  language?: string
  runtime?: number
  edition?: string
  version?: string
  explicit?: boolean
  abridged?: boolean
  /**
   * Listener ratings, refreshed by a metadata rescan rather than edited.
   *
   * Audible scores the book, the narration and the writing separately, so the three are
   * kept apart: a well-written book read badly averages to an unremarkable overall score
   * that hides the reason. Counts are star ratings; `audibleReviewCount` counts written
   * reviews and is a much smaller number.
   *
   * `audnexusRating` is a fallback, set only when Audnexus answered instead of Audible.
   * It is Audible's overall average rounded to one decimal, with no count.
   */
  audibleRatingOverall?: number
  audibleRatingOverallCount?: number
  audibleRatingPerformance?: number
  audibleRatingPerformanceCount?: number
  audibleRatingStory?: number
  audibleRatingStoryCount?: number
  audibleReviewCount?: number
  audnexusRating?: number
  monitored?: boolean
  filePath?: string
  fileSize?: number
  basePath?: string
  quality?: string
  qualityProfileId?: number
}

export interface History {
  id: number
  audiobookId?: number
  audiobookTitle?: string
  eventType: string
  message?: string
  source?: string
  timestamp: string
  notificationSent?: boolean
  data?: string
}

export interface Indexer {
  id: number
  name: string
  type: string // "Torrent" or "Usenet"
  implementation: string // "Newznab", "Torznab", "Custom"
  url: string
  apiKey?: string
  categories?: string
  animeCategories?: string
  tags?: string
  enableRss: boolean
  enableAutomaticSearch: boolean
  enableInteractiveSearch: boolean
  enableAnimeStandardSearch: boolean
  isEnabled: boolean
  priority: number
  minimumAge: number
  retention: number
  maximumSize: number
  additionalSettings?: string
  createdAt: string
  updatedAt: string
  lastTestedAt?: string
  lastTestSuccessful?: boolean
  lastTestError?: string
}

export interface SystemReadiness {
  isReady: boolean
  status: string
  databaseConnected: boolean
  migrationsCurrent: boolean
  errorCode?: string | null
  filesystemReady: boolean
  filesystemStatus: 'Pending' | 'Running' | 'Ready' | 'Failed'
  filesystemPhase?: string | null
  filesystemErrorCode?: string | null
  filesystemErrorMessage?: string | null
}

export interface SystemInfo {
  version: string
  operatingSystem: string
  runtime: string
  uptime: string
  memory: MemoryInfo
  cpu: CpuInfo
  startTime: string
}

export interface MemoryInfo {
  usedBytes: number
  totalBytes: number
  freeBytes: number
  usedPercentage: number
  usedFormatted: string
  totalFormatted: string
  freeFormatted: string
}

export interface CpuInfo {
  usagePercentage: number
  processorCount: number
}

export interface StorageInfo {
  usedBytes: number
  totalBytes: number
  freeBytes: number
  usedPercentage: number
  usedFormatted: string
  totalFormatted: string
  freeFormatted: string
  driveName: string
  status: string
  disks: DiskStorageInfo[]
}

export interface DiskStorageInfo {
  label: string
  path: string
  usedBytes: number
  totalBytes: number
  freeBytes: number
  usedPercentage: number
  usedFormatted: string
  totalFormatted: string
  freeFormatted: string
  status: string
}

export interface ServiceHealth {
  status: string // "healthy", "warning", "error", "unknown"
  version: string
  uptime: string
  downloadClients: DownloadClientHealth
  externalApis: ExternalApiHealth
}

export interface DownloadClientHealth {
  status: string
  connected: number
  total: number
  clients: ClientStatus[]
}

export interface ExternalApiHealth {
  status: string
  connected: number
  total: number
  apis: ApiStatus[]
}

export interface ClientStatus {
  name: string
  status: string // "connected", "disconnected", "unknown"
  type?: string
}

export interface ApiStatus {
  name: string
  status: string // "connected", "disconnected", "unknown"
  enabled: boolean
}

export interface LogEntry {
  id: string
  timestamp: string // ISO date string
  level: string // "Info", "Warning", "Error", "Debug"
  message: string
  exception?: string
  source?: string
}

export interface QualityProfile {
  id?: number
  name: string
  description?: string
  qualities: QualityDefinition[]
  cutoffQuality?: string
  minimumSize?: number // MB (optional - no minimum if not set)
  maximumSize?: number // MB (optional - no maximum if not set)
  preferredFormats?: string[] // e.g., ["m4b", "mp3", "m4a", "flac", "opus"]
  preferredWords?: string[] // Words that increase score
  mustNotContain?: string[] // Instant rejection
  mustContain?: string[] // Must be present
  preferredLanguages?: string[] // e.g., ["English", "Spanish"]
  minimumSeeders?: number
  minimumScore?: number // Minimum score threshold for automatic downloads
  isDefault?: boolean
  preferNewerReleases?: boolean
  maximumAge?: number // days (0 = no limit)
  customGroupNames?: Record<string, string> // Custom names for quality groups by codec
  createdAt?: string
  updatedAt?: string
}

export interface QualityDefinition {
  quality: string // e.g., "320kbps", "192kbps", "lossless"
  allowed: boolean
  priority: number // Lower = higher priority
  codec?: string
  bitrate?: number
  isLossless?: boolean
}

/**
 * Extended quality information for better organization
 * Maps the string identifiers to structured codec/bitrate data
 */
export interface QualityInfo {
  id: string // Unique identifier matching QualityDefinition.quality
  label: string // Display label (e.g., "MP3 320 kbps")
  codec: string // Codec type (MP3, AAC, M4B, OPUS, OGG Vorbis, FLAC)
  bitrate?: number // Bitrate in kbps (optional for lossless)
  isLossless: boolean // Whether codec is lossless
  category: 'lossy' | 'lossless' | 'unknown' // Category for grouping
}

/**
 * Quality group for organizing qualities by category
 */
export interface QualityGroup {
  category: 'lossy' | 'lossless' | 'unknown'
  label: string
  qualities: QualityInfo[]
}

/**
 * Codec definition - represents a codec family (MP3, AAC, FLAC, etc.)
 */
export interface CodecDefinition {
  codec: string // Codec identifier (MP3, AAC, FLAC, etc.)
  label: string // Display label
  isLossless: boolean
  bitrates?: number[] // Available bitrates for lossy codecs
  supportsVBR?: boolean // Whether codec supports variable bitrate
}

/**
 * Quality item for the drag-and-drop UI
 */
export interface QualityItem {
  id: string // Full quality ID (e.g., "MP3 320kbps")
  codec: string // Codec name
  bitrate?: number // Bitrate in kbps
  label: string // Display label
  isLossless: boolean
  enabled: boolean // Whether quality is selected
  priority: number // Position in list (lower = higher priority)
}

export interface QualityScore {
  searchResult: SearchResult
  totalScore: number
  scoreBreakdown: Record<string, number>
  rejectionReasons: string[]
  isRejected: boolean
  // Optional Prowlarr-style composite smart score and breakdown
  smartScore?: number
  smartScoreBreakdown?: Record<string, number>
}

export type SearchSortBy =
  | 'Seeders'
  | 'Leechers'
  | 'Size'
  | 'PublishedDate'
  | 'Title'
  | 'Source'
  | 'Language'
  | 'Quality'
  | 'Grabs'
  | 'Score'

export type SearchSortDirection = 'Ascending' | 'Descending'

// Manual import types (correspond to server ManualImport DTOs)
export interface ManualImportPreviewItem {
  relativePath: string
  fullPath: string
  size: string
  series?: string | null
  season?: string | null
  episodes?: string | null
  quality?: string | null
  languages: string[]
  releaseType?: string
}

export interface ManualImportPreviewResponse {
  items: ManualImportPreviewItem[]
}

export interface ManualImportRequestItem {
  relativePath?: string
  fullPath: string
  matchedAudiobookId?: number
  releaseGroup?: string | null
  qualityProfileId?: number | null
  language?: string | null
  size?: string | null
}

export interface ManualImportRequest {
  path: string
  mode?: 'automatic' | 'interactive'
  action?: 'none' | 'move' | 'copy' | 'hardlink/copy'
  includeCompanionFiles?: boolean
  cleanupEmptySourceFolders?: boolean
  items?: ManualImportRequestItem[]
}

export interface ManualImportResult {
  success: boolean
  sourcePath?: string
  destinationPath?: string
  audiobook?: Audiobook
  error?: string
  skipped?: boolean
  skipReason?: string
  requestedAction?: string
  effectiveAction?: string
  sourceDisposition?: string
  warningCode?: string
  warning?: string
}

// Audible API Types
export interface AudibleBookResponse {
  asin?: string
  title?: string
  subtitle?: string
  authors?: AudibleAuthor[]
  narrators?: AudibleNarrator[]
  publisher?: string
  publishDate?: string
  description?: string
  imageUrl?: string
  lengthMinutes?: number
  runtime?: number
  language?: string
  genres?: AudibleGenre[]
  series?: AudibleSeries[]
  explicit?: boolean
  releaseDate?: string
  isbn?: string
  region?: string
  bookFormat?: string
}

export interface AudibleAuthor {
  asin?: string
  name?: string
  region?: string
}

export interface AudibleNarrator {
  name?: string
}

export interface AudibleGenre {
  asin?: string
  name?: string
  type?: string
}

export interface AudibleSeries {
  asin?: string
  name?: string
  position?: string
}

export interface AudibleSearchResponse {
  results?: AudibleSearchResult[]
  totalResults?: number
}

export interface AudibleSearchResult {
  asin?: string
  title?: string
  authors?: AudibleAuthor[]
  imageUrl?: string
  lengthMinutes?: number
  language?: string
  series?: AudibleSeries[]
  publisher?: string
  narrators?: AudibleNarrator[]
  releaseDate?: string
  link?: string
}

/**
 * Response wrapper for search operations that can contain different types of results
 */
export interface SearchResponse {
  indexerResults: IndexerSearchResult[]
  metadataResults: MetadataSearchResult[]
  totalCount: number
}

// Unmatched file scan types

export interface UnmatchedFileItem {
  fullPath: string
  sourceFiles?: string[]
  relativePath: string
  bookFolder: string
  size: number
  fileCount: number
  title?: string
  author?: string
  series?: string
  seriesNumber?: string
  year?: string
  narrator?: string
  description?: string
  coverPath?: string
  asin?: string
  format: string
  duration?: string
}

export interface UnmatchedFilesResponse {
  jobId: string
  status: 'Queued' | 'Processing' | 'Completed' | 'Failed'
  error?: string
  items: UnmatchedFileItem[]
}

export interface SavedUnmatchedResponse {
  lastScannedAt?: string
  items: UnmatchedFileItem[]
}

export interface BulkRenameRequest {
  audiobookIds: number[]
}

export interface FileRenamePreview {
  fileId: number
  currentPath?: string
  newPath?: string
  currentFilename?: string
  newFilename?: string
  changed: boolean
}

export interface RenamePathSemanticsSnapshot {
  syntax: 'Windows' | 'Unix'
  caseSensitivity: 'Unknown' | 'Sensitive' | 'Insensitive'
  requestedMode: 'Auto' | 'Sensitive' | 'Insensitive'
  boundaryPath: string
}

export interface RenamePreview {
  audiobookId: number
  audiobookTitle?: string
  currentFolderPath?: string
  currentFolderSemantics?: RenamePathSemanticsSnapshot
  newFolderPath?: string
  folderChanged: boolean
  fileRenames: FileRenamePreview[]
  hasChanges: boolean
}

export interface FileRenameOperation {
  fileId: number
  currentPath: string
  newPath: string
}

export interface RenameOperation {
  audiobookId: number
  currentFolderPath?: string
  currentFolderSemantics?: RenamePathSemanticsSnapshot
  newFolderPath?: string
  fileRenames: FileRenameOperation[]
}

export interface ExecuteRenameRequest {
  operations: RenameOperation[]
}

export interface FileRenameResultItem {
  fileId: number
  previousPath?: string
  newPath?: string
  success: boolean
  rolledBack: boolean
  error?: string
}

export interface RenameResult {
  audiobookId: number
  success: boolean
  conflict: boolean
  error?: string
  renamedFiles: FileRenameResultItem[]
}

/**
 * NZBKing's token allowance, as Listenarr estimates it.
 *
 * NZBKing publishes no balance endpoint, so this is a local reckoning: one token
 * per query, one back per hour, capped at the maximum. It can drift from what
 * NZBKing believes, which is why a reserve is held back and why the figure is
 * presented as an estimate rather than a reading.
 */
export interface NzbKingKeyStatus {
  /** Short label for the key -- a prefix of its fingerprint, never the key. */
  label: string
  estimatedBalance: number
  spendable: number
  /**
   * When this key next earns a token. Meaningless once the key is at its cap -- the
   * anchor advances but nothing accrues -- so a reader has to check the balance first.
   */
  nextRefillAt: string | null
  lastSuccessfulUseAt?: string | null
  keyDeleted: boolean
  /** Refusals in a row from NZBKing. Any accepted query clears it. */
  consecutiveRefusals?: number
  /**
   * While this is in the future the key is resting and will not be asked. A rest is a
   * wait, not a verdict -- nothing retires a key.
   */
  retryAfter?: string | null
  /**
   * Refused across a span no ordinary allowance covers, so likelier revoked than empty
   * and worth replacing. It is still being tried, on a lengthening backoff.
   */
  needsAttention?: boolean
  retired?: boolean
}

export interface NzbKingStatus {
  configured: boolean
  /** Pooled: the sum of every key's balance. */
  estimatedBalance: number
  /** Per key, not for the pool. The pool's ceiling is this times `keys.length`. */
  maxTokens: number
  /** Per key: every key holds its own reserve back. */
  reserveFloor: number
  /** Pooled: what can be spent before any key reaches its reserve. */
  spendable: number
  keyCount: number
  deletedKeyCount: number
  /**
   * Every key, in the order they would be spent. Refills land per key, so counting
   * them locally has to be done per key: a pool of five below their caps earns five
   * tokens an hour, not one.
   */
  keys: NzbKingKeyStatus[]
  nextRefillAt?: string | null
  lastSuccessfulUseAt?: string | null
  /** True only when every key has been deleted; one dead key among several is not this. */
  keyDeleted: boolean
  summary: string
  refusedRecently: number
}

export interface NzbKingAccess {
  attemptedAt: string
  purpose: string
  outcome: string
  query?: string | null
  httpStatus?: number | null
  balanceAfter: number
}

export interface NzbKingLedger {
  configured: boolean
  entries: NzbKingAccess[]
}

// ─── Found books ─────────────────────────────────────────────────────────────

/** As the server spells it. `Overrun` is more audio than one book: a pack, to be taken apart rather than imported. */
export type FoundBookCompleteness = 'Unknown' | 'Complete' | 'Incomplete' | 'Corrupt' | 'Overrun'
export type FoundBookLibraryStatus = 'New' | 'InLibrary' | 'Wanted'
export type FoundBookState =
  | 'Pending'
  | 'Blocked'
  | 'Ignored'
  | 'Importing'
  | 'Imported'
  | 'Discarded'
export type FoundBookBlockedKind = 'None' | 'Settling' | 'Downloading' | 'OwnedByDownload'

export interface FoundBookFile {
  path: string
  length: number
  isAudio: boolean
  durationSeconds?: number | null
  error?: string | null
}

export type FoundBookStanding =
  | 'unmatched'
  | 'unconfirmed'
  | 'likely'
  | 'confirmed'
  | 'different-book'

/** One check behind a found book's match: what was compared and what came of it. */
export interface FoundBookCheck {
  key: 'names' | 'length' | 'heard' | 'narrator' | string
  /** `partly`: some of it agrees and the rest was not there to compare - the author heard, and no title. */
  outcome: 'agrees' | 'disagrees' | 'partly' | 'unknown'
  detail: string
}

export interface FoundBook {
  id: number
  watchFolder: string
  bookFolder: string
  files: FoundBookFile[]
  audioFileCount: number
  totalBytes: number
  totalDurationSeconds: number
  format?: string | null
  title?: string | null
  author?: string | null
  series?: string | null
  seriesPosition?: string | null
  narrator?: string | null
  year?: string | null
  asin?: string | null
  completeness: FoundBookCompleteness
  completenessReason?: string | null
  libraryStatus: FoundBookLibraryStatus
  matchedAudiobookId?: number | null
  state: FoundBookState
  blockedKind: FoundBookBlockedKind
  blockedReason?: string | null
  firstSeenAt: string
  lastSeenAt: string
  autoAdded: boolean
  /** Another found book shares this one's directory, so a companion pass would take its files too. */
  sharesFolder: boolean
  /** The catalogue match kept on the row, if one has been chosen. */
  matchAsin?: string | null
  matchTitle?: string | null
  matchAuthor?: string | null
  matchSource?: string | null
  matchImageUrl?: string | null
  matchConfidence?: number | null
  /** Which regional catalogue the match came from, when not the configured one. */
  matchRegion?: string | null
  /** What the matched edition says it runs to and who reads it. */
  matchRuntimeSeconds?: number | null
  matchNarrators?: string[]
  /**
   * The server's verdict on the match, every check counted: how sure, the word for
   * it, and the checks behind it. Absent until a match has been judged.
   */
  identityConfidence?: number | null
  identityStanding?: FoundBookStanding | null
  identityChecks?: FoundBookCheck[]
  /** What the narrator said in the opening credits, once someone asked to listen. */
  heardTitle?: string | null
  heardAuthor?: string | null
  heardNarrator?: string | null
  heardAt?: string | null
  /** When the row entered Importing; null otherwise. */
  importStartedAt?: string | null
  /** Why the last import of this row failed; cleared by the next success. */
  lastImportError?: string | null
}

export interface FoundBookListenResponse {
  title?: string | null
  author?: string | null
  narrator?: string | null
  transcript: string
  book?: FoundBook | null
}

export interface FoundBooksResponse {
  items: FoundBook[]
  pending: number
  blocked: number
  scanning: boolean
  lastScanCompletedAt?: string | null
}

export interface FoundBookWatchFolders {
  folders: { path: string }[]
  unavailable: string[]
  warnings: string[]
  fromSettings: boolean
}

export interface FoundBookDecisionResponse {
  book: FoundBook
  skipped: string[]
}

export type FoundBookImportFailure =
  | 'NotFound'
  | 'WrongState'
  | 'NoMatch'
  | 'Unavailable'
  | 'AddRefused'
  | 'ImportFailed'
  | 'FinishFailed'
  | 'Persistence'

/**
 * Whether the import was queued; `book` is the row as it stands either way. The
 * outcome itself arrives later on the row, over the FoundBooksChanged event.
 */
export interface FoundBookImportResponse {
  queued: boolean
  failure: FoundBookImportFailure | null
  error: string | null
  book: FoundBook | null
}

/** What adopting the recording on disk would write to a book's record, or why it is not offered. */
export interface RecordingAdoptionPlan {
  offered: boolean
  reason: string
  narrators: string[] | null
  runtimeMinutes: number | null
}

/** What a test of the media server connection found. */
export interface MediaServerConnectionResult {
  success: boolean
  message: string
  libraries: string[]
}
