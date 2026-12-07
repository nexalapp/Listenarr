<!--
  Listenarr - Audiobook Management System
  Copyright (C) 2024-2026 Listenarr Contributors

  This program is free software: you can redistribute it and/or modify
  it under the terms of the GNU Affero General Public License as published
  by the Free Software Foundation, either version 3 of the License, or
  (at your option) any later version.

  This program is distributed in the hope that it will be useful,
  but WITHOUT ANY WARRANTY; without even the implied warranty of
  MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
  GNU Affero General Public License for more details.

  You should have received a copy of the GNU Affero General Public License
  along with this program. If not, see <https://www.gnu.org/licenses/>.
-->
<template>
  <div class="suggested-view">
    <div class="page-header">
      <h1>
        <PhSparkle />
        Suggested
      </h1>
      <div class="header-actions">
        <Checkbox v-model="searchOnAdd" class="search-on-add">Search for downloads on add</Checkbox>
        <AutoGrabPanel />
        <GrabOrderButton :labels="{ authors: 'From your authors', series: 'From your series' }" />
        <span v-if="refreshStatus?.running && !isDiscoveryTab" class="refresh-progress">
          Fetching catalogs… {{ refreshStatus.completed }} / {{ refreshStatus.total }}
          <template v-if="refreshStatus.current"> · {{ refreshStatus.current }}</template>
        </span>
        <button
          v-if="!isDiscoveryTab"
          class="btn btn-secondary"
          :disabled="refreshStatus?.running || refreshing"
          title="Fetch catalogs for library authors and series that have none yet, or whose catalog is over a month old. This is the only thing on this page that goes to Audible."
          @click="startRefresh"
        >
          <PhArrowsClockwise :class="{ spinning: refreshStatus?.running }" />
          Fetch catalogs
        </button>
      </div>
    </div>

    <p v-if="snapshot && !isDiscoveryTab" class="coverage">
      Based on cached catalogs for
      <strong>{{ snapshot.coverage.authorsWithCatalog }}</strong> of
      {{ snapshot.coverage.authorsInLibrary }} authors and
      <strong>{{ snapshot.coverage.seriesWithCatalog }}</strong> of
      {{ snapshot.coverage.seriesInLibrary }} series in your library.
      <template v-if="uncovered > 0">
        Fetch catalogs to look at the other {{ uncovered }}.
      </template>
      <button
        v-if="snapshot.ignored.length > 0"
        class="link-btn"
        @click="showIgnored = !showIgnored"
      >
        {{ snapshot.ignored.length }} ignored
      </button>
    </p>

    <div v-if="showIgnored && snapshot && snapshot.ignored.length > 0" class="ignored-list">
      <div v-for="item in snapshot.ignored" :key="item.key" class="ignored-row">
        <span class="ignored-title">{{ item.title }}</span>
        <span v-if="item.author" class="ignored-author">{{ item.author }}</span>
        <button class="link-btn" @click="restore(item.key)">Restore</button>
      </div>
    </div>

    <p v-if="snapshot?.releases && snapshot.releases.total > 0" class="coverage release-coverage">
      <template v-if="snapshot.releases.checked < snapshot.releases.total">
        Checked {{ snapshot.releases.checked }} of {{ snapshot.releases.total }} suggested books for
        a release;
      </template>
      <strong>{{ snapshot.releases.found }}</strong> can be downloaded.
      <Checkbox v-model="showUnavailable" class="show-unavailable"
        >Show books with no release found</Checkbox
      >
    </p>

    <div class="tabs">
      <button
        v-for="tab in tabs"
        :key="tab.id"
        class="tab"
        :class="{ active: activeTab === tab.id }"
        @click="openTab(tab.id)"
      >
        {{ tab.label }}
        <Pill v-if="tab.count > 0" variant="count" size="small">{{ tab.count }}</Pill>
      </button>
    </div>

    <!-- The queue: what auto-grab is doing and what is holding it, read live -->
    <AcquisitionQueueTab v-if="activeTab === 'queue'" />

    <!-- Found on disk: its own data, not the catalogue snapshot -->
    <FoundBooksTab v-else-if="activeTab === 'found'" />

    <!-- The outward-looking tabs: their own data too, fetched on a cadence -->
    <DiscoverTab
      v-else-if="discoverySource"
      :key="activeTab"
      :source="discoverySource"
      :added-keys="addedKeys"
      :adding-keys="addingKeys"
      :show-unavailable="showUnavailable"
      @add="quickAdd"
      @search="searchFor"
      @open="openAdd"
    />

    <LoadingState v-else-if="loading" message="Working out what you're missing..." />

    <EmptyState v-else-if="error" title="Could not load suggestions" :message="error" />

    <template v-else-if="snapshot">
      <!-- Missing from your authors -->
      <template v-if="activeTab === 'authors'">
        <label v-if="snapshot.authors.length > 0" class="autograb-tick">
          <input
            type="checkbox"
            :checked="autoGrab.includes('authors')"
            @change="autoGrab.toggle('authors')"
          />
          Auto-grab from this list
        </label>

        <EmptyState
          v-if="shown.authors.length === 0"
          title="Nothing missing from your authors"
          :message="
            snapshot.coverage.authorsWithCatalog === 0
              ? 'No author catalogs are cached yet. Fetch catalogs to look at them.'
              : snapshot.authors.length > 0
                ? HIDDEN_MESSAGE
                : 'Every cached author catalog is fully represented in your library.'
          "
        />
        <section v-for="group in shown.authors" :key="group.author" class="group">
          <header class="group-header">
            <RouterLink
              :to="{ name: 'collection', params: { type: 'author', name: group.author } }"
              class="group-title"
            >
              {{ group.author }}
            </RouterLink>
            <span class="group-meta">
              {{ group.libraryCount }} in library · {{ group.missing.length }} missing
            </span>
            <span v-if="group.monitored" class="monitor-pill"><i />Monitoring author</span>
            <button
              v-if="group.missing.length > PREVIEW_COUNT"
              class="link-btn show-all"
              @click="toggleGroup(group.author)"
            >
              {{ isExpanded(group.author) ? 'Show fewer' : `Show all ${group.missing.length} →` }}
            </button>
          </header>
          <div class="cards">
            <SuggestedBookCard
              v-for="book in visibleBooks(group.author, group.missing)"
              :key="bookKey(book)"
              :book="book"
              :added="addedKeys.has(bookKey(book))"
              :adding="addingKeys.has(bookKey(book))"
              @add="quickAdd(book)"
              @search="searchFor(book)"
              @open="openAdd(book)"
              @ignore="ignore(book)"
            />
          </div>
        </section>
      </template>

      <!-- Missing from your series -->
      <template v-else-if="activeTab === 'series'">
        <label v-if="snapshot.series.length > 0" class="autograb-tick">
          <input
            type="checkbox"
            :checked="autoGrab.includes('series')"
            @change="autoGrab.toggle('series')"
          />
          Auto-grab from this list
        </label>

        <EmptyState
          v-if="shown.series.length === 0"
          title="No gaps in your series"
          :message="
            snapshot.coverage.seriesWithCatalog === 0
              ? 'No series catalogs are cached yet. Fetch catalogs to look at them.'
              : snapshot.series.length > 0
                ? HIDDEN_MESSAGE
                : 'Every cached series is complete in your library.'
          "
        />
        <section v-for="group in shown.series" :key="group.series" class="group">
          <header class="group-header">
            <RouterLink
              :to="{ name: 'collection', params: { type: 'series', name: group.series } }"
              class="group-title"
            >
              {{ group.series }}
            </RouterLink>
            <span class="group-meta">
              {{ group.libraryCount }} in library · {{ group.missing.length }} missing
            </span>
            <span v-if="group.monitored" class="monitor-pill"><i />Monitoring series</span>
            <button
              v-if="group.missing.length > PREVIEW_COUNT"
              class="link-btn show-all"
              @click="toggleGroup(`series:${group.series}`)"
            >
              {{
                isExpanded(`series:${group.series}`)
                  ? 'Show fewer'
                  : `Show all ${group.missing.length} →`
              }}
            </button>
          </header>
          <div class="cards">
            <SuggestedBookCard
              v-for="book in visibleBooks(`series:${group.series}`, group.missing)"
              :key="bookKey(book)"
              :book="book"
              show-position
              :added="addedKeys.has(bookKey(book))"
              :adding="addingKeys.has(bookKey(book))"
              @add="quickAdd(book)"
              @search="searchFor(book)"
              @open="openAdd(book)"
              @ignore="ignore(book)"
            />
          </div>
        </section>
      </template>

      <!-- Authors like yours -->
      <template v-else-if="activeTab === 'related'">
        <EmptyState
          v-if="snapshot.relatedAuthors.length === 0"
          title="No related authors yet"
          message="Audible's 'similar authors' come with each author catalog. Fetch catalogs to look at them."
        />
        <div v-else class="related-list">
          <RouterLink
            v-for="author in snapshot.relatedAuthors"
            :key="author.name"
            :to="{ name: 'collection', params: { type: 'author', name: author.name } }"
            class="related-row"
          >
            <span class="related-name">{{ author.name }}</span>
            <span class="related-because"
              >because you have {{ formatBecause(author.because) }}</span
            >
          </RouterLink>
        </div>
      </template>
    </template>

    <ManualSearchModal
      :is-open="manualSearch !== null"
      :audiobook="manualSearch?.audiobook ?? null"
      :ensure-audiobook-id="manualSearch?.ensureAudiobookId"
      @close="manualSearch = null"
      @downloaded="handleManualSearchDownloaded"
    />

    <AddLibraryModal
      v-if="pendingAddBook"
      :visible="true"
      :book="pendingAddBook"
      :auto-search-default="searchOnAdd"
      @close="pendingAddBook = null"
      @added="handleAdded"
    />
  </div>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { PhArrowsClockwise, PhSparkle } from '@phosphor-icons/vue'
