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
import type {
  SearchResult,
  RecordingAdoptionPlan,
  ConversionJobUpdate,
  EnhancerStatusView,
  MediaServerConnectionResult,
  RepairPreviewView,
  BulkConversionResponse,
  LibraryTagTable,
  ChapterRepairPreview,
  TranscriptionModelStatus,
  EditionCheck,
  BookChapters,
  TagDefinition,
  TagJobUpdate,
  TagPreview,
  Download,
  ApiConfiguration,
  DownloadClientConfiguration,
  ApplicationSettings,
  ProwlarrImportConnectionSettings,
  Audiobook,
  AudiobookUpdateRequest,
  History,
  Indexer,
  QueueItem,
  QueueSnapshot,
  RemotePathMapping,
  // ...existing code...
  TranslatePathRequest,
  TranslatePathResponse,
  SystemReadiness,
  SystemInfo,
  StorageInfo,
  ServiceHealth,
  LogEntry,
  QualityProfile,
  SearchSortBy,
  SearchSortDirection,
  AudibleSearchResponse,
  AudibleBookMetadata,
  AbookSite,
  AbookTopic,
  AudibleSeriesSearchItem,
  AuthorCatalogResponse,
  SuggestionSnapshot,
  SuggestionRefreshStatus,
  DiscoverCounts,
  DiscoverFeed,
  DiscoverRefreshStatus,
  DiscoverSectionCatalog,
  DiscoverSelectedSection,
  DiscoverSelection,
  DiscoverSource,
  AutoGrabSettings,
  AutoGrabPlan,
  CopiedNewsServer,
  UsenetIndexProbeResult,
  UsenetIndexView,
  AbookThankBudget,
  AcquisitionQueue,
  AcquisitionQueuePage,
  IndexCoverage,
  BackgroundTask,
  WorkLane,
  JobPriorityOrder,
  AuthorLookupResponse,
  AuthorMonitoringStatusResponse,
  MonitorAuthorResponse,
  MonitorSeriesResponse,
  MonitoredAuthor,
  MonitoredSeries,
  SeriesMonitoringStatusResponse,
  SeriesCatalogResponse,
  SeriesLookupResponse,
  ManualImportPreviewResponse,
  ManualImportRequest,
  ManualImportResult,
  RootFolder,
  QualityScore,
  AudiobookExternalIdentifier,
  AudiobookExternalIdentifierInput,
  UnmatchedFilesResponse,
  SavedUnmatchedResponse,
  RenamePreview,
  RenameOperation,
  RenameResult,
  NzbKingStatus,
  NzbKingLedger,
  FoundBooksResponse,
  FoundBookWatchFolders,
  FoundBookDecisionResponse,
  FoundBookImportResponse,
  FoundBook,
  FoundBookListenResponse,
} from '@/types'
import { getStartupConfigCached, resetCache as resetStartupConfigCache } from './startupConfigCache'
import { sessionTokenManager } from '@/utils/sessionToken'
import { logger } from '@/utils/logger'
import { getRegionFromLanguage } from '@/utils/languageMapping'
import { errorTracking } from '@/services/errorTracking'
import { normalizeQueueSnapshot } from '@/utils/queueSnapshot'
import {
  applyApiVersionFromStartupConfig,
  API_BASE_PATH,
  API_BASE_URL,
  API_ORIGIN,
  EFFECTIVE_API_BASE,
} from './apiBase'

const getApiImageOrigin = (): string => (import.meta.env.DEV ? '' : API_ORIGIN)
const getApiImagesBaseUrl = (): string => `${getApiImageOrigin()}${API_BASE_PATH}/images`
const buildApiImageUrl = (identifier: string, sourceUrl?: string): string => {
  let url = `${getApiImagesBaseUrl()}/${encodeURIComponent(identifier)}`
  if (sourceUrl) {
    const params = new URLSearchParams()
    params.append('url', sourceUrl)
    url += `?${params.toString()}`
  }
  return url
}
const ABSOLUTE_URL_REGEX = /^https?:\/\//i

const buildApiRequestUrl = (endpoint: string): string => {
  const raw = (endpoint || '').trim()
  if (!raw) return API_BASE_URL
  if (ABSOLUTE_URL_REGEX.test(raw)) return raw
  const normalized = raw.startsWith('/') ? raw : `/${raw}`
  return `${API_BASE_URL}${normalized}`
}

type ErrorWithStatus = Error & { status?: number; body?: string; retryAfter?: number }

// A 404 from a metadata lookup is an answer ("Audible has no such thing"), not a failure.
// Every other error — network, 500, auth — leaves the question open, so callers must be able
// to tell the two apart rather than reading both as "not found".
const isNotFoundError = (err: unknown): boolean =>
  typeof err === 'object' && err !== null && (err as ErrorWithStatus).status === 404

/** The query a request carries to name the new forum; the old one is the default. */
function abookSiteQuery(site: AbookSite): string {
  return site === 'new' ? '?site=new' : ''
}

class ApiService {
  private antiforgeryToken: string | null = null
  private antiforgeryTokenSession: string | null = null
  private tokenReadyPromise: Promise<void> | null = null
  // Placeholder URL helper moved to '@/utils/placeholder' - import and use that utility instead

  private buildAuthHeaders(): Record<string, string> {
    return {}
  }

  private async request<T>(endpoint: string, options: RequestInit = {}): Promise<T> {
    // Await tokenReadyPromise before any unsafe request to guarantee fresh token
    const method = (options.method || 'GET').toString().toUpperCase()
    if (['POST', 'PUT', 'DELETE', 'PATCH'].includes(method) && this.tokenReadyPromise) {
      logger.debug('[ApiService] Awaiting tokenReadyPromise before unsafe request')
      await this.tokenReadyPromise
      this.tokenReadyPromise = null
    }
    const url = buildApiRequestUrl(endpoint)

    // Build headers
    const headers: Record<string, string> = {
      ...(options.headers ? (options.headers as Record<string, string>) : {}),
    }

    // Attach API-key auth when the app is running in no-auth mode.
    Object.assign(headers, this.buildAuthHeaders())

    // Attach antiforgery token for unsafe requests
    if (['POST', 'PUT', 'DELETE', 'PATCH'].includes(method)) {
      if (this.antiforgeryToken) {
        headers['X-XSRF-TOKEN'] = this.antiforgeryToken
      }
    }

    // Always send JSON for POST/PUT unless overridden
    if (
      ['POST', 'PUT', 'PATCH'].includes(method) &&
      !headers['Content-Type'] &&
      options.body &&
      typeof options.body === 'string'
    ) {
      headers['Content-Type'] = 'application/json'
    }

    const config: RequestInit = {
      ...options,
      headers,
      credentials: 'include',
    }

    let resp: Response
    try {
      resp = await fetch(url, config)
    } catch (err) {
      logger.error('[ApiService] Network error', err)
      throw new Error('Network error')
    }

    if (resp.status === 401) {
      // Unauthorized: clear the browser auth marker and cached antiforgery token.
      sessionTokenManager.clearToken()
      this.antiforgeryToken = null
      this.antiforgeryTokenSession = null
      this.tokenReadyPromise = null
      // Optionally, trigger a global logout or redirect
      throw Object.assign(new Error('Unauthorized'), { status: 401 })
    }

    if (resp.status === 429) {
      // Too many requests
      const body = await resp.json().catch(() => ({}))
      const retryAfter = body?.retryAfterSeconds ?? parseInt(resp.headers.get('Retry-After') || '0')
      const err: ErrorWithStatus = new Error('Too many requests')
      err.status = 429
      err.retryAfter = retryAfter
      throw err
    }

    // If an unsafe request failed with a CSRF error, fetch a fresh antiforgery
    // token and retry. We allow two refresh attempts to handle stale cached
    // tokens that were issued for a prior auth principal.
    if (['POST', 'PUT', 'DELETE', 'PATCH'].includes(method) && resp.status === 400) {
      let text = await resp.text().catch(() => '')
      const looksLikeCsrfFailure = /csrf|xsrf|antiforgery/i.test(text)
      if (looksLikeCsrfFailure) {
        const tokenHeaders: Record<string, string> = {}
        if (headers['Authorization']) tokenHeaders['Authorization'] = headers['Authorization']
        if (headers['X-Api-Key']) tokenHeaders['X-Api-Key'] = headers['X-Api-Key']
        if (headers['x-api-key']) tokenHeaders['x-api-key'] = headers['x-api-key']

        let retryAttempts = 0
        while (retryAttempts < 2) {
          retryAttempts += 1
          const refreshedToken = await this.fetchAntiforgeryToken(tokenHeaders)
          if (!refreshedToken) break

          headers['X-XSRF-TOKEN'] = refreshedToken
          const retryConfig: RequestInit = {
            ...config,
            headers,
          }

          try {
            resp = await fetch(url, retryConfig)
          } catch (err) {
            logger.error('[ApiService] Network error during CSRF retry', err)
            throw new Error('Network error')
          }

          if (resp.status === 401) {
            sessionTokenManager.clearToken()
            this.antiforgeryToken = null
            this.antiforgeryTokenSession = null
            this.tokenReadyPromise = null
            throw Object.assign(new Error('Unauthorized'), { status: 401 })
          }

          if (resp.status === 429) {
            const body = await resp.json().catch(() => ({}))
            const retryAfter =
              body?.retryAfterSeconds ?? parseInt(resp.headers.get('Retry-After') || '0')
            const err: ErrorWithStatus = new Error('Too many requests')
            err.status = 429
            err.retryAfter = retryAfter
            throw err
          }

          if (resp.ok) {
            break
          }

          if (resp.status !== 400) {
            break
          }

          text = await resp.text().catch(() => '')
          if (!/csrf|xsrf|antiforgery/i.test(text)) {
            break
          }
        }

        if (!resp.ok) {
          const err: ErrorWithStatus = new Error(`API error: ${resp.status} ${text}`)
          err.status = resp.status
          err.body = text
          throw err
        }
      } else {
        const err: ErrorWithStatus = new Error(`API error: ${resp.status} ${text}`)
        err.status = resp.status
        err.body = text
        throw err
      }
    }

    if (!resp.ok) {
      const text = await resp.text().catch(() => '')
      const err: ErrorWithStatus = new Error(`API error: ${resp.status} ${text}`)
      err.status = resp.status
      err.body = text
      throw err
    }

    // Try to parse JSON, fallback to text if not JSON
    const contentType = resp.headers.get('content-type') || ''
    if (contentType.includes('application/json')) {
      return await resp.json()
    } else if (contentType.startsWith('text/')) {
      return (await resp.text()) as unknown as T
    } else {
      return (await resp.blob()) as unknown as T
    }
  }

  private async refreshStartupConfigCache(): Promise<void> {
    resetStartupConfigCache()
    try {
      await getStartupConfigCached(0)
    } catch {
      // Best effort only; callers should not fail if refresh cannot complete.
    }
  }

  // Search API
  // Deprecated compatibility shim removed. Use `intelligentSearch`, `searchIndexers`, or `searchByApi`.

  async intelligentSearch(
    query: string,
    category?: string,
    signal?: AbortSignal,
  ): Promise<SearchResult[]> {
    const body: Record<string, unknown> = { mode: 'Simple', query }
    if (category) body['category'] = category
    const resp = await this.request<SearchResult[] | { results?: SearchResult[] } | null>(
      '/search',
      { method: 'POST', body: JSON.stringify(body), signal },
    )
    const results = Array.isArray(resp) ? resp : (resp?.results ?? [])
    return results
  }

  async searchIndexers(
    query: string,
    category?: string,
    sortBy?: SearchSortBy,
    sortDirection?: SearchSortDirection,
  ): Promise<SearchResult[]> {
    const params = new URLSearchParams({ query })
    if (category) params.append('category', category)
    if (sortBy) params.append('sortBy', sortBy)
    if (sortDirection) params.append('sortDirection', sortDirection)

    return this.request<SearchResult[]>(`/search/indexers?${params}`)
  }

  async searchByApi(
    apiId: string,
    query: string,
    category?: string,
    opts?: {
      mamFilter?: string
      mamSearchInDescription?: boolean
      mamSearchInSeries?: boolean
      mamSearchInFilenames?: boolean
      mamLanguage?: string
      mamFreeleechWedge?: string
      mamEnrichResults?: boolean
      mamEnrichTopResults?: number
    },
  ): Promise<SearchResult[]> {
    const params = new URLSearchParams({ query })
    if (category) params.append('category', category)

    // Map MyAnonamouse frontend options to backend query params
    if (opts?.mamFilter) params.append('mamFilter', opts.mamFilter)
    if (opts?.mamSearchInDescription !== undefined)
      params.append('mamSearchInDescription', String(opts.mamSearchInDescription))
    if (opts?.mamSearchInSeries !== undefined)
      params.append('mamSearchInSeries', String(opts.mamSearchInSeries))
    if (opts?.mamSearchInFilenames !== undefined)
      params.append('mamSearchInFilenames', String(opts.mamSearchInFilenames))
    if (opts?.mamLanguage) params.append('mamLanguage', opts.mamLanguage)
    if (opts?.mamFreeleechWedge) params.append('mamFreeleechWedge', opts.mamFreeleechWedge)
    if (opts?.mamEnrichResults !== undefined)
      params.append('mamEnrichResults', String(opts.mamEnrichResults))
    if (opts?.mamEnrichTopResults !== undefined)
      params.append('mamEnrichTopResults', String(opts.mamEnrichTopResults))

    return this.request<SearchResult[]>(`/search/${apiId}?${params}`)
  }