import { EmptyState, LoadingState, Pill } from '@/components/base'
import { Checkbox } from '@/components/form'
import AddLibraryModal from '@/components/domain/audiobook/AddLibraryModal.vue'
import ManualSearchModal from '@/components/domain/search/ManualSearchModal.vue'
import SuggestedBookCard from '@/components/domain/audiobook/SuggestedBookCard.vue'
import AcquisitionQueueTab from '@/components/domain/audiobook/AcquisitionQueueTab.vue'
import FoundBooksTab from '@/components/domain/audiobook/FoundBooksTab.vue'
import DiscoverTab from '@/components/domain/audiobook/DiscoverTab.vue'
import AutoGrabPanel from '@/components/domain/audiobook/AutoGrabPanel.vue'
import GrabOrderButton from '@/components/domain/audiobook/GrabOrderButton.vue'
import { useAutoGrabStore } from '@/stores/autoGrab'
import { useFoundBooksStore } from '@/stores/foundBooks'
import { apiService } from '@/services/api'
import { useToast } from '@/services/toastService'
import { buildCatalogMetadata, enrichCatalogMetadata } from '@/utils/catalogMetadata'
import { describeApiError, getAlreadyExistingAudiobook } from '@/utils/apiError'
import type {
  AudibleBookMetadata,
  Audiobook,
  AuthorSuggestionGroup,
  DiscoverCounts,
  DiscoverSource,
  SearchResult,
  SeriesSuggestionGroup,
  SuggestedBook,
  SuggestionRefreshStatus,
  SuggestionSnapshot,
} from '@/types'

type TabId = 'authors' | 'series' | 'related' | 'found' | 'discover' | 'abook' | 'usenet' | 'queue'

const toast = useToast()
const foundBooks = useFoundBooksStore()
const autoGrab = useAutoGrabStore()

const snapshot = ref<SuggestionSnapshot | null>(null)
const loading = ref(true)
const error = ref<string | null>(null)
const route = useRoute()
const router = useRouter()

const TAB_IDS: readonly TabId[] = [
  'authors',
  'series',
  'related',
  'found',
  'discover',
  'abook',
  'usenet',
  'queue',
]
const isTabId = (value: unknown): value is TabId => TAB_IDS.includes(value as TabId)

// The open tab lives in the path, so Back returns to the tab that was open and a
// link can name one. The bare route is the first tab.
const activeTab = computed<TabId>(() => (isTabId(route.params.tab) ? route.params.tab : 'authors'))

function openTab(tab: TabId) {
  if (tab === activeTab.value) return
  void router.push({ name: 'suggested', params: { tab } })
}
const pendingAddBook = ref<AudibleBookMetadata | null>(null)

// Whether adding from here also kicks off a release search. On by default - a
// suggestion someone acts on is one they want now - and remembered per browser.
const SEARCH_ON_ADD_KEY = 'listenarr.suggested.searchOnAdd'
const searchOnAdd = ref(readSearchOnAdd())
watch(searchOnAdd, (value) => {
  try {
    localStorage.setItem(SEARCH_ON_ADD_KEY, value ? '1' : '0')
  } catch {
    // Storage unavailable: the toggle still works for this visit.
  }
})