  async testApiConnection(apiId: string): Promise<boolean> {
    return this.request<boolean>(`/search/test/${apiId}`, { method: 'POST' })
  }

  // Audible catalog API
  async searchAudible(
    query: string,
    page: number = 1,
    limit: number = 50,
    region: string = 'us',
    language?: string,
  ): Promise<AudibleSearchResponse> {
    const params = new URLSearchParams({ query, page: String(page), limit: String(limit), region })
    if (language) params.append('language', language)
    return this.request<AudibleSearchResponse>(`/search/audible?${params}`)
  }

  // Audible series helpers (proxied through backend)
  async searchAudibleSeries(
    name: string,
    region: string = 'us',
  ): Promise<AudibleSeriesSearchItem[]> {
    const params = new URLSearchParams({ name, region })
    return this.request<AudibleSeriesSearchItem[]>(`/search/audible/series?${params}`)
  }

  async getAudibleSeriesBooks(seriesAsin: string, region: string = 'us'): Promise<unknown> {
    const params = new URLSearchParams({ region })
    return this.request<unknown>(
      `/search/audible/series/books/${encodeURIComponent(seriesAsin)}?${params}`,
    )
  }

  async searchAudibleByTitleAndAuthor(
    title: string,
    author: string,
    page: number = 1,
    limit: number = 50,
    region: string = 'us',
    language?: string,
  ): Promise<AudibleSearchResponse> {
    // Use unified POST /search in Advanced mode to route author/title flows to Audible
    const body: Record<string, unknown> = { mode: 'Advanced', title, author, page, limit, region }
    if (language) (body as Record<string, unknown>).language = language
    const resp = await this.request<AudibleSearchResponse | null>('/search', {
      method: 'POST',
      body: JSON.stringify(body),
    })
    return resp ?? { totalResults: 0, results: [] }
  }

  async getAuthorLookup(
    name: string,
    region: string = 'us',
    asin?: string,
    refresh: boolean = false,
  ): Promise<AuthorLookupResponse | null> {
    try {
      if (refresh) {
        return await this.request<AuthorLookupResponse>('/metadata/author/refresh', {
          method: 'POST',
          body: JSON.stringify({ name, region, asin }),
        })
      }

      const params = new URLSearchParams({ name, region })
      if (asin) params.append('asin', asin)
      return await this.request<AuthorLookupResponse>(`/metadata/author?${params.toString()}`)
    } catch {
      return null
    }
  }

  // ---- Suggestions -----------------------------------------------------------

  /** Never touches the network server-side: it reads cached catalogs only. */
  async getSuggestions(): Promise<SuggestionSnapshot> {
    return this.request<SuggestionSnapshot>('/suggestions')
  }

  async getSuggestionRefreshStatus(): Promise<SuggestionRefreshStatus> {
    return this.request<SuggestionRefreshStatus>('/suggestions/refresh')
  }

  /** Stop offering a book; returns the key it is ignored under. */
  async ignoreSuggestion(book: {
    asin?: string
    title: string
    authors?: string[]
  }): Promise<{ key: string }> {
    return this.request<{ key: string }>('/suggestions/ignore', {
      method: 'POST',
      body: JSON.stringify(book),
    })
  }

  async restoreSuggestion(key: string): Promise<void> {
    await this.request<void>(`/suggestions/ignore/${encodeURIComponent(key)}`, {
      method: 'DELETE',
    })
  }

  /** Starts fetching missing/stale catalogs in the background; 409 when already running. */
  async refreshSuggestions(): Promise<SuggestionRefreshStatus> {
    return this.request<SuggestionRefreshStatus>('/suggestions/refresh', { method: 'POST' })
  }

  // ---- Auto-grab ---------------------------------------------------------------

  async getAutoGrabSettings(): Promise<AutoGrabSettings> {
    return this.request<AutoGrabSettings>('/autograb/settings')
  }

  async saveAutoGrabSettings(settings: AutoGrabSettings): Promise<AutoGrabSettings> {
    return this.request<AutoGrabSettings>('/autograb/settings', {
      method: 'PUT',
      body: JSON.stringify(settings),
    })
  }

  /** What a run would add right now. Adds nothing. */
  async getAutoGrabPreview(): Promise<AutoGrabPlan> {
    return this.request<AutoGrabPlan>('/autograb/preview')
  }

  /**
   * What the acquisition pipeline is doing, and what is holding it back.
   *
   * Read on a cadence by the queue tab. Cheap: it reads the stored checks and the
   * budgets, and spends no allowance of any kind to answer.
   */
  async getAcquisitionQueue(): Promise<AcquisitionQueue> {
    return this.request<AcquisitionQueue>('/autograb/queue')
  }

  /**
   * Which index has been asked about how many releases, and what each said. Reads the
   * stored record only: nothing is asked of any index to answer it.
   */
  async getIndexCoverage(): Promise<IndexCoverage[]> {
    return this.request<IndexCoverage[]>('/autograb/indexes')
  }

  /** One page of a list's coming books, for the queue table's infinite scroll. */
  /** Changes how many abook.link posts may be thanked in any sixty minutes. */
  async setThankCeiling(perHour: number): Promise<void> {
    await this.request('/autograb/thanks', {
      method: 'PUT',
      body: JSON.stringify({ perHour }),
    })
  }

  /** One page of the queue, in the order the runners will take it. */
  async getAcquisitionQueueBooks(skip: number, take: number): Promise<AcquisitionQueuePage> {
    return this.request<AcquisitionQueuePage>(`/autograb/queue/books?skip=${skip}&take=${take}`)
  }

  async getAbookThankBudget(): Promise<AbookThankBudget> {
    return this.request<AbookThankBudget>('/autograb/thanks')
  }

  /** The index read from the operator's own news server: its server and how far it has read. */
  async getUsenetIndex(): Promise<UsenetIndexView> {
    return this.request<UsenetIndexView>('/usenet-index')
  }

  /**
   * Has the app take the server and login from the NZBGet it already sends to, into the own
   * index's row of the indexer list - making the row if there is none yet.
   */
  async copyNewsServerFromDownloadClient(): Promise<CopiedNewsServer> {
    return this.request<CopiedNewsServer>('/usenet-index/server/from-download-client', {
      method: 'POST',
    })
  }

  /** Signs in and measures the group, so reading all of it is not started blind. */
  async probeUsenetIndex(): Promise<UsenetIndexProbeResult> {
    return this.request<UsenetIndexProbeResult>('/usenet-index/probe', { method: 'POST' })
  }

  async setUsenetIndexing(enabled: boolean): Promise<UsenetIndexView> {
    return this.request<UsenetIndexView>('/usenet-index/indexing', {
      method: 'PUT',
      body: JSON.stringify({ enabled }),
    })
  }

  async getBackgroundTasks(): Promise<BackgroundTask[]> {
    return this.request<BackgroundTask[]>('/system/tasks')
  }

  async getJobPriorityOrder(): Promise<JobPriorityOrder> {
    return this.request<JobPriorityOrder>('/system/tasks/order')
  }

  async setJobPriorityOrder(jobs: string[]): Promise<{ saved: boolean; jobs: string[] }> {
    return this.request<{ saved: boolean; jobs: string[] }>('/system/tasks/order', {
      method: 'PUT',
      body: JSON.stringify({ jobs }),
    })
  }

  async getWorkLanes(): Promise<WorkLane[]> {
    return this.request<WorkLane[]>('/system/tasks/lanes')
  }

  async runBackgroundTask(name: string): Promise<{ woken: boolean; name: string }> {
    return this.request<{ woken: boolean; name: string }>(
      `/system/tasks/${encodeURIComponent(name)}/run`,
      { method: 'POST' },
    )
  }

  /** Wakes the queue so a list just changed is looked at without waiting its turn. */
  async wakeQueue(): Promise<{ woken: boolean; message: string }> {
    return this.request<{ woken: boolean; message: string }>('/autograb/run', { method: 'POST' })
  }

  // ---- Discover --------------------------------------------------------------

  /** Cached rows only; a refresh is what goes to Audible or the forum. */
  async getDiscover(source: DiscoverSource): Promise<DiscoverFeed> {
    return this.request<DiscoverFeed>(`/discover/${source}`)
  }

  /** How many books each discovery tab holds, for the badges on their buttons. */
  async getDiscoverCounts(): Promise<DiscoverCounts[]> {
    return this.request<DiscoverCounts[]>('/discover/counts')
  }

  /** Reads the source's own index of sections, cached server-side for a few minutes. */
  async getDiscoverSections(source: DiscoverSource): Promise<DiscoverSectionCatalog> {
    return this.request<DiscoverSectionCatalog>(`/discover/${source}/sections`)
  }

  async saveDiscoverSections(
    source: DiscoverSource,
    selection: { sections?: DiscoverSelectedSection[]; pagesPerSection?: number },
  ): Promise<DiscoverSelection> {
    return this.request<DiscoverSelection>(`/discover/${source}/sections`, {
      method: 'PUT',
      body: JSON.stringify(selection),
    })
  }

  async getDiscoverRefreshStatus(source: DiscoverSource): Promise<DiscoverRefreshStatus> {
    return this.request<DiscoverRefreshStatus>(`/discover/${source}/refresh`)
  }

  /** Re-reads the head of every followed section; 409 when a fetch is already running. */
  async refreshDiscover(source: DiscoverSource): Promise<DiscoverRefreshStatus> {
    return this.request<DiscoverRefreshStatus>(`/discover/${source}/refresh`, { method: 'POST' })
  }

  /** Reads one more page of every followed section. */
  async loadMoreDiscover(source: DiscoverSource): Promise<DiscoverRefreshStatus> {
    return this.request<DiscoverRefreshStatus>(`/discover/${source}/more`, { method: 'POST' })
  }

  async getAuthorCatalog(
    name: string,
    region: string = 'us',
    refresh: boolean = false,
  ): Promise<AuthorCatalogResponse | null> {
    try {
      if (refresh) {
        return await this.request<AuthorCatalogResponse>('/metadata/author/books/refresh', {
          method: 'POST',
          body: JSON.stringify({ name, region, limit: 250 }),
        })
      }

      const params = new URLSearchParams({ name, region })
      return await this.request<AuthorCatalogResponse>(
        `/metadata/author/books?${params.toString()}`,
      )
    } catch {
      return null
    }
  }

  async getSeriesLookup(
    name: string,
    region: string = 'us',
    asin?: string,
    refresh: boolean = false,
  ): Promise<SeriesLookupResponse | null> {
    try {
      if (refresh) {
        return await this.request<SeriesLookupResponse>('/metadata/series/refresh', {
          method: 'POST',
          body: JSON.stringify({ name, region, asin }),
        })
      }

      const params = new URLSearchParams({ name, region })
      if (asin) params.append('asin', asin)
      return await this.request<SeriesLookupResponse>(`/metadata/series?${params.toString()}`)
    } catch (err) {
      // Null means Audible has no such series; anything else propagates so the caller can
      // keep treating the series as possibly-Audible-backed.
      if (isNotFoundError(err)) return null
      throw err
    }
  }

  async getSeriesCatalog(
    name: string,
    region: string = 'us',
    refresh: boolean = false,
  ): Promise<SeriesCatalogResponse | null> {
    try {
      if (refresh) {
        return await this.request<SeriesCatalogResponse>('/metadata/series/books/refresh', {
          method: 'POST',
          body: JSON.stringify({ name, region, limit: 250 }),
        })
      }

      const params = new URLSearchParams({ name, region })
      return await this.request<SeriesCatalogResponse>(
        `/metadata/series/books?${params.toString()}`,
      )
    } catch (err) {
      // Null means Audible has no catalog for this series name — the shape a library-only
      // series takes. Transient failures propagate rather than masquerading as that.
      if (isNotFoundError(err)) return null
      throw err
    }
  }

  /**
   * Every monitored author. The calendar reads this to tell "nothing announced"
   * apart from "the monitor has been failing".
   */
  async getMonitoredAuthors(): Promise<MonitoredAuthor[]> {
    return this.request<MonitoredAuthor[]>('/authors/monitoring')
  }

  async getAuthorMonitoringStatus(
    name: string,
    region: string = 'us',
    language: string = 'all',
  ): Promise<AuthorMonitoringStatusResponse> {
    const params = new URLSearchParams({ name, region, language })
    return this.request<AuthorMonitoringStatusResponse>(
      `/authors/monitoring/status?${params.toString()}`,
    )
  }

  async monitorAuthor(payload: {
    name: string
    asin?: string
    region?: string
    language?: string
  }): Promise<MonitorAuthorResponse> {
    return this.request<MonitorAuthorResponse>('/authors/monitoring', {
      method: 'POST',
      body: JSON.stringify(payload),
    })
  }

  async unmonitorAuthor(id: number): Promise<{ message: string }> {
    return this.request<{ message: string }>(`/authors/monitoring/${id}`, {
      method: 'DELETE',
    })
  }

  /** Every monitored series. See {@link getMonitoredAuthors}. */
  async getMonitoredSeries(): Promise<MonitoredSeries[]> {
    return this.request<MonitoredSeries[]>('/series/monitoring')
  }