function readSearchOnAdd(): boolean {
  try {
    return localStorage.getItem(SEARCH_ON_ADD_KEY) !== '0'
  } catch {
    return true
  }
}

// Suggestions are for adding in bulk, so by default a book the background check found
// no release of is hidden; it is a toggle away, marked as not found. A book not checked
// yet stays, marked as being checked: unknown is not unavailable. Remembered per browser
// like the search toggle.
const SHOW_UNAVAILABLE_KEY = 'listenarr.suggested.showUnavailable'
const showUnavailable = ref(readFlag(SHOW_UNAVAILABLE_KEY, false))
watch(showUnavailable, (value) => {
  try {
    localStorage.setItem(SHOW_UNAVAILABLE_KEY, value ? '1' : '0')
  } catch {
    // Storage unavailable: the toggle still works for this visit.
  }
})

function readFlag(key: string, fallback: boolean): boolean {
  try {
    const value = localStorage.getItem(key)
    return value === null ? fallback : value === '1'
  } catch {
    return fallback
  }
}

const HIDDEN_MESSAGE =
  'No indexer holds a release of what is missing here. Show those books with "Show books with no release found".'

function notKnownUnavailable(book: SuggestedBook): boolean {
  return book.release?.found !== false
}

const shown = computed<{ authors: AuthorSuggestionGroup[]; series: SeriesSuggestionGroup[] }>(
  () => {
    const value = snapshot.value
    if (!value) return { authors: [], series: [] }
    if (showUnavailable.value) return { authors: value.authors, series: value.series }
    const keep = <T extends { missing: SuggestedBook[] }>(groups: T[]): T[] =>
      groups
        .map((group) => ({ ...group, missing: group.missing.filter(notKnownUnavailable) }))
        .filter((group) => group.missing.length > 0)
    return { authors: keep(value.authors), series: keep(value.series) }
  },
)

const refreshStatus = ref<SuggestionRefreshStatus | null>(null)
const refreshing = ref(false)
let refreshPoll: number | null = null

const tabs = computed(() => [
  {
    id: 'authors' as TabId,
    label: 'From your authors',
    count: shown.value.authors.reduce((n, g) => n + g.missing.length, 0),
  },
  {
    id: 'series' as TabId,
    label: 'From your series',
    count: shown.value.series.reduce((n, g) => n + g.missing.length, 0),
  },
  {
    id: 'related' as TabId,
    label: 'Authors like yours',
    count: snapshot.value?.relatedAuthors.length ?? 0,
  },
  {
    id: 'found' as TabId,
    label: 'Found on disk',
    count: foundBooks.readyItems.length,
  },
  // The outward-looking tabs count what can still be had, on the same rule the
  // lists themselves filter by: a book an indexer was asked about and had nothing
  // for is not something to go and look at. Ticking the box counts those too, so
  // the badge always equals the length of the list underneath it.
  {
    id: 'discover' as TabId,
    label: 'Discover',
    count: discoverCount('audible-charts'),
  },
  {
    id: 'abook' as TabId,
    label: 'Newly posted',
    count: discoverCount('abook-link'),
  },
  // What the own index holds. Listed whether or not one is set up: the tab says how to
  // set one up, which is the only place on this page that could.
  {
    id: 'usenet' as TabId,
    label: 'Own index',
    count: discoverCount('usenet-index'),
  },
  // The one count here that is a backlog rather than a page of results, which is why
  // it is worth showing: it is how many books are waiting on a verdict right now.
  {
    id: 'queue' as TabId,
    label: 'Queue',
    count: queueDepth.value,
  },
])

/**
 * How many books are waiting for a verdict, for the tab's own badge.
 *
 * Read here rather than taken from the tab's component: the number has to be on the
 * button before the tab is opened, which is the whole point of putting it there.
 */
const queueDepth = ref(0)
let queuePoll: number | null = null

async function readQueueDepth() {
  try {
    queueDepth.value = (await apiService.getAcquisitionQueue()).queued
  } catch {
    // A badge is not worth an error. Leave the last figure standing.
  }
}

/**
 * What the discovery tabs are holding, for their badges.
 *
 * Kept here rather than lifted out of the tab for the same reason as the queue depth:
 * a figure that only appears once the tab is open cannot be what makes anyone open it.
 * One request covers both sources, because the server reads the library once to answer
 * either of them.
 */
const discoverCounts = ref<DiscoverCounts[]>([])
let discoverPoll: number | null = null

function discoverCount(source: string): number {
  const counts = discoverCounts.value.find((entry) => entry.source === source)
  if (!counts) return 0
  return showUnavailable.value ? counts.total : counts.ready
}

async function readDiscoverCounts() {
  try {
    discoverCounts.value = await apiService.getDiscoverCounts()
  } catch {
    // A badge is not worth an error. Leave the last figure standing.
  }
}

/** The two tabs that fetch from a source rather than from the cached catalogues. */
/** The source behind the tab that is open, when it is one of the outward-looking ones. */
const discoverySource = computed<DiscoverSource | null>(() =>
  activeTab.value === 'discover'
    ? 'charts'
    : activeTab.value === 'abook' || activeTab.value === 'usenet'
      ? activeTab.value
      : null,
)
const isDiscoveryTab = computed(() => discoverySource.value !== null)

const uncovered = computed(() => {
  const c = snapshot.value?.coverage
  if (!c) return 0
  return c.authorsInLibrary - c.authorsWithCatalog + (c.seriesInLibrary - c.seriesWithCatalog)
})

// Groups open with a few cards; a 137-book catalog is a scroll, not a suggestion.
const PREVIEW_COUNT = 6
const expandedGroups = ref(new Set<string>())
const isExpanded = (key: string) => expandedGroups.value.has(key)
function toggleGroup(key: string) {
  const next = new Set(expandedGroups.value)
  if (!next.delete(key)) next.add(key)
  expandedGroups.value = next
}
function visibleBooks(key: string, books: SuggestedBook[]): SuggestedBook[] {
  return isExpanded(key) ? books : books.slice(0, PREVIEW_COUNT)
}

// Books added during this visit stay in place, marked, rather than vanishing
// from under the cursor; the next load drops them.
const addedKeys = ref(new Set<string>())
const addingKeys = ref(new Set<string>())
const showIgnored = ref(false)