  async getSeriesMonitoringStatus(
    name: string,
    region: string = 'us',
    language: string = 'all',
  ): Promise<SeriesMonitoringStatusResponse> {
    const params = new URLSearchParams({ name, region, language })
    return this.request<SeriesMonitoringStatusResponse>(
      `/series/monitoring/status?${params.toString()}`,
    )
  }

  async monitorSeries(payload: {
    name: string
    asin?: string
    region?: string
    language?: string
  }): Promise<MonitorSeriesResponse> {
    return this.request<MonitorSeriesResponse>('/series/monitoring', {
      method: 'POST',
      body: JSON.stringify(payload),
    })
  }

  async unmonitorSeries(id: number): Promise<{ message: string }> {
    return this.request<{ message: string }>(`/series/monitoring/${id}`, {
      method: 'DELETE',
    })
  }

  async searchByTitle(
    query: string,
    options?: RequestInit & { region?: string; language?: string },
  ): Promise<SearchResult[]> {
    const { region: explicitRegion, language, ...requestOptions } = options ?? {}
    const region = explicitRegion || (language ? getRegionFromLanguage(language) : 'us')
    const body: Record<string, unknown> = { mode: 'Simple', query, region }
    if (language) body.language = language
    const resp = await this.request<SearchResult[] | { results?: SearchResult[] } | null>(
      '/search',
      { method: 'POST', body: JSON.stringify(body), ...requestOptions },
    )
    // Backend returns either an array or an envelope { results: [...] } depending on mode.
    const results = Array.isArray(resp) ? resp : (resp?.results ?? [])
    return results
  }

  async advancedSearch(params: {
    title?: string
    author?: string
    isbn?: string
    series?: string
    asin?: string
    narrator?: string
    region?: string
    language?: string
    pagination?: { page?: number; limit?: number }
    cap?: number
  }): Promise<SearchResult[]> {
    const body: Record<string, unknown> = { mode: 'Advanced' }
    const hasAsin = !!params.asin
    if (params.title) (body as Record<string, unknown>).title = params.title
    // ASIN searches are exact identifier lookups; omit author to avoid
    // accidentally narrowing or perturbing identifier-based requests.
    if (params.author && !hasAsin) (body as Record<string, unknown>).author = params.author
    if (params.isbn) (body as Record<string, unknown>).isbn = params.isbn
    if (params.series) (body as Record<string, unknown>).series = params.series
    if (params.asin) (body as Record<string, unknown>).asin = params.asin
    if (params.narrator) (body as Record<string, unknown>).narrator = params.narrator
    const region =
      params.region || (params.language ? getRegionFromLanguage(params.language) : undefined)
    if (region) (body as Record<string, unknown>).region = region
    if (params.language) (body as Record<string, unknown>).language = params.language
    if (params.pagination) (body as Record<string, unknown>).pagination = params.pagination
    if (typeof params.cap === 'number') (body as Record<string, unknown>).cap = params.cap
    const resp = await this.request<SearchResult[] | { results?: SearchResult[] } | null>(
      '/search',
      { method: 'POST', body: JSON.stringify(body) },
    )
    let results = Array.isArray(resp) ? resp : (resp?.results ?? [])

    // If this is a series-based advanced search, apply additional client-side
    // filtering for non-author inputs (title/isbn/asin) and wait for images
    // to be cached before returning results so the UI doesn't flash placeholders.
    const isSeriesSearch = !!params.series
    if (isSeriesSearch) {
      try {
        // Client-side filtering: apply title/isbn/asin filters when provided.
        if (params.title) {
          const q = params.title.toLowerCase()
          results = (results as SearchResult[]).filter(
            (r: SearchResult) =>
              ((r.title || '') as string).toLowerCase().includes(q) ||
              ((r.album || '') as string).toLowerCase().includes(q),
          )
        }
        if (params.isbn) {
          const q = params.isbn.toLowerCase()
          results = (results as SearchResult[]).filter(
            (r: SearchResult) =>
              ((r.isbn || '') as string).toLowerCase() === q ||
              ((r.asin || '') as string).toLowerCase() === q,
          )
        }
        if (params.asin) {
          const q = params.asin.toLowerCase()
          results = (results as SearchResult[]).filter(
            (r: SearchResult) => ((r.asin || '') as string).toLowerCase() === q,
          )
        }

        // Wait for images to be cached (timeout after 10s) before returning.
        try {
          await this.waitForImagesCached(results, 10000)
        } catch {}
      } catch {}
    }

    return results
  }

  // Attempt to fetch each result's image to ensure the backend has cached it.
  // Returns when all images succeed or the overall timeout elapses.
  private async waitForImagesCached(
    results: SearchResult[],
    overallTimeoutMs: number = 10000,
  ): Promise<void> {
    if (!results || results.length === 0) return
    const asins = results.map((r) => (r.asin || '').toString()).filter(Boolean)
    if (asins.length === 0) return

    const start = Date.now()
    const perFetchTimeout = 5000

    const fetchWithTimeout = async (url: string, timeoutMs: number) => {
      const controller = new AbortController()
      const id = setTimeout(() => controller.abort(), timeoutMs)
      try {
        const resp = await fetch(url, {
          method: 'GET',
          credentials: 'include',
          signal: controller.signal,
        })
        clearTimeout(id)
        return resp.ok
      } catch {
        clearTimeout(id)
        return false
      }
    }

    const checks = asins.map(async (asin) => {
      const url = `${EFFECTIVE_API_BASE}/images/${encodeURIComponent(asin)}`
      // Try repeatedly until per-fetch timeout or overall timeout
      const deadline = Date.now() + Math.min(perFetchTimeout, overallTimeoutMs)
      while (Date.now() < deadline && Date.now() - start < overallTimeoutMs) {
        const ok = await fetchWithTimeout(url, 2000)
        if (ok) return
        // small backoff
        await new Promise((r) => setTimeout(r, 300))
      }
    })

    // Wait for all checks to complete or until overall timeout
    await Promise.race([
      Promise.all(checks),
      new Promise<void>((res) => setTimeout(res, overallTimeoutMs)),
    ])
  }

  // Downloads API
  async getDownloads(): Promise<Download[]> {
    return this.request<Download[]>('/downloads')
  }

  async getDownload(id: string): Promise<Download> {
    return this.request<Download>(`/downloads/${id}`)
  }

  async startDownload(searchResult: SearchResult, downloadClientId: string): Promise<string> {
    return this.request<string>('/downloads', {
      method: 'POST',
      body: JSON.stringify({ searchResult, downloadClientId }),
    })
  }

  async cancelDownload(id: string): Promise<boolean> {
    return this.request<boolean>(`/downloads/${id}`, { method: 'DELETE' })
  }

  async getCachedAnnounces(
    downloadId: string,
  ): Promise<{ downloadId: string; announces: string[] } | null> {
    return this.request<{ downloadId: string; announces: string[] } | null>(
      `/download/cached/${downloadId}/announces`,
    )
  }