async function ignore(book: SuggestedBook) {
  try {
    await apiService.ignoreSuggestion({ asin: book.asin, title: book.title, authors: book.authors })
    // Drop it from what is shown without a round trip; the list of ignored
    // books comes back with the next load.
    if (snapshot.value) {
      const drop = (books: SuggestedBook[]) => books.filter((b) => bookKey(b) !== bookKey(book))
      snapshot.value = {
        ...snapshot.value,
        authors: snapshot.value.authors
          .map((g) => ({ ...g, missing: drop(g.missing) }))
          .filter((g) => g.missing.length > 0),
        series: snapshot.value.series
          .map((g) => ({ ...g, missing: drop(g.missing) }))
          .filter((g) => g.missing.length > 0),
        ignored: [
          { key: bookKey(book), title: book.title, author: book.authors[0], dismissedAt: '' },
          ...snapshot.value.ignored,
        ],
      }
    }
  } catch (e) {
    toast.error('Could not ignore', describeApiError(e, 'The book is still suggested.'))
  }
}

async function restore(key: string) {
  try {
    await apiService.restoreSuggestion(key)
    await load()
  } catch (e) {
    toast.error('Could not restore', describeApiError(e, 'The book is still ignored.'))
  }
}
let pendingAddKey: string | null = null

function bookKey(book: SuggestedBook): string {
  return book.asin || `${book.title}|${book.authors[0] ?? ''}`
}

function formatBecause(names: string[]): string {
  if (names.length <= 2) return names.join(' and ')
  return `${names.slice(0, 2).join(', ')} and ${names.length - 2} more`
}

async function load() {
  loading.value = true
  error.value = null
  try {
    snapshot.value = await apiService.getSuggestions()
  } catch (e) {
    error.value = describeApiError(e, 'Suggestions could not be loaded.')
  } finally {
    loading.value = false
  }
}

async function pollRefresh() {
  try {
    const status = await apiService.getSuggestionRefreshStatus()
    const wasRunning = refreshStatus.value?.running ?? false
    refreshStatus.value = status
    if (status.running) {
      if (refreshPoll == null) {
        refreshPoll = window.setInterval(pollRefresh, 3000)
      }
      return
    }
    stopPolling()
    if (wasRunning) {
      // A refresh just finished: the cache has more in it than the page shows.
      await load()
    }
  } catch {
    stopPolling()
  }
}

function stopPolling() {
  if (refreshPoll != null) {
    window.clearInterval(refreshPoll)
    refreshPoll = null
  }
}

async function startRefresh() {
  refreshing.value = true
  try {
    refreshStatus.value = await apiService.refreshSuggestions()
    if (refreshStatus.value.total === 0) {
      toast.info(
        'Nothing to fetch',
        'Every author and series in your library already has a catalog.',
      )
    }
    await pollRefresh()
  } catch (e) {
    toast.error('Refresh not started', describeApiError(e, 'A refresh may already be running.'))
    await pollRefresh()
  } finally {
    refreshing.value = false
  }
}

function openAdd(book: SuggestedBook) {
  pendingAddKey = bookKey(book)
  pendingAddBook.value = buildCatalogMetadata(book)
}

/**
 * The card's Add button: add the book now with the page's defaults, the same
 * record the modal would build. Opening the card is how to change anything first.
 */
async function quickAdd(book: SuggestedBook) {
  await addSuggestion(book, { autoSearch: searchOnAdd.value })
}

/**
 * Adds the book monitored and returns the library record - the freshly created one,
 * or the one the server says it already holds. Null when the add failed; the toast
 * has already said why.
 */
async function addSuggestion(
  book: SuggestedBook,
  options: { autoSearch: boolean },
): Promise<Audiobook | null> {
  const key = bookKey(book)
  if (addingKeys.value.has(key)) return null
  addingKeys.value = new Set(addingKeys.value).add(key)
  try {
    const metadata = await enrichCatalogMetadata(book)
    const result = await apiService.addToLibrary(metadata, {
      monitored: true,
      autoSearch: options.autoSearch,
    })
    toast.success('Added', `"${metadata.title}" has been added to your library.`)
    markAdded(key, result.audiobook)
    return result.audiobook
  } catch (e) {
    const existing = getAlreadyExistingAudiobook(e)
    if (existing) {
      toast.success('Already added', `"${book.title}" is already in your library.`)
      markAdded(key, existing)
      return existing
    }
    toast.error('Not added', describeApiError(e, 'The book could not be added.'))
    return null
  } finally {
    const next = new Set(addingKeys.value)
    next.delete(key)
    addingKeys.value = next
  }
}