  async getCachedTorrent(downloadId: string): Promise<{ blob: Blob; filename?: string } | null> {
    const url = `${EFFECTIVE_API_BASE}/download/cached/${downloadId}/torrent`
    const resp = await fetch(url, { method: 'GET', credentials: 'include' })
    if (!resp.ok) return null
    const contentDisposition = resp.headers.get('content-disposition') || ''
    let filename: string | undefined
    const match = /filename="?([^";]+)"?/.exec(contentDisposition)
    if (match) filename = match[1]
    const blob = await resp.blob()
    return { blob, filename }
  }

  async searchAndDownload(audiobookId: number): Promise<{
    success: boolean
    message?: string
    downloadId?: string
    indexerUsed?: string
    downloadClientUsed?: string
    searchResult?: SearchResult
  }> {
    return this.request<{
      success: boolean
      message?: string
      downloadId?: string
      indexerUsed?: string
      downloadClientUsed?: string
      searchResult?: SearchResult
    }>('/download/search-and-download', {
      method: 'POST',
      body: JSON.stringify({ audiobookId }),
    })
  }

  /** Parses one abook.link post without thanking it, so nothing public happens. */
  async getAbookTopic(topicId: number, site: AbookSite = 'old'): Promise<AbookTopic> {
    return this.request<AbookTopic>(`/abook/topic/${topicId}${abookSiteQuery(site)}`)
  }

  /**
   * Sends one abook.link post as the download for a library book. The post is thanked
   * (publicly) and resolved to an NZB on the server, exactly as for a search result.
   */
  async sendAbookTopic(
    topicId: number,
    audiobookId: number,
    site: AbookSite = 'old',
  ): Promise<{ downloadId: string }> {
    return this.request<{ downloadId: string }>(
      `/abook/topic/${topicId}/send${abookSiteQuery(site)}`,
      {
        method: 'POST',
        body: JSON.stringify({ audiobookId }),
      },
    )
  }

  async sendToDownloadClient(
    searchResult: SearchResult,
    downloadClientId?: string,
    audiobookId?: number,
  ): Promise<{
    downloadId: string
    message: string
  }> {
    if (!searchResult.downloadReference) {
      throw new Error(
        'This search result has expired or is not downloadable. Run the search again.',
      )
    }

    return this.request<{
      downloadId: string
      message: string
    }>('/download/send', {
      method: 'POST',
      body: JSON.stringify({
        downloadReference: searchResult.downloadReference,
        downloadClientId,
        audiobookId,
      }),
    })
  }

  // Download Queue API
  async getQueue(): Promise<QueueSnapshot> {
    const response = await this.request<QueueSnapshot | QueueItem[]>('/download/queue')
    return normalizeQueueSnapshot(response)
  }

  async getNzbKingStatus(): Promise<NzbKingStatus> {
    return this.request<NzbKingStatus>('/abook/nzbking-status')
  }

  async getNzbKingLedger(limit = 25): Promise<NzbKingLedger> {
    return this.request<NzbKingLedger>(`/abook/nzbking-ledger?limit=${limit}`)
  }

  async diagnoseAbookLogin(): Promise<Record<string, string>> {
    return this.request<Record<string, string>>('/abook/diagnose-login')
  }

  async retryImport(downloadId: string): Promise<void> {
    await this.request(`/downloads/${downloadId}/retry-import`, { method: 'POST' })
  }

  async removeFromQueue(
    downloadId: string,
    downloadClientId?: string,
  ): Promise<{ message: string }> {
    const params = downloadClientId ? `?downloadClientId=${downloadClientId}` : ''
    return this.request<{ message: string }>(`/download/queue/${downloadId}${params}`, {
      method: 'DELETE',
    })
  }

  // API Configuration
  async getApiConfigurations(): Promise<ApiConfiguration[]> {
    return this.request<ApiConfiguration[]>('/configuration/apis')
  }

  async getApiConfiguration(id: string): Promise<ApiConfiguration> {
    return this.request<ApiConfiguration>(`/configuration/apis/${id}`)
  }

  async saveApiConfiguration(config: ApiConfiguration): Promise<string> {
    return this.request<string>('/configuration/apis', {
      method: 'POST',
      body: JSON.stringify(config),
    })
  }

  async deleteApiConfiguration(id: string): Promise<boolean> {
    return this.request<boolean>(`/configuration/apis/${id}`, { method: 'DELETE' })
  }

  // Download Clients
  async getDownloadClientConfigurations(): Promise<DownloadClientConfiguration[]> {
    return this.request<DownloadClientConfiguration[]>('/download-clients')
  }

  async getDownloadClientConfiguration(id: string): Promise<DownloadClientConfiguration> {
    return this.request<DownloadClientConfiguration>(`/download-clients/${id}`)
  }

  async saveDownloadClientConfiguration(config: DownloadClientConfiguration): Promise<string> {
    return this.request<string>('/download-clients', {
      method: 'POST',
      body: JSON.stringify(config),
    })
  }

  async deleteDownloadClientConfiguration(id: string): Promise<boolean> {
    return this.request<boolean>(`/download-clients/${id}`, { method: 'DELETE' })
  }

  async testDownloadClient(
    config: Partial<DownloadClientConfiguration>,
  ): Promise<{ success: boolean; message: string; client?: DownloadClientConfiguration }> {
    return this.request<{
      success: boolean
      message: string
      client?: DownloadClientConfiguration
    }>('/download-clients/test', {
      method: 'POST',
      body: JSON.stringify(config),
    })
  }

  async testNotification(
    trigger?: string,
    data?: Record<string, unknown>,
    webhookId?: string,
    webhookUrl?: string,
  ): Promise<{ success: boolean; message: string }> {
    // If trigger and data are provided, use the new diagnostics endpoint
    if (trigger && data) {
      return this.request<{ success: boolean; message: string }>('/diagnostics/test-notification', {
        method: 'POST',
        body: JSON.stringify({ trigger, data, webhookId, webhookUrl }),
      })
    }
    // Otherwise send a test notification using the saved notification settings.
    return this.request<{ success: boolean; message: string }>('/notifications/test', {
      method: 'POST',
    })
  }

  // Application Settings
  async getApplicationSettings(): Promise<ApplicationSettings> {
    return this.request<ApplicationSettings>('/configuration/settings')
  }

  /**
   * Replace the books page's saved custom filters.
   *
   * Its own endpoint rather than a settings save: the settings object carries an
   * optimistic-concurrency version, so creating a filter would be rejected whenever
   * anything else had touched settings since the page loaded. A UI preference should
   * not conflict with unrelated configuration.
   */
  async saveLibraryCustomFilters(filters: unknown[]): Promise<{ saved: boolean }> {
    return this.request<{ saved: boolean }>('/configuration/library-filters', {
      method: 'POST',
      body: JSON.stringify(filters),
    })
  }

  async saveApplicationSettings(settings: ApplicationSettings): Promise<ApplicationSettings> {
    // Delegate CSRF handling to request(); it will fetch/attach a fresh token and
    // wait for any login-related tokenReadyPromise if necessary. Avoid manually
    // calling fetchAntiforgeryToken here because that can return a stale anonymous
    // token and override the cached value.
    return this.request<ApplicationSettings>('/configuration/settings', {
      method: 'POST',
      body: JSON.stringify(settings),
    })
  }

  /** Rewrite the library's stored author names through the saved alias setting. */
  async applyAuthorAliases(): Promise<{ booksChanged: number; booksScanned: number }> {
    return this.request<{ booksChanged: number; booksScanned: number }>(
      '/configuration/author-aliases/apply',
      { method: 'POST' },
    )
  }

  async getProwlarrImportSettings(): Promise<ProwlarrImportConnectionSettings> {
    return this.request<ProwlarrImportConnectionSettings>('/configuration/prowlarr-import')
  }

  // Root Folders
  async getRootFolders(): Promise<RootFolder[]> {
    return this.request<RootFolder[]>('/rootfolders')
  }

  async createRootFolder(root: {
    name: string
    path: string
    isDefault?: boolean
    caseSensitivityMode?: 'Auto' | 'Sensitive' | 'Insensitive'
  }): Promise<RootFolder> {
    return this.request<RootFolder>('/rootfolders', { method: 'POST', body: JSON.stringify(root) })
  }

  async updateRootFolder(
    id: number,
    root: {
      id: number
      name: string
      path: string
      isDefault?: boolean
      caseSensitivityMode?: 'Auto' | 'Sensitive' | 'Insensitive'
    },
  ): Promise<RootFolder> {
    return this.request<RootFolder>(`/rootfolders/${id}`, {
      method: 'PATCH',
      body: JSON.stringify({
        name: root.name,
        isDefault: root.isDefault === true,
        caseSensitivityMode: root.caseSensitivityMode ?? 'Auto',
      }),
    })
  }

  async changeRootFolderPath(
    id: number,
    request: {
      targetPath: string
      mode: 'relocate' | 'metadataOnly'
      deleteEmptySource: boolean
      desiredName: string
      desiredIsDefault: boolean
      targetCaseSensitivityMode: 'Auto' | 'Sensitive' | 'Insensitive'
      expectedCurrentPath: string
    },
  ): Promise<import('@/types').RootFolderPathChangeResult> {
    return this.request<import('@/types').RootFolderPathChangeResult>(
      `/rootfolders/${id}/path-changes`,
      { method: 'POST', body: JSON.stringify(request) },
    )
  }

  async confirmRootFolder(
    id: number,
    expectedCurrentPath: string,
    confirmationToken: string,
  ): Promise<RootFolder> {
    return this.request<RootFolder>(`/rootfolders/${id}/confirm-current-folder`, {
      method: 'POST',
      body: JSON.stringify({ expectedCurrentPath, confirmationToken }),
    })
  }

  async getRootFolderMetadataRepairDetails(
    relocationId: string,
    audiobookId: number,
  ): Promise<import('@/types').RootFolderMetadataRepairDetails> {
    return this.request<import('@/types').RootFolderMetadataRepairDetails>(
      `/rootfolder-relocations/${relocationId}/skipped/${audiobookId}`,
    )
  }

  async removeRootFolderMetadataRepairFile(
    relocationId: string,
    audiobookId: number,
    audiobookFileId: number,
  ): Promise<import('@/types').RootFolderMetadataRepairDetails> {
    return this.request<import('@/types').RootFolderMetadataRepairDetails>(
      `/rootfolder-relocations/${relocationId}/skipped/${audiobookId}/files/${audiobookFileId}`,
      { method: 'DELETE' },
    )
  }

  async abandonUnpublishedRootFolderRelocation(
    relocationId: string,
  ): Promise<import('@/types').RootFolderPathChangeResult> {
    return this.request<import('@/types').RootFolderPathChangeResult>(
      `/rootfolder-relocations/${relocationId}/abandon-unpublished`,
      { method: 'POST' },
    )
  }

  async retryRootFolderRelocation(
    relocationId: string,
  ): Promise<import('@/types').RootFolderPathChangeResult> {
    return this.request<import('@/types').RootFolderPathChangeResult>(
      `/rootfolder-relocations/${relocationId}/retry`,
      { method: 'POST' },
    )
  }

  async deleteRootFolder(id: number, reassignTo?: number): Promise<{ message?: string }> {
    const qs = reassignTo ? `?reassignTo=${reassignTo}` : ''
    return this.request<{ message?: string }>(`/rootfolders/${id}${qs}`, { method: 'DELETE' })
  }

  /**
   * Reads the metadata an audiobook file carries inside it (tags plus embedded cover
   * art), for a book no metadata provider can match. The result is the same shape
   * addToLibrary accepts, so it can be edited and submitted unchanged.
   */
  async getEmbeddedFileMetadata(rootFolderId: number, path: string): Promise<AudibleBookMetadata> {
    const response = await this.request<{ metadata: AudibleBookMetadata }>(
      `/rootfolders/${rootFolderId}/embedded-metadata`,
      { method: 'POST', body: JSON.stringify({ path }) },
    )
    return response.metadata
  }

  /**
   * URL an <audio> element can load to play a file from inside a root folder.
   *
   * This is a URL rather than a fetch because the player needs the browser to issue
   * its own range requests as it decodes and seeks. It stays same-origin so the
   * session cookie rides along; an <audio> tag cannot send the X-Api-Key header.
   */
  buildAudioPreviewUrl(rootFolderId: number, path: string): string {
    return `${API_BASE_URL}/rootfolders/${rootFolderId}/audio-preview?path=${encodeURIComponent(path)}`
  }

  async scanUnmatchedFiles(rootFolderId: number): Promise<{ jobId: string }> {
    return this.request<{ jobId: string }>(`/rootfolders/${rootFolderId}/scan-unmatched`, {
      method: 'POST',
    })
  }

  async getUnmatchedResults(jobId: string): Promise<UnmatchedFilesResponse> {
    return this.request<UnmatchedFilesResponse>(`/rootfolders/unmatched-results/${jobId}`)
  }

  async getSavedUnmatchedFiles(rootFolderId: number): Promise<SavedUnmatchedResponse> {
    return this.request<SavedUnmatchedResponse>(`/rootfolders/${rootFolderId}/unmatched`)
  }

  // ─── Found books ───────────────────────────────────────────────────────────

  async getFoundBooks(state?: string): Promise<FoundBooksResponse> {
    const query = state ? `?state=${encodeURIComponent(state)}` : ''
    return this.request<FoundBooksResponse>(`/found${query}`)
  }

  async getFoundWatchFolders(): Promise<FoundBookWatchFolders> {
    return this.request<FoundBookWatchFolders>('/found/watch-folders')
  }

  async scanFoundBooks(): Promise<{ scanning: boolean }> {
    return this.request<{ scanning: boolean }>('/found/scan', { method: 'POST' })
  }

  async foundBookDecision(
    id: number,
    decision: 'ignore' | 'restore' | 'discard',
  ): Promise<FoundBookDecisionResponse> {
    return this.request<FoundBookDecisionResponse>(`/found/${id}/${decision}`, { method: 'POST' })
  }

  async setFoundBookMatch(
    id: number,
    match: {
      asin?: string | null
      title?: string | null
      author?: string | null
      source?: string | null
      imageUrl?: string | null
      confidence?: number | null
      runtimeSeconds?: number | null
      narrators?: string[]
      region?: string | null
    },
  ): Promise<FoundBook> {
    return this.request<FoundBook>(`/found/${id}/match`, {
      method: 'PUT',
      body: JSON.stringify(match),
    })
  }

  async clearFoundBookMatch(id: number): Promise<FoundBook> {
    return this.request<FoundBook>(`/found/${id}/match`, { method: 'DELETE' })
  }

  async listenFoundBook(id: number): Promise<FoundBookListenResponse> {
    return this.request<FoundBookListenResponse>(`/found/${id}/listen`, { method: 'POST' })
  }

  buildFoundBookAudioUrl(id: number, index: number): string {
    return `${API_BASE_URL}/found/${id}/audio?index=${index}`
  }

  /**
   * Queue the import server-side: the worker adds or reuses the record, moves the
   * files and finishes the row, and puts it back with the reason if anything fails.
   * 202 when queued; a refusal that leaves the row untouched is a 409 carrying the
   * same shape, which surfaces here as an error whose body holds `error`.
   */
  async importFoundBook(
    id: number,
    request: {
      asin?: string | null
      rootFolderPath?: string | null
      monitored: boolean
      separateBook: boolean
    },
  ): Promise<FoundBookImportResponse> {
    return this.request<FoundBookImportResponse>(`/found/${id}/import`, {
      method: 'POST',
      body: JSON.stringify(request),
    })
  }

  // Discord integration helpers
  async getDiscordStatus(): Promise<{
    success: boolean
    installed?: boolean | null
    guildId?: string
    botInfo?: unknown
    message?: string
  }> {
    return this.request<{
      success: boolean
      installed?: boolean | null
      guildId?: string
      botInfo?: unknown
      message?: string
    }>('/discord/status')
  }

  async registerDiscordCommands(): Promise<{ success: boolean; message?: string; body?: unknown }> {
    return this.request<{ success: boolean; message?: string; body?: unknown }>(
      '/discord/register-commands',
      { method: 'POST' },
    )
  }

  async startDiscordBot(): Promise<{ success: boolean; message: string; status?: string }> {
    return this.request<{ success: boolean; message: string; status?: string }>(
      '/discord/start-bot',
      { method: 'POST' },
    )
  }

  async stopDiscordBot(): Promise<{ success: boolean; message: string; status?: string }> {
    return this.request<{ success: boolean; message: string; status?: string }>(
      '/discord/stop-bot',
      { method: 'POST' },
    )
  }

  async getDiscordBotStatus(): Promise<{ success: boolean; status: string; isRunning: boolean }> {
    return this.request<{ success: boolean; status: string; isRunning: boolean }>(
      '/discord/bot-status',
    )
  }

  // Startup configuration (read + write) — backend exposes under /configuration/startupconfig
  async getBootstrapConfig(): Promise<import('@/types').StartupConfigDto> {
    const resp = await fetch(`${API_BASE_URL}/configuration/bootstrap`, {
      method: 'GET',
      credentials: 'include',
    })
    if (!resp.ok) {
      const body = await resp.text().catch(() => '')
      const err: ErrorWithStatus = new Error(`Failed to fetch bootstrap config: ${resp.status}`)
      err.status = resp.status
      err.body = body
      throw err
    }
    const config = await resp.json()
    applyApiVersionFromStartupConfig(config)
    return config
  }

  // Startup configuration (read + write) — backend exposes under /configuration/startupconfig
  async getStartupConfig(): Promise<import('@/types').StartupConfig> {
    const resp = await fetch(`${API_BASE_URL}/configuration/startupconfig`, {
      method: 'GET',
      credentials: 'include',
    })
    if (!resp.ok) {
      const body = await resp.text().catch(() => '')
      const err: ErrorWithStatus = new Error(`Failed to fetch startup config: ${resp.status}`)
      err.status = resp.status
      err.body = body
      throw err
    }
    const config = await resp.json()
    applyApiVersionFromStartupConfig(config)
    return config
  }

  async getApiKey(): Promise<{ apiKey: string }> {
    return this.request<{ apiKey: string }>('/configuration/apikey')
  }

  /**
   * Save the startup configuration to the backend.
   * @param config The StartupConfig object to save
   */
  async saveStartupConfig(
    config: import('@/types').StartupConfig,
  ): Promise<{ success: boolean; message?: string }> {
    const result = await this.request<{ success: boolean; message?: string }>(
      '/configuration/startupconfig',
      {
        method: 'POST',
        body: JSON.stringify(config),
      },
    )
    await this.refreshStartupConfigCache()
    return result
  }

  // Regenerate server-side API key. Returns the new API key in the response.
  async regenerateApiKey(): Promise<{ apiKey: string }> {
    const res = await this.request<{ apiKey: string }>('/configuration/apikey/regenerate', {
      method: 'POST',
    })
    // After regenerating the API key, ensure antiforgery token is issued for
    // the (potentially) updated authentication state so subsequent unsafe
    // requests use the correct token bound to the current auth principal.
    try {
      await this.ensureAntiforgeryForCurrentAuth()
    } catch {}
    return res
  }

  // Generate initial API key for first-time setup. Returns the new API key in the response.
  async generateInitialApiKey(): Promise<{ apiKey: string; message?: string }> {
    const res = await this.request<{ apiKey: string; message?: string }>(
      '/configuration/apikey/generate-initial',
      { method: 'POST' },
    )
    try {
      await this.ensureAntiforgeryForCurrentAuth()
    } catch {}
    return res
  }

  // ISBN -> ASIN lookup
  async getAsinFromIsbn(
    isbn: string,
  ): Promise<{ success: boolean; asin?: string; error?: string }> {
    return this.request<{ success: boolean; asin?: string; error?: string }>(
      `/metadata/asin-from-isbn/${encodeURIComponent(isbn)}`,
    )
  }

  // Audible Metadata API
  async getAudibleMetadata<T>(asin: string, region: string = 'us'): Promise<T> {
    const params = new URLSearchParams()
    if (region) params.append('region', region)
    const query = params.toString()
    return this.request<T>(`/metadata/${asin}${query ? `?${query}` : ''}`)
  }

  // Library API
  async getLibrary(): Promise<Audiobook[]> {
    return this.request<Audiobook[]>('/library')
  }

  private normalizeMetadataForApi(
    metadata: AudibleBookMetadata,
  ): Omit<AudibleBookMetadata, 'isbn'> & { isbn?: string[] } {
    const rawIsbn = (metadata as unknown as { isbn?: unknown }).isbn
    const normalizedIsbn = Array.isArray(rawIsbn)
      ? rawIsbn
          .map((v) => (typeof v === 'string' ? v.trim() : String(v ?? '').trim()))
          .filter((v) => v.length > 0)
      : typeof rawIsbn === 'string' && rawIsbn.trim().length > 0
        ? [rawIsbn.trim()]
        : []

    const normalized: Omit<AudibleBookMetadata, 'isbn'> & { isbn?: string[] } = {
      ...(metadata as Omit<AudibleBookMetadata, 'isbn'>),
    }

    if (normalizedIsbn.length > 0) {
      normalized.isbn = normalizedIsbn
    } else {
      delete (normalized as Record<string, unknown>).isbn
    }

    return normalized
  }

  async addToLibrary(
    metadata: AudibleBookMetadata,
    options?: {
      monitored?: boolean
      qualityProfileId?: number
      autoSearch?: boolean
      searchResult?: SearchResult
      destinationPath?: string
      allowDuplicateEdition?: boolean
    },
  ): Promise<{ message: string; audiobook: Audiobook }> {
    const normalizedMetadata = this.normalizeMetadataForApi(metadata)
    const sr = options?.searchResult
    const normalizedSearchResult = sr
      ? {
          ...sr,
          isbn: Array.isArray(sr.isbn) ? sr.isbn : sr.isbn ? [sr.isbn] : [],
        }
      : undefined
    const request = {
      metadata: normalizedMetadata,
      monitored: options?.monitored ?? true,
      qualityProfileId: options?.qualityProfileId,
      autoSearch: options?.autoSearch ?? false,
      searchResult: normalizedSearchResult,
      destinationPath: options?.destinationPath,
      allowDuplicateEdition: options?.allowDuplicateEdition ?? false,
    }
    return this.request<{ message: string; audiobook: Audiobook }>('/library/add', {
      method: 'POST',
      body: JSON.stringify(request),
    })
  }

  async previewLibraryPath(
    metadata: AudibleBookMetadata,
    destinationRoot?: string,
  ): Promise<{ fullPath: string; relativePath: string; root?: string }> {
    const normalizedMetadata = this.normalizeMetadataForApi(metadata)
    const body = { metadata: normalizedMetadata, destinationRoot }
    return this.request<{ fullPath: string; relativePath: string; root?: string }>(
      '/library/preview-path',
      {
        method: 'POST',
        body: JSON.stringify(body),
      },
    )
  }

  async getAudiobook(id: number): Promise<Audiobook> {
    return this.request<Audiobook>(`/library/${id}`)
  }

  async getAudiobookIdentifiers(
    id: number,
  ): Promise<{ audiobookId: number; identifiers: AudiobookExternalIdentifier[] }> {
    return this.request<{ audiobookId: number; identifiers: AudiobookExternalIdentifier[] }>(
      `/library/${id}/identifiers`,
    )
  }

  async updateAudiobookIdentifiers(
    id: number,
    identifiers: AudiobookExternalIdentifierInput[],
  ): Promise<{
    message: string
    audiobook: { id: number; asin?: string; isbn?: string[]; openLibraryId?: string }
    identifiers: AudiobookExternalIdentifier[]
  }> {
    return this.request<{
      message: string
      audiobook: { id: number; asin?: string; isbn?: string[]; openLibraryId?: string }
      identifiers: AudiobookExternalIdentifier[]
    }>(`/library/${id}/identifiers`, {
      method: 'PUT',
      body: JSON.stringify({ identifiers }),
    })
  }

  /**
   * Re-fetch this book's metadata from upstream and apply it.
   *
   * `keptFields` names the fields the book has pinned, which the rescan left alone. A
   * rescan that appears to have done nothing should say why before the operator goes
   * looking for a bug.
   */
  async rescanAudiobookMetadata(id: number): Promise<{
    message: string
    audiobookId: number
    source?: string
    asin?: string
    region?: string
    keptFields?: string[]
  }> {
    return this.request<{
      message: string
      audiobookId: number
      source?: string
      asin?: string
      region?: string
      keptFields?: string[]
    }>(`/library/${id}/rescan-metadata`, {
      method: 'POST',
    })
  }

  async scanAudiobook(
    id: number,
    path?: string,
  ): Promise<{
    message: string
    scannedPath?: string
    found: number
    created: number
    audiobook?: Audiobook
    jobId?: string
  }> {
    return this.request(`/library/${id}/scan`, {
      method: 'POST',
      body: JSON.stringify({ path }),
    })
  }

  async getScanJobStatus(jobId: string): Promise<{
    id: string
    audiobookId: number
    status: string
    error?: string
    enqueuedAt: string
    canRequeue: boolean
  }> {
    return this.request(`/library/scan/${encodeURIComponent(jobId)}`)
  }

  async updateAudiobook(
    id: number,
    audiobook: AudiobookUpdateRequest,
  ): Promise<{ message: string; audiobook: Audiobook }> {
    return this.request<{ message: string; audiobook: Audiobook }>(`/library/${id}`, {
      method: 'PUT',
      body: JSON.stringify(audiobook),
    })
  }

  async moveAudiobook(
    id: number,
    destinationPath: string,
    options?: { sourcePath?: string; moveFiles?: boolean; deleteEmptySource?: boolean },
  ): Promise<{ message: string; jobId?: string; target?: string }> {
    const body: Record<string, unknown> = { destinationPath }
    if (options?.sourcePath) (body as Record<string, unknown>).sourcePath = options.sourcePath
    if (options?.moveFiles !== undefined)
      (body as Record<string, unknown>).moveFiles = options.moveFiles
    if (options?.deleteEmptySource !== undefined)
      (body as Record<string, unknown>).deleteEmptySource = options.deleteEmptySource
    return this.request<{ message: string; jobId?: string; target?: string }>(
      `/library/${id}/move`,
      {
        method: 'POST',
        body: JSON.stringify(body),
      },
    )
  }

  async getActiveMoveJobs(): Promise<
    Array<{
      jobId: string
      audiobookId?: number
      status: string
      progress?: number
      phase?: string
      target?: string
      error?: string
      recoveryDisposition?: string
      canRetry?: boolean
    }>
  > {
    const jobs = await this.request<
      Array<{
        id: string
        audiobookId?: number
        status: string
        phase?: string
        progress?: number
        requestedPath?: string
        error?: string
        recoveryDisposition?: string
        canRetry?: boolean
      }>
    >('/library/move')

    return jobs.map((job) => ({
      jobId: job.id,
      audiobookId: job.audiobookId,
      status: job.status,
      progress: job.progress,
      phase: job.phase,
      target: job.requestedPath,
      error: job.error,
      recoveryDisposition: job.recoveryDisposition,
      canRetry: job.canRetry,
    }))
  }

  async getMoveJobStatus(jobId: string): Promise<{
    jobId: string
    audiobookId?: number
    status: string
    progress?: number
    phase?: string
    target?: string
    error?: string
    recoveryDisposition?: string
    canRetry?: boolean
  }> {
    const job = await this.request<{
      id: string
      audiobookId?: number
      status: string
      phase?: string
      progress?: number
      requestedPath?: string
      error?: string
      attemptCount?: number
      enqueuedAt?: string
      updatedAt?: string
      nextAttemptAt?: string
      recoveryDisposition?: string
      canRetry?: boolean
    }>('/library/move/' + encodeURIComponent(jobId))

    return {
      jobId: job.id,
      audiobookId: job.audiobookId,
      status: job.status,
      progress: job.progress,
      phase: job.phase,
      target: job.requestedPath,
      error: job.error,
      recoveryDisposition: job.recoveryDisposition,
      canRetry: job.canRetry,
    }
  }

  async getMoveRecoveryState(audiobookId: number): Promise<{
    hasUnresolvedMove: boolean
    disposition: string
    jobId?: string | null
    status?: string | null
    phase?: string | null
    requestedPath?: string | null
    error?: string | null
    canRetry: boolean
    blockingJobIds: string[]
  }> {
    return this.request(`/library/${audiobookId}/move/recovery`)
  }

  /** Queue a manual MP3-to-M4B conversion for one book. */
  async convertAudiobook(
    audiobookId: number,
  ): Promise<{ queued: boolean; jobId?: string; reason?: string }> {
    return this.request(`/conversion/audiobooks/${audiobookId}`, { method: 'POST' })
  }

  /**
   * Queue manual conversions for a set of books.
   *
   * One request rather than N, because the outcome that matters is the summary: a
   * selection made from the library routinely holds books that are already M4B or
   * already queued, and N separate calls would report that as N separate toasts.
   * The response is 200 even when nothing was queued - every book carries its own
   * outcome, so the status says nothing useful.
   */
  async convertAudiobooksBulk(audiobookIds: number[]): Promise<BulkConversionResponse> {
    return this.request<BulkConversionResponse>('/conversion/audiobooks/bulk', {
      method: 'POST',
      body: JSON.stringify({ audiobookIds }),
    })
  }

  /** Re-run a conversion that failed. */
  async retryConversion(
    jobId: string,
  ): Promise<{ queued: boolean; jobId?: string; reason?: string }> {
    return this.request(`/conversion/jobs/${encodeURIComponent(jobId)}/retry`, {
      method: 'POST',
    })
  }

  /** Stop a conversion that has not finished. */
  async cancelConversion(jobId: string): Promise<{ ok: boolean; reason?: string }> {
    return this.request(`/conversion/jobs/${encodeURIComponent(jobId)}/cancel`, {
      method: 'POST',
    })
  }

  /** Clear a finished conversion out of Activity. */
  async dismissConversion(jobId: string): Promise<{ ok: boolean; reason?: string }> {
    return this.request(`/conversion/jobs/${encodeURIComponent(jobId)}`, {
      method: 'DELETE',
    })
  }

  /**
   * Complete an interrupted organize that recovery parked, so the audiobook's files
   * can be changed again. Refuses unless the file at the destination is the one the
   * organize moved.
   */
  async repairOrganizeRecovery(
    audiobookId: number,
  ): Promise<{ repaired: boolean; reason?: string }> {
    return this.request(`/library/${audiobookId}/organize-recovery/repair`, {
      method: 'POST',
    })
  }

  /** Active conversions plus recently finished ones. */
  async getConversionJobs(): Promise<ConversionJobUpdate[]> {
    return this.request<ConversionJobUpdate[]>('/conversion/jobs')
  }

  /**
   * Every audio file in the library with the tags it actually carries, beside the ones
   * Listenarr would write.
   *
   * The whole table arrives in one response so the client can re-sort and re-filter
   * without a round trip. A cold load probes every file and takes seconds; afterwards
   * the server answers from a cache keyed on each file's size and modification time.
   *
   * `refresh` re-probes regardless, for the case where something outside Listenarr
   * rewrote tags in place without disturbing either.
   */
  async getLibraryTags(refresh = false, audiobookIds?: number[]): Promise<LibraryTagTable> {
    const params = new URLSearchParams()
    if (refresh) params.set('refresh', 'true')
    for (const id of audiobookIds ?? []) params.append('audiobookIds', String(id))
    const query = params.toString()
    return this.request<LibraryTagTable>(`/tagging/library${query ? `?${query}` : ''}`)
  }

  /**
   * Lock or unlock tags on files, so no write may touch them.
   *
   * Recorded against the file rather than remembered here, because the write a lock
   * mostly has to stop is the automatic one that runs on the next scan completion.
   * Returns every affected file's resulting lock set, keyed by file id.
   */
  async setTagLocks(
    fileIds: number[],
    tags: string[],
    locked: boolean,
  ): Promise<Record<string, string[]>> {
    const response = await this.request<{ ok: boolean; locks: Record<string, string[]> }>(
      '/tagging/locks',
      {
        method: 'POST',
        body: JSON.stringify({ fileIds, tags, locked }),
      },
    )
    return response.locks ?? {}
  }

  /**
   * Freeze or release the paths of files, so organizing may not move or rename them.
   *
   * Freezing one file's path also pins its book's folder: moving a folder moves
   * everything in it. Returns every affected file's resulting state, keyed by file id.
   */
  async setPathLocks(fileIds: number[], locked: boolean): Promise<Record<string, boolean>> {
    const response = await this.request<{ ok: boolean; locks: Record<string, boolean> }>(
      '/tagging/path-locks',
      {
        method: 'POST',
        body: JSON.stringify({ fileIds, locked }),
      },
    )
    return response.locks ?? {}
  }

  /**
   * URL an <audio> element can load to play a registered library file.
   *
   * A URL rather than a fetch because the player needs the browser to issue its own
   * range requests as it decodes and seeks. It stays same-origin so the session cookie
   * rides along; an <audio> tag cannot send the X-Api-Key header.
   */
  buildLibraryFileAudioUrl(fileId: number): string {
    return `${API_BASE_URL}/tagging/files/${fileId}/audio`
  }

  /**
   * Just one stretch of a file, cut server-side.
   *
   * The whole-file URL above can be seeked, but a player pointed at it still shows an
   * eight-hour scrubber for a ninety-second question. This returns only the stretch, so
   * the control reads 0:00 to 1:30 and the thing being judged is the thing being played.
   */
  buildLibraryFileClipUrl(fileId: number, startSeconds: number, seconds: number): string {
    const query = new URLSearchParams({
      startSeconds: Math.max(0, Math.floor(startSeconds)).toString(),
      seconds: Math.max(1, Math.round(seconds)).toString(),
    })
    return `${API_BASE_URL}/tagging/files/${fileId}/audio/clip?${query}`
  }

  /** The tags Listenarr can write, with their current mapping. */
  async getTagDefinitions(): Promise<TagDefinition[]> {
    return this.request<TagDefinition[]>('/tagging/tags')
  }

  /**
   * What writing tags to one book would change. Reads the files' real tags, writes
   * nothing and queues nothing.
   */
  async previewTags(audiobookId: number, tags?: string[]): Promise<TagPreview> {
    const query = tags?.length
      ? '?' + tags.map((tag) => `tags=${encodeURIComponent(tag)}`).join('&')
      : ''
    return this.request<TagPreview>(`/tagging/audiobooks/${audiobookId}/preview${query}`)
  }

  /**
   * Queue a tag write. Omit `tags` for every tag the mapping allows.
   *
   * `values` carries what the operator typed in the preview, replacing what those
   * tags' patterns would produce. Sending the values they actually saw — not just the
   * tag names — is what makes the write the diff they approved.
   */
  async writeTags(
    audiobookId: number,
    tags?: string[],
    values?: Record<string, string>,
    fileIds?: number[],
  ): Promise<{ queued: boolean; jobId?: string; reason?: string }> {
    return this.request(`/tagging/audiobooks/${audiobookId}`, {
      method: 'POST',
      body: JSON.stringify({
        tags: tags ?? null,
        values: values ?? null,
        // Null means every file of the book, which is what a book page asks for.
        fileIds: fileIds?.length ? fileIds : null,
      }),
    })
  }

  /** A book's chapters as its files carry them, with each file's verdict. Reads the files. */
  async getBookChapters(audiobookId: number): Promise<BookChapters> {
    return this.request<BookChapters>(`/tagging/audiobooks/${audiobookId}/chapters`)
  }

  /** What a chapter repair would write into each of a book's files. */
  async previewChapterRepair(
    audiobookId: number,
    fileIds?: number[],
  ): Promise<ChapterRepairPreview> {
    const query = fileIds?.length ? `?${fileIds.map((id) => `fileIds=${id}`).join('&')}` : ''
    return this.request<ChapterRepairPreview>(
      `/tagging/audiobooks/${audiobookId}/chapters/preview${query}`,
    )
  }

  /** Queue a chapter repair. Omit `fileIds` for every corrupt file of the book. */
  async repairChapters(
    audiobookId: number,
    fileIds?: number[],
  ): Promise<{ queued: boolean; jobId?: string; reason?: string }> {
    return this.request(`/tagging/audiobooks/${audiobookId}/chapters`, {
      method: 'POST',
      body: JSON.stringify({ fileIds: fileIds?.length ? fileIds : null }),
    })
  }

  /** Remove the file rows a scan could not find. Nothing on disk is touched. */
  async removeNotFoundFiles(
    audiobookId: number,
  ): Promise<{ audiobookId: number; removed: number; files: { id: number; path: string }[] }> {
    return this.request(`/library/${audiobookId}/files/not-found`, { method: 'DELETE' })
  }

  /** Forget the stored chapter fix for these files and have it worked out again. */
  async replanChapters(
    audiobookId: number,
    fileIds?: number[],
  ): Promise<{ queued: boolean; jobId?: string; reason?: string }> {
    return this.request(`/tagging/audiobooks/${audiobookId}/chapters/replan`, {
      method: 'POST',
      body: JSON.stringify({ fileIds: fileIds?.length ? fileIds : null }),
    })
  }

  /** Where the whisper model stands; the configured model when none is named. */
  async getTranscriptionModel(model?: string): Promise<TranscriptionModelStatus> {
    const query = model ? `?model=${encodeURIComponent(model)}` : ''
    return this.request<TranscriptionModelStatus>(`/tagging/transcription/model${query}`)
  }

  /** Start downloading a whisper model so the first transcription does not wait on it. */
  async downloadTranscriptionModel(model: string): Promise<TranscriptionModelStatus> {
    return this.request<TranscriptionModelStatus>('/tagging/transcription/model', {
      method: 'POST',
      body: JSON.stringify({ model }),
    })
  }

  /**
   * Which edition of the book the files on disk actually are, from how long they run
   * against the runtime the catalogue publishes per edition. Answers on request and
   * stores nothing, so it is slow and always current.
   */
  async checkEdition(audiobookId: number): Promise<EditionCheck> {
    return this.request<EditionCheck>(`/library/${audiobookId}/edition-check`)
  }

  /**
   * Queue an audio audit: listen to the book and judge it against its record.
   *
   * `listenFurther` spends longer looking for the credits - no gaps in the walk, out to
   * five minutes - for a book whose announcement sits behind an open long enough that the
   * ordinary sweep passes over it.
   */
  async auditAudio(
    audiobookId: number,
    listenFurther = false,
  ): Promise<{ queued: boolean; jobId?: string; reason?: string }> {
    const query = listenFurther ? '?listenFurther=true' : ''
    return this.request(`/tagging/audiobooks/${audiobookId}/audit${query}`, { method: 'POST' })
  }

  /** Queue an audio-quality probe: a couple of minutes decoded, the verdict lands on the book. */
  async probeAudioQuality(
    audiobookId: number,
  ): Promise<{ queued: boolean; jobId?: string; reason?: string }> {
    return this.request(`/tagging/audiobooks/${audiobookId}/probe`, { method: 'POST' })
  }

  /**
   * Re-measure a book's health facts now: tags and naming re-read inline, a fresh
   * audio-quality probe queued.
   */
  async refreshHealth(audiobookId: number): Promise<{ refreshed: boolean; probeQueued: boolean }> {
    return this.request(`/library/${audiobookId}/health/refresh`, { method: 'POST' })
  }

  // ---- Audio repair -------------------------------------------------------------------

  /** Where the enhancement model stands: provisioned, downloading, failed. */
  async getEnhancerStatus(): Promise<EnhancerStatusView> {
    return this.request('/repair/enhancer')
  }

  /** Download and install the enhancement model (~4 GB, once). Poll the status after. */
  /** Try a Plex address and token. An empty or redacted token tests the saved one. */
  async testMediaServer(serverUrl: string, token: string): Promise<MediaServerConnectionResult> {
    return this.request('/media-server/test', {
      method: 'POST',
      body: JSON.stringify({ serverUrl, token }),
    })
  }

  async provisionEnhancer(): Promise<EnhancerStatusView> {
    return this.request('/repair/enhancer/provision', { method: 'POST' })
  }

  /** Enhance ninety seconds of the book for an A/B listen. Poll the preview until ready. */
  async startRepairPreview(
    audiobookId: number,
    fileId?: number,
    startSeconds?: number,
  ): Promise<RepairPreviewView> {
    return this.request(`/repair/audiobooks/${audiobookId}/preview`, {
      method: 'POST',
      body: JSON.stringify({ fileId, startSeconds }),
      headers: { 'Content-Type': 'application/json' },
    })
  }

  async getRepairPreview(previewId: string): Promise<RepairPreviewView> {
    return this.request(`/repair/previews/${previewId}`)
  }

  /** A ready preview's clip, as a URL the audio element range-requests itself. */
  buildRepairPreviewClipUrl(previewId: string, variant: 'before' | 'after'): string {
    return `${API_BASE_URL}/repair/previews/${previewId}/clip?variant=${variant}`
  }

  /** Queue the full repair: hours to days of model time, tracked in Activity. */
  async repairAudio(
    audiobookId: number,
  ): Promise<{ queued: boolean; jobId?: string; reason?: string }> {
    return this.request(`/repair/audiobooks/${audiobookId}`, { method: 'POST' })
  }

  /** Queue full repairs for a selection, without previews. Reported per book, like bulk conversion. */
  async repairAudiobooksBulk(audiobookIds: number[]): Promise<BulkConversionResponse> {
    return this.request<BulkConversionResponse>('/repair/audiobooks/bulk', {
      method: 'POST',
      body: JSON.stringify({ audiobookIds }),
    })
  }

  /**
   * Overrule the audit for one book, or withdraw that. Pinned to the files as they are
   * now: a recording swapped in later is judged on its own.
   */
  /** Whether the record can take the recording's narrator and length, and what it would say. */
  async getRecordingAdoption(audiobookId: number): Promise<RecordingAdoptionPlan> {
    return this.request<RecordingAdoptionPlan>(`/tagging/audiobooks/${audiobookId}/recording`)
  }

  /** Make the record describe the recording on disk. Refused with the reason when not offered. */
  async adoptRecording(audiobookId: number): Promise<RecordingAdoptionPlan> {
    return this.request<RecordingAdoptionPlan>(`/tagging/audiobooks/${audiobookId}/recording`, {
      method: 'POST',
    })
  }

  async setAudioAuditAccepted(
    audiobookId: number,
    accepted: boolean,
  ): Promise<{ audiobookId: number; accepted: boolean }> {
    return this.request(`/tagging/audiobooks/${audiobookId}/audit/accepted`, {
      method: 'POST',
      body: JSON.stringify({ accepted }),
    })
  }

  /** Re-run a tag write that failed. */
  async retryTagWrite(
    jobId: string,
  ): Promise<{ queued: boolean; jobId?: string; reason?: string }> {
    return this.request(`/tagging/jobs/${encodeURIComponent(jobId)}/retry`, {
      method: 'POST',
    })
  }

  /** Stop a tag write that has not finished. */
  async cancelTagWrite(jobId: string): Promise<{ ok: boolean; reason?: string }> {
    return this.request(`/tagging/jobs/${encodeURIComponent(jobId)}/cancel`, {
      method: 'POST',
    })
  }

  /** Clear a finished tag write out of Activity. */
  async dismissTagWrite(jobId: string): Promise<{ ok: boolean; reason?: string }> {
    return this.request(`/tagging/jobs/${encodeURIComponent(jobId)}`, {
      method: 'DELETE',
    })
  }

  /** Active tag writes plus recently finished ones. */
  async getTagJobs(): Promise<TagJobUpdate[]> {
    return this.request<TagJobUpdate[]>('/tagging/jobs')
  }

  async requeueMoveJob(jobId: string): Promise<{ message: string; jobId: string }> {
    return this.request(`/library/move/requeue/${encodeURIComponent(jobId)}`, {
      method: 'POST',
    })
  }

  async removeFromLibrary(
    id: number,
    options?: { deleteFiles?: boolean; deleteFolder?: boolean },
  ): Promise<{ message: string; id: number }> {
    const params = new URLSearchParams()
    if (options?.deleteFiles !== undefined) params.set('deleteFiles', String(options.deleteFiles))
    if (options?.deleteFolder !== undefined)
      params.set('deleteFolder', String(options.deleteFolder))
    const suffix = params.toString() ? `?${params.toString()}` : ''
    return this.request<{ message: string; id: number }>(`/library/${id}${suffix}`, {
      method: 'DELETE',
    })
  }

  async bulkRemoveFromLibrary(
    id: number,
    mapping: Partial<RemotePathMapping>,
  ): Promise<RemotePathMapping> {
    return this.request<RemotePathMapping>(`/remotepathmappings/${id}`, {
      method: 'PUT',
      body: JSON.stringify({ ...mapping, id }),
    })
  }

  async bulkUpdateAudiobooks(
    ids: number[],
    updates: Record<string, boolean | number | string>,
    pathChange?: {
      mode: 'None' | 'MetadataOnly' | 'Physical'
      destinationRootOrPath?: string | null
      deleteEmptySource: boolean
    },
  ): Promise<{
    message: string
    results: Array<{
      id: number
      success: boolean
      metadataUpdated?: boolean
      pathChangeOutcome?: string
      moveJobId?: string | null
      resolvedDestination?: string | null
      errors: string[]
    }>
  }> {
    return this.request<{
      message: string
      results: Array<{
        id: number
        success: boolean
        metadataUpdated?: boolean
        pathChangeOutcome?: string
        moveJobId?: string | null
        resolvedDestination?: string | null
        errors: string[]
      }>
    }>('/library/bulk-update', {
      method: 'POST',
      body: JSON.stringify({ ids, updates, pathChange }),
    })
  }

  async previewRename(audiobookIds: number[]): Promise<RenamePreview[]> {
    return this.request<RenamePreview[]>('/library/rename/preview', {
      method: 'POST',
      body: JSON.stringify({ audiobookIds }),
    })
  }

  async executeRename(operations: RenameOperation[]): Promise<RenameResult[]> {
    return this.request<RenameResult[]>('/library/rename', {
      method: 'POST',
      body: JSON.stringify({ operations }),
    })
  }

  async previewRenameAudiobook(id: number): Promise<RenamePreview> {
    return this.request<RenamePreview>(`/library/${id}/rename/preview`, {
      method: 'POST',
    })
  }

  async executeRenameAudiobook(id: number, operation: RenameOperation): Promise<RenameResult> {
    return this.request<RenameResult>(`/library/${id}/rename`, {
      method: 'POST',
      body: JSON.stringify(operation),
    })
  }

  // File System API
  async browseDirectory(path?: string): Promise<{
    currentPath: string
    parentPath: string | null
    items: Array<{
      name: string
      path: string
      isDirectory: boolean
      lastModified: string
    }>
  }> {
    const params = path ? `?path=${encodeURIComponent(path)}` : ''
    return this.request(`/filesystem/browse${params}`)
  }

  async validatePath(path: string): Promise<{
    isValid: boolean
    exists: boolean
    isWritable: boolean
    message: string
  }> {
    return this.request(`/filesystem/validate?path=${encodeURIComponent(path)}`)
  }

  async checkVolume(
    sourcePath: string,
    destPath: string,
  ): Promise<{
    sameVolume: boolean
    willBreakHardlinks: boolean
    sourceVolume?: string
    destVolume?: string
    message?: string
  }> {
    return this.request(
      `/filesystem/check-volume?sourcePath=${encodeURIComponent(sourcePath)}&destPath=${encodeURIComponent(destPath)}`,
    )
  }

  // Manual import preview / start
  async previewManualImport(path: string): Promise<ManualImportPreviewResponse> {
    const params = path ? `?path=${encodeURIComponent(path)}` : ''
    return this.request<ManualImportPreviewResponse>(`/library/manual-import/preview${params}`)
  }

  async startManualImport(request: ManualImportRequest): Promise<{
    importedCount: number
    totalCount?: number
    stoppedByCancellation?: boolean
    results?: ManualImportResult[]
  }> {
    return this.request<{
      importedCount: number
      totalCount?: number
      stoppedByCancellation?: boolean
      results?: ManualImportResult[]
    }>(`/library/manual-import`, {
      method: 'POST',
      body: JSON.stringify(request),
    })
  }

  // Helper to convert relative image URLs to absolute
  getImageUrl(imageUrl: string | undefined): string {
    if (!imageUrl) return ''

    // If already absolute URL, return as is
    if (imageUrl.startsWith('http://') || imageUrl.startsWith('https://')) {
      // Prefer serving images from the backend image cache when referencing
      // known vendor/product links (Amazon/Audible) or common CDN hosts. Try
      // to extract an ASIN-like identifier and map to our image endpoint
      // endpoint. Fall back to the original URL only if extraction fails.
      try {
        const parsed = new URL(imageUrl)
        const hostname = (parsed.hostname || '').toLowerCase()

        // Amazon primary domains and subdomains
        const isAmazonHost =
          hostname === 'amazon.com' ||
          hostname === 'www.amazon.com' ||
          hostname.endsWith('.amazon.com') ||
          // common image/CDN hosts
          hostname === 'm.media-amazon.com' ||
          hostname.endsWith('.m.media-amazon.com') ||
          hostname === 'images-amazon.com' ||
          hostname.endsWith('.images-amazon.com')

        const isAudibleHost =
          hostname === 'audible.com' ||
          hostname === 'www.audible.com' ||
          hostname.endsWith('.audible.com')

        const isVendor = isAmazonHost || isAudibleHost

        if (isVendor) {
          // Try common ASIN patterns: 10 alphanumeric chars, or 10 digits
          let asinMatch = imageUrl.match(/([A-Z0-9]{10})/i) || imageUrl.match(/(\d{10})/)
          if (!asinMatch) {
            // For Amazon image URLs like https://m.media-amazon.com/images/I/9156QjXBIHL.jpg
            // Extract the identifier after /I/
            const amazonImageMatch = imageUrl.match(/\/I\/([A-Z0-9]{10,12})\./i)
            if (amazonImageMatch && amazonImageMatch[1]) {
              asinMatch = amazonImageMatch
            }
          }
          if (asinMatch && asinMatch[1]) {
            return buildApiImageUrl(asinMatch[1], imageUrl)
          }

          // If we couldn't extract ASIN, try to parse filename from path and
          // use a 10-12 char filename (without extension) as identifier.
          try {
            const pathname = new URL(imageUrl).pathname
            const fname = pathname.split('/').pop() || ''
            const base = fname.replace(/\.[^.]+$/, '')
            if (base && base.length >= 10 && base.length <= 12) {
              return buildApiImageUrl(base, imageUrl)
            }
          } catch {}
        }
      } catch (e) {
        logger.debug('[ApiService] amazon-image-detect error', e)
      }

      return imageUrl
    }
    // If the stored path is the library cache path, convert to our images API endpoint
    // Example stored path: /config/cache/images/library/B0DD5FX7QG.jpg
    try {
      const libMatch = imageUrl.match(/\/config\/cache\/images\/library\/(.+)$/)
      if (libMatch && libMatch[1]) {
        // Extract filename (with extension) and strip extension to use as identifier
        const filename = libMatch[1]
        const identifier = filename.replace(/\.[^.]+$/, '')
        return buildApiImageUrl(identifier)
      }
    } catch (e) {
      // fall back to default behavior below on any error
      logger.debug('[ApiService] getImageUrl library-detect error', e)
    }

    // If the stored path is the authors cache path, convert to our images API endpoint
    // Example stored path: /config/cache/images/authors/AUTHORASIN.jpg
    try {
      const authorMatch = imageUrl.match(/\/config\/cache\/images\/authors\/(.+)$/)
      if (authorMatch && authorMatch[1]) {
        const filename = authorMatch[1]
        const identifier = filename.replace(/\.[^.]+$/, '')
        return buildApiImageUrl(identifier)
      }
    } catch (e) {
      logger.debug('[ApiService] getImageUrl authors-detect error', e)
    }

    // Convert other relative URLs to absolute (no query-string auth tokens).
    return `${getApiImageOrigin()}${imageUrl}`
  }

  /**
   * Ensure the backend image cache has a cached copy for the given image endpoint.
   * Fetches the provided endpoint first so `/images/{id}?url=...` can populate
   * the cache, then falls back to the base `/images/{id}` endpoint.
   */
  async ensureImageCached(path: string): Promise<boolean> {
    try {
      // Expect path like '/api/vX/images/{id}' optionally with query string
      const input = String(path)
      const m = input.match(/\/api(?:\/v\d+(?:\.\d+)?)?\/images\/([^\?\/]+)/)
      if (!m || !m[1]) return false
      const id = decodeURIComponent(m[1])

      const requestConfig: RequestInit = {
        method: 'GET',
        headers: {
          ...this.buildAuthHeaders(),
        },
        credentials: 'include',
      }

      const endpoints = new Set<string>()
      endpoints.add(input)
      endpoints.add(`${API_BASE_URL}/images/${encodeURIComponent(id)}`)

      for (const endpoint of endpoints) {
        try {
          const resp = await fetch(endpoint, requestConfig)
          if (resp.ok) return true
        } catch {}
      }

      return false
    } catch {
      return false
    }
  }

  // History API
  async getHistory(
    limit?: number,
    offset?: number,
  ): Promise<{
    history: History[]
    total: number
    limit: number
    offset: number
  }> {
    const params = new URLSearchParams()
    if (limit) params.append('limit', limit.toString())
    if (offset) params.append('offset', offset.toString())
    const queryString = params.toString()
    return this.request<{
      history: History[]
      total: number
      limit: number
      offset: number
    }>(`/history${queryString ? '?' + queryString : ''}`)
  }

  async getHistoryByAudiobookId(audiobookId: number): Promise<History[]> {
    return this.request<History[]>(`/history/audiobook/${audiobookId}`)
  }

  async getHistoryByEventType(eventType: string, limit?: number): Promise<History[]> {
    const params = limit ? `?limit=${limit}` : ''
    return this.request<History[]>(`/history/type/${eventType}${params}`)
  }

  async getHistoryBySource(source: string, limit?: number): Promise<History[]> {
    const params = limit ? `?limit=${limit}` : ''
    return this.request<History[]>(`/history/source/${source}${params}`)
  }

  async getRecentHistory(limit: number = 50): Promise<History[]> {
    return this.request<History[]>(`/history/recent?limit=${limit}`)
  }

  async deleteHistoryEntry(id: number): Promise<{ message: string; id: number }> {
    return this.request<{ message: string; id: number }>(`/history/${id}`, {
      method: 'DELETE',
    })
  }

  async clearAllHistory(): Promise<{ message: string; deletedCount: number }> {
    return this.request<{ message: string; deletedCount: number }>('/history/clear', {
      method: 'DELETE',
    })
  }

  async cleanupOldHistory(days: number = 90): Promise<{ message: string; deletedCount: number }> {
    return this.request<{ message: string; deletedCount: number }>(
      `/history/cleanup?days=${days}`,
      {
        method: 'DELETE',
      },
    )
  }

  // Indexers API
  async getIndexers(): Promise<Indexer[]> {
    return this.request<Indexer[]>('/indexers')
  }

  async getIndexerById(id: number): Promise<Indexer> {
    return this.request<Indexer>(`/indexers/${id}`)
  }

  async createIndexer(indexer: Omit<Indexer, 'id' | 'createdAt' | 'updatedAt'>): Promise<Indexer> {
    return this.request<Indexer>('/indexers', {
      method: 'POST',
      body: JSON.stringify(indexer),
    })
  }

  async updateIndexer(id: number, indexer: Partial<Indexer>): Promise<Indexer> {
    return this.request<Indexer>(`/indexers/${id}`, {
      method: 'PUT',
      body: JSON.stringify(indexer),
    })
  }

  async deleteIndexer(id: number): Promise<{ message: string; id: number }> {
    return this.request<{ message: string; id: number }>(`/indexers/${id}`, {
      method: 'DELETE',
    })
  }

  async testIndexer(
    id: number,
  ): Promise<{ success: boolean; message: string; error?: string; indexer: Indexer }> {
    return this.request<{ success: boolean; message: string; error?: string; indexer: Indexer }>(
      `/indexers/${id}/test`,
      {
        method: 'POST',
      },
    )
  }

  async testIndexerDraft(
    indexer: Omit<Indexer, 'id' | 'createdAt' | 'updatedAt'>,
  ): Promise<{ success: boolean; message: string; error?: string; indexer: Indexer }> {
    return this.request<{ success: boolean; message: string; error?: string; indexer: Indexer }>(
      '/indexers/test',
      {
        method: 'POST',
        body: JSON.stringify(indexer),
      },
    )
  }

  async toggleIndexer(id: number): Promise<Indexer> {
    return this.request<Indexer>(`/indexers/${id}/toggle`, {
      method: 'PUT',
    })
  }

  async importProwlarrIndexers(payload: {
    url: string
    port?: number
    clearPort?: boolean
    apiKey?: string
    tagFilter?: string
  }): Promise<{
    addedCount: number
    skippedCount: number
    total: number
    indexers: Array<{ id: number; name: string; url: string; implementation: string }>
  }> {
    return this.request(`/indexers/prowlarr/import`, {
      method: 'POST',
      body: JSON.stringify(payload),
    })
  }

  async getEnabledIndexers(): Promise<Indexer[]> {
    return this.request<Indexer[]>('/indexers/enabled')
  }

  // Remote Path Mappings
  async getRemotePathMappings(): Promise<RemotePathMapping[]> {
    return this.request<RemotePathMapping[]>('/remotepathmappings')
  }

  async getRemotePathMappingById(id: number): Promise<RemotePathMapping> {
    return this.request<RemotePathMapping>(`/remotepathmappings/${id}`)
  }

  async getRemotePathMappingsByClient(downloadClientId: string): Promise<RemotePathMapping[]> {
    return this.request<RemotePathMapping[]>(
      `/remotepathmappings/client/${encodeURIComponent(downloadClientId)}`,
    )
  }

  async createRemotePathMapping(
    mapping: Omit<RemotePathMapping, 'id' | 'createdAt' | 'updatedAt'>,
  ): Promise<RemotePathMapping> {
    return this.request<RemotePathMapping>('/remotepathmappings', {
      method: 'POST',
      body: JSON.stringify(mapping),
    })
  }

  async updateRemotePathMapping(
    id: number,
    mapping: Partial<RemotePathMapping>,
  ): Promise<RemotePathMapping> {
    return this.request<RemotePathMapping>(`/remotepathmappings/${id}`, {
      method: 'PUT',
      body: JSON.stringify({ ...mapping, id }),
    })
  }

  async deleteRemotePathMapping(id: number): Promise<void> {
    return this.request<void>(`/remotepathmappings/${id}`, {
      method: 'DELETE',
    })
  }

  async translatePath(request: TranslatePathRequest): Promise<TranslatePathResponse> {
    return this.request<TranslatePathResponse>('/remotepathmappings/translate', {
      method: 'POST',
      body: JSON.stringify(request),
    })
  }

  // System endpoints
  async getSystemReadiness(): Promise<SystemReadiness> {
    return this.request<SystemReadiness>('/system/ready')
  }

  async getSystemInfo(): Promise<SystemInfo> {
    return this.request<SystemInfo>('/system/info')
  }

  async getStorageInfo(): Promise<StorageInfo> {
    return this.request<StorageInfo>('/system/storage')
  }

  async getServiceHealth(): Promise<ServiceHealth> {
    return this.request<ServiceHealth>('/system/health')
  }

  async getLogs(limit: number = 100): Promise<LogEntry[]> {
    return this.request<LogEntry[]>(`/system/logs?limit=${limit}`)
  }

  async downloadLogs(): Promise<void> {
    const url = `${EFFECTIVE_API_BASE}/system/logs/download`
    const headers = this.buildAuthHeaders()
    const resp = await fetch(url, {
      method: 'GET',
      headers,
      credentials: 'include',
    })

    if (resp.status === 401) {
      sessionTokenManager.clearToken()
      this.antiforgeryToken = null
      this.antiforgeryTokenSession = null
      this.tokenReadyPromise = null
      throw Object.assign(new Error('Unauthorized'), { status: 401 })
    }

    if (!resp.ok) {
      const contentType = resp.headers.get('content-type') || ''
      let message = `API error: ${resp.status}`

      if (contentType.includes('application/json')) {
        const body = (await resp.json().catch(() => null)) as {
          message?: string
          error?: string
        } | null
        const detail = body?.message || body?.error
        if (detail) {
          message = detail
        }
      } else {
        const text = await resp.text().catch(() => '')
        if (text) {
          message = `API error: ${resp.status} ${text}`
        }
      }

      throw Object.assign(new Error(message), { status: resp.status })
    }

    const contentDisposition = resp.headers.get('content-disposition') || ''
    let filename = `listenarr-logs-${new Date().toISOString().slice(0, 10)}.log`
    const match = /filename\*?=(?:UTF-8''|")?([^";]+)"?/i.exec(contentDisposition)
    if (match?.[1]) {
      try {
        filename = decodeURIComponent(match[1])
      } catch {
        filename = match[1]
      }
    }

    const blob = await resp.blob()
    const objectUrl = URL.createObjectURL(blob)

    try {
      const anchor = document.createElement('a')
      anchor.href = objectUrl
      anchor.download = filename
      anchor.style.display = 'none'
      document.body.appendChild(anchor)
      anchor.click()
      document.body.removeChild(anchor)
    } finally {
      URL.revokeObjectURL(objectUrl)
    }
  }

  // Quality Profile endpoints
  async getQualityProfiles(): Promise<QualityProfile[]> {
    return this.request<QualityProfile[]>('/qualityprofile')
  }

  async getQualityProfileById(id: number): Promise<QualityProfile> {
    return this.request<QualityProfile>(`/qualityprofile/${id}`)
  }

  async getDefaultQualityProfile(): Promise<QualityProfile> {
    return this.request<QualityProfile>('/qualityprofile/default')
  }

  async createQualityProfile(
    profile: Omit<QualityProfile, 'id' | 'createdAt' | 'updatedAt'>,
  ): Promise<QualityProfile> {
    return this.request<QualityProfile>('/qualityprofile', {
      method: 'POST',
      body: JSON.stringify(profile),
    })
  }

  async updateQualityProfile(
    id: number,
    profile: Partial<QualityProfile>,
  ): Promise<QualityProfile> {
    return this.request<QualityProfile>(`/qualityprofile/${id}`, {
      method: 'PUT',
      body: JSON.stringify({ ...profile, id }),
    })
  }

  async deleteQualityProfile(id: number): Promise<{ message: string; id: number }> {
    return this.request<{ message: string; id: number }>(`/qualityprofile/${id}`, {
      method: 'DELETE',
    })
  }

  async scoreSearchResults(
    profileId: number,
    searchResults: SearchResult[],
  ): Promise<QualityScore[]> {
    return this.request<QualityScore[]>(`/qualityprofile/${profileId}/score`, {
      method: 'POST',
      body: JSON.stringify(searchResults),
    })
  }

  // Antiforgery token for SPA (calls /api/vX/antiforgery/token endpoint)
  async fetchAntiforgeryToken(headersToUse?: Record<string, string>): Promise<string | null> {
    try {
      // If the caller provides headers, use them as the base.
      const headers: Record<string, string> = headersToUse ? { ...headersToUse } : {}

      logger.debug('[ApiService] fetching antiforgery token', {
        url: `${API_BASE_URL}/antiforgery/token`,
        headers,
      })

      const resp = await fetch(`${API_BASE_URL}/antiforgery/token`, {
        method: 'GET',
        credentials: 'include',
        headers,
      })
      if (!resp.ok) {
        logger.debug('[ApiService] antiforgery token request failed', { status: resp.status })
        return null
      }
      const json = await resp.json()
      const token = json?.token ?? null
      logger.debug('[ApiService] antiforgery token fetched', {
        tokenExists: !!token,
        tokenLength: token ? token.length : 0,
      })
      // Cache the token in memory for the current session
      this.antiforgeryToken = token
      this.antiforgeryTokenSession = sessionTokenManager.getToken() || null
      return token
    } catch {
      return null
    }
  }

  // Account login - uses session-based authentication
  async login(
    username: string,
    password: string,
    rememberMe: boolean,
    csrfToken?: string,
  ): Promise<void> {
    const headers: Record<string, string> = { 'Content-Type': 'application/json' }
    if (csrfToken) headers['X-XSRF-TOKEN'] = csrfToken

    const resp = await fetch(`${API_BASE_URL}/account/login`, {
      method: 'POST',
      credentials: 'include',
      headers,
      body: JSON.stringify({ username, password, rememberMe }),
    })

    if (resp.status === 429) {
      const body = await resp.json().catch(() => ({}))
      const retryAfter = body?.retryAfterSeconds ?? parseInt(resp.headers.get('Retry-After') || '0')
      const err: ErrorWithStatus = new Error('Too many login attempts')
      err.status = 429
      err.retryAfter = retryAfter
      throw err
    }

    if (!resp.ok) {
      const txt = await resp.text().catch(() => '')
      const err = new Error(`Login failed: ${resp.status} ${txt}`)
      ;(err as ErrorWithStatus).status = resp.status
      throw err
    }

    // Handle login response. Browser auth now relies on the HttpOnly session
    // cookie, while the local session manager only keeps a non-secret marker
    // for cross-tab synchronization.
    const responseData = await resp.json()
    if (responseData.authType === 'session') {
      // Clear antiforgery token cache before storing the browser auth marker.
      this.antiforgeryToken = null
      this.antiforgeryTokenSession = null
      sessionTokenManager.setAuthenticated({ persistent: rememberMe })
      logger.debug('[ApiService] Session cookie received; auth marker stored')
      if (typeof window !== 'undefined') {
        try {
          window.localStorage.removeItem('listenarr_csrf_token')
        } catch {}
      }
      // Set tokenReadyPromise and resolve after token is fetched
      this.tokenReadyPromise = (async () => {
        try {
          await new Promise((resolve) => setTimeout(resolve, 10))
          const token = await this.fetchAntiforgeryToken()
          logger.debug('[ApiService] Fetched antiforgery token after login', {
            tokenExists: !!token,
            tokenLength: token ? token.length : 0,
          })
        } catch (e) {
          logger.debug('[ApiService] Failed to fetch antiforgery token after login', e)
        }
      })()
      await this.tokenReadyPromise
      this.tokenReadyPromise = null
    } else if (responseData.authType === 'none') {
      sessionTokenManager.clearToken()
      this.antiforgeryToken = null
      this.antiforgeryTokenSession = null
      this.tokenReadyPromise = null
      logger.debug('[ApiService] Authentication not required - no session token needed')
      this.tokenReadyPromise = (async () => {
        try {
          const token = await this.fetchAntiforgeryToken()
          logger.debug('[ApiService] Fetched antiforgery token after anonymous login', {
            tokenExists: !!token,
            tokenLength: token ? token.length : 0,
          })
        } catch (e) {
          logger.debug('[ApiService] Failed to fetch antiforgery token after anonymous login', e)
        }
      })()
      await this.tokenReadyPromise
      this.tokenReadyPromise = null
    } else {
      throw new Error('Login succeeded but expected auth type was not received')
    }

    await this.refreshStartupConfigCache()
  }

  // Public helper to fetch antiforgery token for the current auth state.
  // Call this after any programmatic authentication change (login, API key set)
  // to ensure subsequent unsafe requests have a token bound to the current user.
  async ensureAntiforgeryForCurrentAuth(): Promise<void> {
    try {
      await this.fetchAntiforgeryToken(this.buildAuthHeaders())
    } catch {
      // Swallow here; callers will handle request failures.
    }
  }

  // Current authenticated user (me)
  async getCurrentUser(): Promise<{ authenticated: boolean; name?: string }> {
    return this.request<{ authenticated: boolean; name?: string }>('/account/me')
  }

  async logout(): Promise<void> {
    logger.debug('[ApiService] Making logout request to /account/logout')
    try {
      await this.request<void>('/account/logout', { method: 'POST' })
      logger.debug('[ApiService] Logout request completed successfully')
    } catch (error) {
      errorTracking.captureException(error as Error, {
        component: 'ApiService',
        operation: 'logout',
      })
      throw error
    } finally {
      // Always clear the browser auth marker and antiforgery token on logout.
      sessionTokenManager.clearToken()
      this.antiforgeryToken = null
      this.antiforgeryTokenSession = null
      this.tokenReadyPromise = null
      logger.debug('[ApiService] Browser auth marker cleared')
      await this.refreshStartupConfigCache()
      // Prefetch antiforgery token for anonymous principal after logout
      try {
        await this.fetchAntiforgeryToken()
        logger.debug('[ApiService] Fetched antiforgery token after logout')
      } catch (e) {
        logger.debug('[ApiService] Failed to fetch antiforgery token after logout', e)
      }
    }
  }

  // Admin users
  async getAdminUsers(): Promise<
    Array<{ id: number; username: string; email?: string; isAdmin: boolean; createdAt: string }>
  > {
    return this.request<
      Array<{ id: number; username: string; email?: string; isAdmin: boolean; createdAt: string }>
    >('/account/admins')
  }
}