// The library record behind each card added this visit, so a search after the
// add can name the book without another round trip.
const addedAudiobooks = new Map<string, Audiobook>()

function markAdded(key: string, audiobook: Audiobook) {
  addedAudiobooks.set(key, audiobook)
  addedKeys.value = new Set(addedKeys.value).add(key)
}

const manualSearch = ref<{
  audiobook: Audiobook
  ensureAudiobookId: () => Promise<number>
} | null>(null)

/**
 * The card's magnifying glass. The search needs only a title and authors, so the
 * book is not added - and not monitored - until a release is actually sent to a
 * download client. Closing the modal without grabbing leaves the library as it
 * was; a suggestion that never becomes available is never followed.
 */
function searchFor(book: SuggestedBook) {
  const key = bookKey(book)
  const added = addedAudiobooks.get(key)
  manualSearch.value = {
    audiobook: added ?? searchStandIn(book),
    ensureAudiobookId: async () => {
      const audiobook =
        addedAudiobooks.get(key) ?? (await addSuggestion(book, { autoSearch: false }))
      if (!audiobook) throw new Error('The book could not be added to the library.')
      return audiobook.id
    },
  }
}

/** Enough of an Audiobook for the modal to search with: no id, nothing in the library. */
function searchStandIn(book: SuggestedBook): Audiobook {
  return {
    id: 0,
    title: book.title,
    authors: book.authors ?? [],
    asin: book.asin,
    imageUrl: book.imageUrl,
  } as Audiobook
}

function handleManualSearchDownloaded(result: SearchResult) {
  toast.success('Download Added', `${result.title} has been sent to your download client`)
  manualSearch.value = null
}

function handleAdded(audiobook: Audiobook) {
  if (pendingAddKey) {
    markAdded(pendingAddKey, audiobook)
  }
  pendingAddKey = null
  pendingAddBook.value = null
}

onMounted(async () => {
  void autoGrab.load()
  // The Queue badge, on the same reasoning as the Found one: a backlog figure that
  // only appears once the tab is open cannot be what makes anyone open it. Half a
  // minute, because the tab itself polls at five seconds when it is the one on show.
  void readQueueDepth()
  queuePoll = window.setInterval(readQueueDepth, 30000)
  // Same cadence, same reasoning, for the discovery badges.
  void readDiscoverCounts()
  discoverPoll = window.setInterval(readDiscoverCounts, 30000)
  // The Found pill counts what is offered on disk; loading it here means the count
  // is right before the tab is opened, and the tab's own mount reuses the store.
  await Promise.all([load(), pollRefresh(), foundBooks.load()])
})

onBeforeUnmount(() => {
  stopPolling()
  if (queuePoll !== null) window.clearInterval(queuePoll)
  if (discoverPoll !== null) window.clearInterval(discoverPoll)
})
</script>

<style scoped>
.suggested-view {
  padding: 1em;
}

.page-header {
  display: flex;
  justify-content: space-between;
  align-items: center;
  margin-bottom: 1rem;
  gap: 1rem;
  flex-wrap: wrap;
}

.page-header h1 {
  margin: 0;
  color: white;
  font-size: 2rem;
  display: flex;
  align-items: center;
  gap: 0.5rem;
}

.page-header h1 svg {
  color: #fcc419;
  width: 32px;
  height: 32px;
}

.header-actions {
  display: flex;
  align-items: center;
  gap: 1rem;
}

.search-on-add {
  color: #bbb;
  font-size: 0.85rem;
}

.refresh-progress {
  color: #aaa;
  font-size: 0.85rem;
}

.spinning {
  animation: spin 1.2s linear infinite;
}

@keyframes spin {
  to {
    transform: rotate(360deg);
  }
}

.coverage {
  color: #999;
  margin: 0 0 1.25rem;
  font-size: 0.9rem;
}

.coverage strong {
  color: #ddd;
}

.tabs {
  display: flex;
  gap: 0.25rem;
  border-bottom: 1px solid rgba(255, 255, 255, 0.08);
  margin-bottom: 1.5rem;
  overflow-x: auto;
}

.tab {
  background: none;
  border: none;
  border-bottom: 2px solid transparent;
  color: #aaa;
  padding: 0.6rem 0.9rem;
  cursor: pointer;
  display: flex;
  align-items: center;
  gap: 0.5rem;
  white-space: nowrap;
  font-size: 0.95rem;
}

.tab:hover {
  color: white;
}

.tab.active {
  color: white;
  border-bottom-color: var(--brand-500);
}

.group {
  margin-bottom: 2rem;
}

.group-header {
  display: flex;
  align-items: center;
  gap: 0.75rem;
  margin-bottom: 0.75rem;
  flex-wrap: wrap;
}

.group-title {
  color: white;
  font-size: 1.15rem;
  font-weight: 600;
  text-decoration: none;
}

.group-title:hover {
  text-decoration: underline;
}

.group-meta {
  color: #888;
  font-size: 0.85rem;
}

.cards {
  display: grid;
  grid-template-columns: repeat(2, minmax(0, 1fr));
  gap: 0.9rem;
}

@media (max-width: 900px) {
  .cards {
    grid-template-columns: minmax(0, 1fr);
  }
}

.autograb-tick {
  display: inline-flex;
  align-items: center;
  gap: 0.4rem;
  color: #bbb;
  font-size: 0.82rem;
  margin-bottom: 0.6rem;
  cursor: pointer;
}

.coverage .link-btn {
  margin-left: 0.5rem;
}

.ignored-list {
  display: flex;
  flex-direction: column;
  gap: 0.25rem;
  margin: -0.5rem 0 1.25rem;
  padding: 0.6rem 0.9rem;
  border-radius: 6px;
  background: rgba(255, 255, 255, 0.03);
  border: 1px solid rgba(255, 255, 255, 0.07);
}

.ignored-row {
  display: flex;
  align-items: baseline;
  gap: 0.75rem;
  font-size: 0.85rem;
}

.ignored-title {
  color: #ddd;
}

.ignored-author {
  color: #888;
}

.ignored-row .link-btn {
  margin-left: auto;
}

.monitor-pill {
  display: inline-flex;
  align-items: center;
  gap: 0.4rem;
  padding: 0.15rem 0.55rem;
  border-radius: 5px;
  border: 1px solid rgba(90, 162, 245, 0.45);
  background: rgba(90, 162, 245, 0.12);
  color: #7fb8ff;
  font-size: 0.72rem;
}

.monitor-pill i {
  width: 6px;
  height: 6px;
  border-radius: 50%;
  background: #7fb8ff;
}

.link-btn {
  background: none;
  border: none;
  padding: 0;
  color: #5aa2f5;
  font-size: 0.8rem;
  cursor: pointer;
}

.link-btn:hover {
  color: #7fb8ff;
}

.show-all {
  margin-left: auto;
}

.related-list {
  display: flex;
  flex-direction: column;
  gap: 0.25rem;
}

.related-row {
  display: flex;
  justify-content: space-between;
  gap: 1rem;
  padding: 0.6rem 0.9rem;
  border-radius: 6px;
  text-decoration: none;
  color: inherit;
  flex-wrap: wrap;
}

.related-row:hover {
  background: rgba(255, 255, 255, 0.05);
}

.related-name {
  color: white;
  font-weight: 500;
}

.related-because {
  color: #888;
  font-size: 0.85rem;
}
</style>