export const apiService = new ApiService()

// Compatibility export for legacy code expecting apiService.search
export const search = apiService.advancedSearch.bind(apiService)

// Export individual indexer functions for convenience
export const getIndexers = () => apiService.getIndexers()
export const getIndexerById = (id: number) => apiService.getIndexerById(id)
export const createIndexer = (indexer: Omit<Indexer, 'id' | 'createdAt' | 'updatedAt'>) =>
  apiService.createIndexer(indexer)
export const updateIndexer = (id: number, indexer: Partial<Indexer>) =>
  apiService.updateIndexer(id, indexer)
export const deleteIndexer = (id: number) => apiService.deleteIndexer(id)
export const testIndexer = (id: number) => apiService.testIndexer(id)
export const testIndexerDraft = (indexer: Omit<Indexer, 'id' | 'createdAt' | 'updatedAt'>) =>
  apiService.testIndexerDraft(indexer)
export const toggleIndexer = (id: number) => apiService.toggleIndexer(id)
export const getEnabledIndexers = () => apiService.getEnabledIndexers()
export const getProwlarrImportSettings = () => apiService.getProwlarrImportSettings()
export const importProwlarrIndexers = (payload: {
  url: string
  port?: number
  clearPort?: boolean
  apiKey?: string
  tagFilter?: string
}) => apiService.importProwlarrIndexers(payload)

// Export individual remote path mapping functions for convenience
export const getRemotePathMappings = () => apiService.getRemotePathMappings()
export const getRemotePathMappingById = (id: number) => apiService.getRemotePathMappingById(id)
export const getRemotePathMappingsByClient = (downloadClientId: string) =>
  apiService.getRemotePathMappingsByClient(downloadClientId)
export const createRemotePathMapping = (
  mapping: Omit<RemotePathMapping, 'id' | 'createdAt' | 'updatedAt'>,
) => apiService.createRemotePathMapping(mapping)
export const updateRemotePathMapping = (id: number, mapping: Partial<RemotePathMapping>) =>
  apiService.updateRemotePathMapping(id, mapping)
export const deleteRemotePathMapping = (id: number) => apiService.deleteRemotePathMapping(id)
export const translatePath = (request: TranslatePathRequest) => apiService.translatePath(request)
// Export individual system functions for convenience
export const getSystemInfo = () => apiService.getSystemInfo()
export const getStorageInfo = () => apiService.getStorageInfo()
export const getServiceHealth = () => apiService.getServiceHealth()
export const getLogs = (limit?: number) => apiService.getLogs(limit)
export const downloadLogs = () => apiService.downloadLogs()

// Export individual quality profile functions for convenience
export const getQualityProfiles = () => apiService.getQualityProfiles()
export const getQualityProfileById = (id: number) => apiService.getQualityProfileById(id)
export const getDefaultQualityProfile = () => apiService.getDefaultQualityProfile()
export const createQualityProfile = (
  profile: Omit<QualityProfile, 'id' | 'createdAt' | 'updatedAt'>,
) => apiService.createQualityProfile(profile)
export const updateQualityProfile = (id: number, profile: Partial<QualityProfile>) =>
  apiService.updateQualityProfile(id, profile)
export const deleteQualityProfile = (id: number) => apiService.deleteQualityProfile(id)
export const scoreSearchResults = (profileId: number, searchResults: SearchResult[]) =>
  apiService.scoreSearchResults(profileId, searchResults)

// Download client helpers
export const testDownloadClient = (config: Partial<DownloadClientConfiguration>) =>
  apiService.testDownloadClient(config)

// Audible helpers
// ...existing code...
// ...existing code...
export const ensureImageCached = apiService.ensureImageCached.bind(apiService)
