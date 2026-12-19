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
  <div class="activity-view">
    <div class="page-header">
      <h1>
        <PhActivity />
        Activity
      </h1>
      <div class="activity-actions">
        <JobPriorityButton />
        <div class="filter-input-wrapper">
          <PhMagnifyingGlass class="filter-icon" />
          <input
            v-model="filterText"
            type="text"
            class="filter-input"
            placeholder="Filter activity..."
          />
          <button v-if="filterText" class="filter-clear" @click="filterText = ''">
            <PhX />
          </button>
        </div>
        <button class="btn btn-secondary" @click="refreshQueue" :disabled="loading">
          <component :is="loading ? PhSpinner : PhArrowClockwise" />
          Refresh
        </button>
      </div>
    </div>

    <div v-if="queueHealthClients.length > 0" class="queue-health-banner">
      <PhWarningCircle />
      <div class="queue-health-copy">
        <strong>{{ queueHealthTitle }}</strong>
        <span>{{ queueHealthMessage }}</span>
      </div>
    </div>

    <!-- Queue Grid -->
    <div
      v-if="filteredQueue.length > 0"
      ref="scrollContainer"
      :class="['queue-grid-container', { 'is-static': !useVirtualActivityList }]"
      @scroll="updateVisibleRange"
    >
      <div class="queue-header">
        <div class="col-title">Title</div>
        <div class="col-quality">Quality</div>
        <div class="col-language">Language</div>
        <div class="col-progress">Progress</div>
        <div class="col-eta">ETA</div>
        <div class="col-status">Status</div>
        <div class="col-actions"></div>
      </div>
      <div
        :class="['queue-body-spacer', { 'is-static': !useVirtualActivityList }]"
        :style="useVirtualActivityList ? { height: `${totalHeight}px` } : undefined"
      >
        <div
          :class="['queue-body', { 'is-static': !useVirtualActivityList }]"
          :style="useVirtualActivityList ? { transform: `translateY(${topPadding}px)` } : undefined"
        >
          <div
            v-for="item in visibleQueueItems"
            :key="item.id"
            v-memo="[
              item.id,
              item.status,
              item.progress,
              item.eta,
              item.downloadSpeed,
              item.downloadClient,
              item.actionLabel,
              item.actionDetail,
            ]"
            class="queue-row"
          >
            <div class="col-title">
              <div class="title-cell">
                <RouterLink
                  v-if="item.audiobookId"
                  :to="`/books/${item.audiobookId}`"
                  class="title-link"
                  >{{ getDisplayTitle(item) }}</RouterLink
                >
                <span v-else class="title-text">{{ getDisplayTitle(item) }}</span>
                <div class="action-cell">
                  <span
                    :class="['action-label', `action-${item.downloadClientType || 'download'}`]"
                  >
                    {{ getActionLabel(item) }}
                  </span>
                  <span v-if="getActionDetail(item)" class="action-detail">
                    {{ getActionDetail(item) }}
                  </span>
                </div>
              </div>
            </div>
            <div class="col-quality">
              <span v-if="item.quality && item.quality !== '*'" class="quality-tag">{{
                item.quality
              }}</span>
              <span v-else class="muted">-</span>
            </div>
            <div class="col-language">
              <span v-if="item.language" class="language-text">{{ item.language }}</span>
              <span v-else class="muted">-</span>
            </div>
            <div class="col-progress">
              <div class="progress-cell">
                <ProgressBar
                  :value="item.progress"
                  :downloaded="item.downloaded"
                  :total="item.size"
                  :showPercentage="item.downloadClientType === 'move'"
                  variant="activity"
                  height="small"
                  :animating="item.status === 'downloading' || item.status === 'moving'"
                />
              </div>
            </div>

            <div class="col-eta">
              <span v-if="item.eta" class="eta-text">{{ formatEta(item.eta) }}</span>
              <span v-else class="muted">-</span>
            </div>
            <div class="col-status">
              <button
                v-if="item.errorMessage"
                :class="['status-badge', item.status, 'status-badge-actionable']"
                :title="`${statusLabel(item)} — click for details`"
                @click="openBlockDetails(item)"
              >
                {{ statusLabel(item) }}
                <PhInfo class="status-badge-hint" />
              </button>
              <span v-else :class="['status-badge', item.status]">
                {{ statusLabel(item) }}
              </span>
              <span
                v-if="item.isStaleSnapshot"
                class="stale-badge"
                :title="getSnapshotStatusTitle(item)"
              >
                Cached
              </span>
            </div>
            <div class="col-actions">
              <button
                v-if="item.canRemove"
                class="btn-icon btn-danger-icon"
                @click="removeFromQueue(item)"
                title="Remove from Queue"
              >
                <PhX />
              </button>
              <button
                v-if="item.canCancel"
                class="btn-icon btn-danger-icon"
                :disabled="jobControlBusyId === item.id"
                :title="`Cancel this ${getActionLabel(item).toLowerCase()}`"
                @click="cancelJob(item)"
              >
                <PhArrowClockwise v-if="jobControlBusyId === item.id" class="ph-spin" />
                <PhProhibit v-else />
              </button>
              <button
                v-if="item.canDismiss"
                class="btn-icon"
                :disabled="jobControlBusyId === item.id"
                title="Clear this finished job out of Activity"
                @click="dismissJob(item)"
              >
                <PhArrowClockwise v-if="jobControlBusyId === item.id" class="ph-spin" />
                <PhTrash v-else />
              </button>
            </div>
          </div>
        </div>
      </div>
    </div>

    <!-- Empty State -->
    <EmptyState
      v-else-if="filteredQueue.length === 0 && !loading"
      :title="filterText ? 'No Matching Downloads' : 'No Active Downloads'"
      :message="
        filterText
          ? 'No downloads match your filter.'
          : 'Downloads will appear here when you send items to your download clients.'
      "
    >
      <template #icon>
        <PhQueue :size="48" />
      </template>
    </EmptyState>

    <!-- Loading State -->
    <LoadingState v-if="loading && queue.length === 0" message="Loading queue..." />

    <!-- Import Block Details Modal -->
    <div v-if="blockDetailsItem" class="modal-overlay" @click="blockDetailsItem = null">
      <div class="modal-content" @click.stop>
        <div class="modal-header">
          <h3>
            <PhWarningCircle />
            {{ blockDetailsHeading }}
          </h3>
          <button class="modal-close" @click="blockDetailsItem = null">
            <PhX />
          </button>
        </div>
        <div class="modal-body">
          <div class="remove-item-info">
            <strong>{{ getDisplayTitle(blockDetailsItem) }}</strong>
            <div class="item-details">
              <span v-if="blockDetailsItem.downloadClient">
                <PhDesktop />
                {{ blockDetailsItem.downloadClient }}
              </span>
            </div>
          </div>
          <ul class="block-reason-list">
            <li v-for="(line, index) in blockDetailLines" :key="index">{{ line }}</li>
          </ul>
          <p v-if="blockDetailsIsConversion" class="warning-text">
            <PhInfo />
            Retrying re-runs the conversion from the original files, which have been left exactly as
            they were. Nothing in the library was replaced.
          </p>
          <p v-else-if="blockDetailsTagJobHoldsFile" class="warning-text warning-text-urgent">
            <PhWarning />
            This book is missing a file until this job is retried. The tagged copy was written and
            checked, but could not be put back — it is being held and has not been deleted. Retrying
            publishes it.
          </p>
          <p v-else-if="blockDetailsTagKind === 'Audit'" class="warning-text">
            <PhInfo />
            Retrying listens to the book's opening and closing again. Nothing was written.
          </p>
          <p v-else-if="blockDetailsTagKind === 'Plan'" class="warning-text">
            <PhInfo />
            Retrying works out the chapter fix again. Nothing was written.
          </p>
          <p v-else-if="blockDetailsTagKind === 'Chapters'" class="warning-text">
            <PhInfo />
            Retrying rewrites the chapters again from the stored plan. The files were left exactly
            as they were.
          </p>
          <p v-else-if="blockDetailsIsTagging" class="warning-text">
            <PhInfo />
            Retrying re-reads the book's files and writes the tags again. The files were left
            exactly as they were.
          </p>
          <p v-else class="warning-text">
            <PhInfo />
            Retrying re-runs the import against the same files. If the path is not reachable from
            Listenarr, add a remote path mapping for this client in Settings first.
          </p>
        </div>
        <div class="modal-footer">
          <button class="btn btn-secondary" @click="blockDetailsItem = null">Close</button>
          <button
            v-if="blockDetailsItem.canRetryImport"
            class="btn btn-primary"
            :disabled="retryingImportId === blockDetailsItem.id"
            @click="retryImport(blockDetailsItem)"
          >
            <component
              :is="retryingImportId === blockDetailsItem.id ? PhSpinner : PhArrowClockwise"
            />
            {{ retryingImportId === blockDetailsItem.id ? 'Retrying...' : blockDetailsRetryLabel }}
          </button>
        </div>
      </div>
    </div>

    <!-- Remove Confirmation Modal -->
    <div v-if="showRemoveModal" class="modal-overlay" @click="showRemoveModal = false">
      <div class="modal-content" @click.stop>
        <div class="modal-header">
          <h3>
            <PhWarningCircle />
            Remove from Queue
          </h3>
          <button class="modal-close" @click="showRemoveModal = false">
            <PhX />
          </button>
        </div>
        <div class="modal-body">
          <p v-if="clientHasQueueEntry === null">Are you sure you want to remove this download?</p>
          <p v-else-if="clientHasQueueEntry === true">
            Are you sure you want to remove this download?
          </p>
          <p v-else>
            This download was not found in the selected download client's queue. Do you want to
            remove it from Listenarr only (this will delete the record from Listenarr's downloads)?
          </p>
          <div class="remove-item-info">
            <strong>{{ itemToRemove ? getDisplayTitle(itemToRemove) : '' }}</strong>
            <div class="item-details">
              <span v-if="itemToRemove?.downloadClient">
                <PhDesktop />
                {{ itemToRemove.downloadClient }}
              </span>
              <span>
                <PhChartBar />
                {{ itemToRemove?.progress.toFixed(1) }}% complete
              </span>
            </div>
          </div>
          <p class="warning-text" v-if="clientHasQueueEntry !== false">
            <PhInfo />
            This will remove the download from your download client. Files may or may not be deleted
            depending on your client settings.
          </p>
          <p class="warning-text" v-else>
            <PhInfo />
            The download was not found in the remote client's queue. Removing it here will only
            delete the Listenarr record (no action will be taken against the remote client).
          </p>
        </div>
        <div class="modal-footer">
          <button class="btn btn-secondary" @click="showRemoveModal = false">Cancel</button>
          <button class="btn btn-danger" @click="confirmRemove" :disabled="removing">
            <component :is="removing ? PhSpinner : PhTrash" />
            {{
              removing
                ? 'Removing...'
                : clientHasQueueEntry === false
                  ? 'Remove from Listenarr'
                  : 'Remove'
            }}
          </button>
        </div>
      </div>
    </div>
  </div>
</template>

<script setup lang="ts">
import { ref, computed, onMounted, onUnmounted, nextTick, unref, watch } from 'vue'
import {
  PhActivity,
  PhSpinner,
  PhArrowClockwise,
  PhDesktop,
  PhX,
  PhQueue,
  PhWarningCircle,
  PhWarning,
  PhInfo,
  PhChartBar,
  PhTrash,
  PhMagnifyingGlass,
  PhProhibit,
} from '@phosphor-icons/vue'
import { useToast } from '@/services/toastService'
import { errorTracking } from '@/services/errorTracking'
import { apiService } from '@/services/api'
import { signalRService } from '@/services/signalr'
import { useDownloadsStore } from '@/stores/downloads'
import { useLibraryStore } from '@/stores/library'
import { useMoveJobsStore, type TrackedMoveJob } from '@/stores/moveJobs'
import { useConversionJobsStore, type TrackedConversionJob } from '@/stores/conversionJobs'
import { useTagJobsStore, type TrackedTagJob } from '@/stores/tagJobs'
import { EmptyState, LoadingState, ProgressBar } from '@/components/base'
import JobPriorityButton from '@/components/domain/audiobook/JobPriorityButton.vue'
import { useConfigurationStore } from '@/stores/configuration'
import type { QueueClientStatus, QueueItem, QueueUpdatePayload, Download } from '@/types'
import { normalizeQueueSnapshot } from '@/utils/queueSnapshot'
import { sortActivity } from '@/utils/activityOrder'
import { failureReasonLabel } from '@/utils/downloadFailures'

const downloadsStore = useDownloadsStore()
const libraryStore = useLibraryStore()
const moveJobsStore = useMoveJobsStore()
const conversionJobsStore = useConversionJobsStore()
const tagJobsStore = useTagJobsStore()
const configStore = useConfigurationStore()

const filterText = ref('')
const queue = ref<QueueItem[]>([])
const queueClientStatuses = ref<QueueClientStatus[]>([])
const loading = ref(false)
const showRemoveModal = ref(false)
const clientHasQueueEntry = ref<boolean | null>(null)
const itemToRemove = ref<QueueItem | null>(null)
const removing = ref(false)
let unsubscribeQueue: (() => void) | null = null
let queueRefreshInterval: ReturnType<typeof setInterval> | null = null

const applyQueueSnapshot = (payload: QueueUpdatePayload | null | undefined) => {
  const snapshot = normalizeQueueSnapshot(payload)
  queue.value = snapshot.items
  queueClientStatuses.value = snapshot.clients
}

const formatSnapshotAge = (seconds?: number): string => {
  if (!seconds || seconds <= 0) return 'just now'
  if (seconds < 60) return `${seconds}s old`
  if (seconds < 3600) return `${Math.floor(seconds / 60)}m old`
  return `${Math.floor(seconds / 3600)}h old`
}

const formatSnapshotReason = (reason?: string): string => {
  if (!reason) return 'client issue'
  if (reason === 'timeout') return 'a timeout'
  if (reason === 'canceled') return 'a canceled request'
  return 'a client error'
}

const getSnapshotStatusTitle = (item: QueueItem): string => {
  if (!item.isStaleSnapshot) return ''

  const parts = ['Showing cached queue data']
  if (item.downloadClient) parts.push(`for ${item.downloadClient}`)
  if (item.snapshotAgeSeconds != null)
    parts.push(`captured ${formatSnapshotAge(item.snapshotAgeSeconds)}`)
  if (item.snapshotFailureReason)
    parts.push(`after ${formatSnapshotReason(item.snapshotFailureReason)}`)
  return parts.join(' ')
}

const queueHealthClients = computed(() => {
  if (queueClientStatuses.value.length > 0) {
    return queueClientStatuses.value
      .filter((client) => client.isStaleSnapshot || client.isUnavailable)
      .map((client) => ({
        id: client.clientId || client.clientName,
        name: client.clientName || 'Download client',
        ageSeconds: client.snapshotAgeSeconds,
        failureReason: client.snapshotFailureReason,
        snapshotState: client.snapshotState,
        isUnavailable: client.isUnavailable,
      }))
  }

  const map = new Map<
    string,
    {
      id: string
      name: string
      ageSeconds?: number
      failureReason?: string
      snapshotState?: string
      isUnavailable?: boolean
    }
  >()

  queue.value.forEach((item) => {
    if (!item.isStaleSnapshot) return

    const key = item.downloadClientId || item.downloadClient || item.id
    if (!map.has(key)) {
      map.set(key, {
        id: key,
        name: item.downloadClient || 'Download client',
        ageSeconds: item.snapshotAgeSeconds,
        failureReason: item.snapshotFailureReason,
        snapshotState: item.snapshotState,
        isUnavailable: false,
      })
    }
  })

  return Array.from(map.values())
})

const queueHealthTitle = computed(() => {
  return queueHealthClients.value.some((client) => client.isUnavailable)
    ? 'Some queue data is unavailable'
    : 'Using cached queue data'
})

const queueHealthMessage = computed(() => {
  return queueHealthClients.value
    .map((client) => {
      const parts = [client.name]
      if (client.isUnavailable) {
        parts.push('unavailable')
      } else if (client.snapshotState === 'cached') {
        parts.push('using cached data')
      }
      if (client.ageSeconds != null) parts.push(formatSnapshotAge(client.ageSeconds))
      if (client.failureReason) parts.push(`after ${formatSnapshotReason(client.failureReason)}`)
      return parts.join(' ')
    })
    .join(', ')
})

// Virtual scrolling setup
const scrollContainer = ref<HTMLElement | null>(null)
const ROW_HEIGHT = 37
const BUFFER_ROWS = 5
const MOBILE_ACTIVITY_BREAKPOINT = 768

const visibleRange = ref({ start: 0, end: 30 })

const isMobileActivityLayout = ref(false)
const useVirtualActivityList = computed(() => !isMobileActivityLayout.value)

const updateActivityLayoutMode = () => {
  if (typeof window === 'undefined') return

  if (typeof window.matchMedia === 'function') {
    isMobileActivityLayout.value = window.matchMedia(
      `(max-width: ${MOBILE_ACTIVITY_BREAKPOINT}px)`,
    ).matches
    return
  }

  isMobileActivityLayout.value = window.innerWidth <= MOBILE_ACTIVITY_BREAKPOINT
}

const visibleQueueItems = computed(() => {
  if (!useVirtualActivityList.value) {
    return filteredQueue.value
  }

  return filteredQueue.value.slice(visibleRange.value.start, visibleRange.value.end)
})

const updateVisibleRange = () => {
  if (!useVirtualActivityList.value) {
    visibleRange.value = { start: 0, end: filteredQueue.value.length }
    return
  }

  if (!scrollContainer.value) return

  const scrollTop = scrollContainer.value.scrollTop
  const viewportHeight = scrollContainer.value.clientHeight

  const firstVisibleIndex = Math.floor(scrollTop / ROW_HEIGHT)
  const visibleItemCount = Math.ceil(viewportHeight / ROW_HEIGHT)

  const startIndex = Math.max(0, firstVisibleIndex - BUFFER_ROWS)
  const endIndex = Math.min(
    firstVisibleIndex + visibleItemCount + BUFFER_ROWS,
    filteredQueue.value.length,
  )

  visibleRange.value = { start: startIndex, end: endIndex }
}

const totalHeight = computed(() => {
  return filteredQueue.value.length * ROW_HEIGHT
})

const topPadding = computed(() => {
  return visibleRange.value.start * ROW_HEIGHT
})

const syncActivityLayout = async () => {
  await nextTick()
  updateVisibleRange()
}

const handleViewportResize = () => {
  updateActivityLayoutMode()
  void syncActivityLayout()
}

// Convert Download to QueueItem format for unified display
const convertDownloadToQueueItem = (download: Download): QueueItem => {
  const statusMap: Record<string, string> = {
    Queued: 'queued',
    Downloading: 'downloading',
    Paused: 'paused',
    Processing: 'processing',
    Completed: 'completed',
    Ready: 'completed',
    ImportPending: 'importpending',
    ImportBlocked: 'importblocked',
    Moved: 'imported',
    Failed: 'failed',
  }
  const status = statusMap[download.status] ?? 'downloading'

  // A blocked import is the one state where the operator has to act, so the row
  // has to say why. Lead with the reason, then what it tried.
  const blockDetail = [download.importBlockReason, ...(download.importBlockMessages ?? [])]
    .filter((part): part is string => Boolean(part && part.trim()))
    .join(' — ')

  const clientName = (download as unknown as Record<string, unknown>)['downloadClientName'] as
    | string
    | undefined
  return {
    id: download.id,
    title: download.title,
    actionLabel: 'Download',
    actionDetail: clientName ?? download.downloadClientId ?? undefined,
    audiobookId: download.audiobookId,
    status: status,
    progress: download.progress,
    size: download.totalSize,
    downloaded: download.downloadedSize,
    downloadSpeed: 0,
    eta: undefined,
    quality: '',
    downloadClient: clientName ?? download.downloadClientId ?? 'Unknown Client',
    downloadClientId: download.downloadClientId,
    downloadClientType:
      (download.downloadClientId || '').toString().toUpperCase() === 'DDL' ? 'DDL' : 'external',
    addedAt: download.startedAt,
    canPause: false,
    canRemove: true,
    errorMessage: blockDetail || download.errorMessage,
    failureReason: download.failureReason,
    canRetryImport: status === 'importblocked',
  }
}

/**
 * What a job row calls its book when the library cannot name it - a book removed while
 * its job was queued, or a library that has not loaded.
 *
 * Not the action name. The action already has its own badge directly under the title,
 * so falling back to it produced rows reading "Convert to M4B" above "Convert to M4B",
 * which named neither the book nor which of several identical-looking rows this was.
 */
const unnamedBookLabel = (audiobookId?: number): string =>
  audiobookId ? `Audiobook #${audiobookId}` : 'Unknown audiobook'

const convertMoveJobToQueueItem = (job: TrackedMoveJob): QueueItem => ({
  id: `move:${job.jobId}`,
  title: unnamedBookLabel(job.audiobookId),
  audiobookId: job.audiobookId,
  status: job.status === 'Queued' || job.status === 'RetryScheduled' ? 'queued' : 'moving',
  progress: job.progress,
  size: 0,
  downloaded: 0,
  downloadSpeed: 0,
  eta: undefined,
  quality: '',
  actionLabel: 'Library move',
  actionDetail: job.phase || undefined,
  downloadClient: job.phase ? `Library move · ${job.phase}` : 'Library move',
  downloadClientId: 'LISTENARR_MOVE',
  downloadClientType: 'move',
  addedAt: '',
  errorMessage: job.error,
  canPause: false,
  canRemove: false,
})

/**
 * A conversion reports the same way an import does: one row, a progress bar while
 * it runs, and on failure a clickable status carrying the reason and a retry.
 */
/**
 * Seconds of work left, from how long this job has taken to reach where it is.
 *
 * Measured from when the work began, not from when it joined the queue: a book can
 * wait hours behind others, and measuring from there would report a remaining time
 * several times the real one.
 *
 * Progress tracks the encode across its whole range, so this estimates when the encode
 * finishes rather than when the job does. Publishing and tidying follow it and are
 * reported as 95 and 98, but they take about six seconds against a conversion averaging
 * five and a half minutes - so the estimate is short by roughly that, which is well
 * inside the noise of a variable-rate encode. Not worth padding for.
 */
const estimateRemainingSeconds = (
  startedAt: string | null | undefined,
  progress: number | undefined,
  isRunning: boolean,
): number | undefined => {
  if (!isRunning || !startedAt) return undefined

  const percent = typeof progress === 'number' ? progress : 0
  // Below a percent or so the sample is too small to divide by: a job three seconds in
  // would claim days.
  if (percent < 1 || percent >= 100) return undefined

  const started = new Date(startedAt).getTime()
  if (Number.isNaN(started)) return undefined

  const elapsedSeconds = (Date.now() - started) / 1000
  if (elapsedSeconds <= 0) return undefined

  const remaining = Math.round((elapsedSeconds * (100 - percent)) / percent)

  // A clock skew or a stalled job can produce something absurd; showing nothing beats
  // showing "412d".
  return remaining > 0 && remaining < 7 * 24 * 3600 ? remaining : undefined
}

const convertConversionJobToQueueItem = (job: TrackedConversionJob): QueueItem => {
  const failed = job.status === 'Failed'
  const repair = job.kind === 'Repair'
  const phaseLabel = CONVERSION_PHASE_LABELS[job.phase] ?? (repair ? 'Repairing' : 'Converting')
  // A repair runs for hours per file; "file 3 of 12" is the number worth watching.
  const fileDetail = repair
    ? job.sourceFileCount
      ? ` · file ${Math.min(job.completedSourceFiles + 1, job.sourceFileCount)} of ${job.sourceFileCount}`
      : ''
    : job.sourceFileCount
      ? ` · ${job.sourceFileCount} files`
      : ''
  const client = repair ? 'Audio repair' : 'MP3 to M4B'

  return {
    id: `conversion:${job.jobId}`,
    title: unnamedBookLabel(job.audiobookId),
    audiobookId: job.audiobookId,
    status: failed ? 'importblocked' : job.status === 'Running' ? 'processing' : 'queued',
    progress: job.progress,
    size: 0,
    downloaded: 0,
    downloadSpeed: 0,
    eta: estimateRemainingSeconds(job.startedAt, job.progress, job.status === 'Running'),
    quality: '',
    actionLabel: repair ? 'Repair audio' : 'Convert to M4B',
    actionDetail: failed ? undefined : `${phaseLabel}${fileDetail}`,
    downloadClient: failed ? client : `${client} · ${phaseLabel}${fileDetail}`,
    downloadClientId: 'LISTENARR_CONVERSION',
    downloadClientType: 'conversion',
    addedAt: job.enqueuedAt ?? '',
    errorMessage: job.error ?? undefined,
    canPause: false,
    canRemove: false,
    canCancel: job.status === 'Queued' || job.status === 'Running',
    canDismiss: job.status !== 'Queued' && job.status !== 'Running',
    canRetryImport: failed && job.canRetry,
  }
}

// Phase names come from the server as enum names; these are what an operator reads.
const CONVERSION_PHASE_LABELS: Record<string, string> = {
  None: 'Waiting',
  Probing: 'Reading source files',
  Enhancing: 'Enhancing through the model',
  Encoding: 'Encoding',
  Verifying: 'Verifying',
  Publishing: 'Publishing',
  RetiringSources: 'Tidying up sources',
}

/**
 * A tag write reports like a conversion: one row per book, a bar while it runs, and
 * on failure a clickable status carrying the reason and a retry.
 */
const convertTagJobToQueueItem = (job: TrackedTagJob): QueueItem => {
  const failed = job.status === 'Failed'
  const kind = TAG_KIND_LABELS[job.kind] ?? TAG_KIND_LABELS.Tags
  const phaseLabel = kind.phases[job.phase] ?? kind.phases.None

  return {
    id: `tagging:${job.jobId}`,
    title: unnamedBookLabel(job.audiobookId),
    audiobookId: job.audiobookId,
    status: failed ? 'importblocked' : job.status === 'Running' ? 'processing' : 'queued',
    progress: job.progress,
    size: 0,
    downloaded: 0,
    downloadSpeed: 0,
    eta: undefined,
    quality: '',
    actionLabel: kind.action,
    actionDetail: failed
      ? undefined
      : `${phaseLabel}${job.fileCount ? ` · ${job.fileCount} files` : ''}`,
    downloadClient: failed
      ? kind.client
      : `${kind.client} · ${phaseLabel}${job.fileCount ? ` · ${job.fileCount} files` : ''}`,
    downloadClientId: 'LISTENARR_TAGGING',
    downloadClientType: 'tagging',
    addedAt: job.enqueuedAt ?? '',
    errorMessage: job.error ?? undefined,
    canPause: false,
    canRemove: false,
    canCancel: job.status === 'Queued' || job.status === 'Running',
    canDismiss: job.status !== 'Queued' && job.status !== 'Running',
    canRetryImport: failed && job.canRetry,
  }
}

/**
 * The tag queue carries four kinds of job, and a row has to say which: a file being
 * rewritten and a book being listened to are not the same thing to see in a list.
 */
const TAG_KIND_LABELS: Record<
  string,
  { action: string; client: string; phases: Record<string, string> }
> = {
  Tags: {
    action: 'Write tags',
    client: 'Metadata tags',
    phases: {
      None: 'Waiting',
      Reading: 'Reading current tags',
      Writing: 'Writing tags',
      Verifying: 'Verifying',
      Publishing: 'Publishing',
    },
  },
  Chapters: {
    action: 'Repair chapters',
    client: 'Chapters',
    phases: {
      None: 'Waiting',
      Reading: 'Reading the file',
      Writing: 'Rewriting chapters',
      Verifying: 'Verifying',
      Publishing: 'Publishing',
    },
  },
  Plan: {
    action: 'Plan chapter fix',
    client: 'Chapters',
    phases: { None: 'Waiting', Reading: 'Working out the fix' },
  },
  Audit: {
    action: 'Transcribe',
    client: 'Transcript',
    phases: { None: 'Waiting', Reading: 'Listening to the opening and closing' },
  },
  AuditFurther: {
    action: 'Transcribe further',
    client: 'Transcript',
    phases: { None: 'Waiting', Reading: 'Hunting for the credits, out to five minutes' },
  },
  Cover: {
    action: 'Embed cover',
    client: 'Cover art',
    phases: {
      None: 'Waiting',
      Reading: 'Reading the file',
      Writing: 'Adding the cover',
      Verifying: 'Verifying',
      Publishing: 'Publishing',
    },
  },
  Probe: {
    action: 'Probe audio quality',
    client: 'Audio quality',
    phases: { None: 'Waiting', Reading: 'Listening for hiss, muffle and codec damage' },
  },
}

// Read user preference from configuration store
const showCompletedExternalDownloads = computed(
  () => configStore.applicationSettings?.showCompletedExternalDownloads ?? false,
)

// All activity items — unified list of queue + downloads
const isDirectDownload = (downloadClientId?: string): boolean =>
  (downloadClientId || '').toString().toUpperCase() === 'DDL'

const allActivityItems = computed(() => {
  const activeDownloadsList = unref(downloadsStore.activeDownloads || [])
  const failedDownloadsList = unref(downloadsStore.failedDownloads || [])

  // A download client reports 'completed' once *its* work is done, but Listenarr
  // may still have the import to do. The queue snapshot shadows our own record by
  // id, so without this the row is filtered out as completed and vanishes from
  // Activity while the sidebar badge keeps counting it.
  //
  // Only post-transfer states override the snapshot. While a file is still moving
  // the client is the fresher authority on transfer state, and a stale local
  // 'Downloading' must not override its 'completed' — these are the states the
  // client has no knowledge of at all, because they are ours.
  const ourPostTransferStates = new Set(['importpending', 'importblocked', 'processing'])
  const stillOurWork = new Map<string, QueueItem>()
  for (const download of [...activeDownloadsList, ...failedDownloadsList]) {
    const converted = convertDownloadToQueueItem(download)
    if (ourPostTransferStates.has(converted.status)) {
      stillOurWork.set(download.id, converted)
    }
  }

  const queueItems = queue.value.map((item) => {
    const ours = stillOurWork.get(item.id)
    if (!ours || item.status !== 'completed') return item

    // Keep the client's transfer figures, take our post-transfer state and the
    // detail that goes with it — without the reason and the retry, the row tells
    // the operator something is wrong but nothing about what or what to do.
    return {
      ...item,
      status: ours.status,
      errorMessage: ours.errorMessage ?? item.errorMessage,
      canRetryImport: ours.canRetryImport,
    }
  })
  const trackedQueueIds = new Set(queueItems.map((item) => item.id))

  const ddlDownloadItems = activeDownloadsList
    .filter((d) => isDirectDownload(d.downloadClientId))
    .filter((d) => !trackedQueueIds.has(d.id))
    .map(convertDownloadToQueueItem)

  const failedDDLItems = failedDownloadsList
    .filter((d) => isDirectDownload(d.downloadClientId))
    .filter((d) => !trackedQueueIds.has(d.id))
    .map(convertDownloadToQueueItem)

  const externalActiveDownloads = activeDownloadsList
    .filter((d) => d.downloadClientId && !isDirectDownload(d.downloadClientId))
    .filter((d) => !trackedQueueIds.has(d.id))
    .map(convertDownloadToQueueItem)

  let combined = [...queueItems, ...ddlDownloadItems, ...failedDDLItems, ...externalActiveDownloads]

  if (showCompletedExternalDownloads.value) {
    const completedExternal = (downloadsStore.completedDownloads || [])
      .filter(
        (d) => d.downloadClientId && (d.downloadClientId || '').toString().toUpperCase() !== 'DDL',
      )
      .map(convertDownloadToQueueItem)

    const map = new Map<string, QueueItem>()
    for (const it of combined) map.set(it.id, it)
    for (const it of completedExternal) {
      if (!map.has(it.id)) map.set(it.id, it)
    }

    combined = Array.from(map.values())
  } else {
    combined = combined.filter((it) => {
      if (
        (it.downloadClientType || '').toString().toLowerCase() !== 'ddl' &&
        it.status === 'completed'
      )
        return false
      return true
    })
  }

  // Also include completed external downloads from the downloads store
  // so completed items are visible in the unified table
  const completedExternal = (downloadsStore.completedDownloads || [])
    .filter(
      (d) => d.downloadClientId && (d.downloadClientId || '').toString().toUpperCase() !== 'DDL',
    )
    .map(convertDownloadToQueueItem)

  const failedFromDownloads = (downloadsStore.failedDownloads || []).map(convertDownloadToQueueItem)

  const finalMap = new Map<string, QueueItem>()
  for (const job of moveJobsStore.trackedJobs) {
    if (
      job.status !== 'Completed' &&
      job.status !== 'Failed' &&
      job.status !== 'NeedsAttention' &&
      job.status !== 'Superseded'
    ) {
      const item = convertMoveJobToQueueItem(job)
      finalMap.set(item.id, item)
    }
  }
  // Active conversions, plus failed ones: a failure the operator has to act on
  // must stay on screen. Completed conversions drop out like any finished work.
  for (const job of conversionJobsStore.jobs) {
    if (job.status === 'Completed' || job.status === 'Cancelled' || job.status === 'Superseded') {
      continue
    }

    const item = convertConversionJobToQueueItem(job)
    finalMap.set(item.id, item)
  }
  // Same rule for tag writes, and one more reason to keep failures on screen: a
  // failed one may be holding the only copy of a library file it already removed.
  for (const job of tagJobsStore.jobs) {
    if (job.status === 'Completed' || job.status === 'Cancelled' || job.status === 'Superseded') {
      continue
    }

    const item = convertTagJobToQueueItem(job)
    finalMap.set(item.id, item)
  }
  for (const it of combined) finalMap.set(it.id, it)
  for (const it of completedExternal) if (!finalMap.has(it.id)) finalMap.set(it.id, it)
  for (const it of failedFromDownloads) if (!finalMap.has(it.id)) finalMap.set(it.id, it)

  return sortActivity(Array.from(finalMap.values()))
})

// Build a lookup map from audiobook ID -> title for resolving friendly names
const audiobookTitleMap = computed(() => {
  const map = new Map<number, string>()
  for (const ab of libraryStore.audiobooks) {
    if (ab.id && ab.title) map.set(ab.id, ab.title)
  }
  return map
})

/**
 * Re-read the library when a row names a book it does not hold. The list is fetched once
 * on mount, so a fetch that failed - the server restarting under an open tab - or a book
 * imported since left every such row reading "Audiobook #152" until a reload. Throttled:
 * a book removed while its job was queued is never going to appear.
 */
const LIBRARY_REFETCH_INTERVAL_MS = 60_000
let lastLibraryRefetch = 0
const hasUnnamedRows = computed(() =>
  allActivityItems.value.some(
    (item) => item.audiobookId && !audiobookTitleMap.value.has(item.audiobookId),
  ),
)
const refetchLibraryIfRowsUnnamed = async () => {
  const now = Date.now()
  if (!hasUnnamedRows.value || now - lastLibraryRefetch < LIBRARY_REFETCH_INTERVAL_MS) return
  lastLibraryRefetch = now
  try {
    await libraryStore.fetchLibrary()
  } catch {
    // The row keeps its numbered label; the next refresh tries again.
  }
}
// A new row arrives over SignalR between refreshes, so react to it as well.
watch(hasUnnamedRows, refetchLibraryIfRowsUnnamed)

const getDisplayTitle = (item: QueueItem): string => {
  if (item.audiobookId) {
    const abTitle = audiobookTitleMap.value.get(item.audiobookId)
    if (abTitle) return abTitle
  }
  return item.title
}

/**
 * What is happening to this book. Queue-snapshot rows arrive from the server without
 * an explicit label, so fall back to the client type rather than leaving the row
 * silent about what it is doing.
 */
const ACTION_LABELS_BY_TYPE: Record<string, string> = {
  move: 'Library move',
  conversion: 'Convert to M4B',
  tagging: 'Write tags',
}

const getActionLabel = (item: QueueItem): string =>
  item.actionLabel ??
  ACTION_LABELS_BY_TYPE[(item.downloadClientType || '').toLowerCase()] ??
  'Download'

const getActionDetail = (item: QueueItem): string | undefined => {
  if (item.actionDetail) return item.actionDetail
  // For a download the client is the useful detail; it is never shown in the row today.
  const client = item.downloadClient
  if (!client || client === 'Unknown Client') return undefined
  return getActionLabel(item) === 'Download' ? client : undefined
}

// Filter by text search across title, client, status
const filteredQueue = computed(() => {
  const text = filterText.value.trim().toLowerCase()
  if (!text) return allActivityItems.value

  return allActivityItems.value.filter((item) => {
    const displayTitle = getDisplayTitle(item)
    return (
      (displayTitle && displayTitle.toLowerCase().includes(text)) ||
      (item.title && item.title.toLowerCase().includes(text)) ||
      (item.downloadClient && item.downloadClient.toLowerCase().includes(text)) ||
      getActionLabel(item).toLowerCase().includes(text) ||
      (getActionDetail(item) ?? '').toLowerCase().includes(text) ||
      (item.status && item.status.toLowerCase().includes(text)) ||
      (item.quality && item.quality.toLowerCase().includes(text))
    )
  })
})

const retryingImportId = ref<string | null>(null)
const blockDetailsItem = ref<QueueItem | null>(null)

// The row is a single fixed-height line, so the reason lives here where it has
// room to wrap and sit next to the action it calls for.
const blockDetailLines = computed(() =>
  (blockDetailsItem.value?.errorMessage ?? '')
    .split(' — ')
    .map((line) => line.trim())
    .filter(Boolean),
)

const blockDetailsIsConversion = computed(
  () => blockDetailsItem.value?.id.startsWith('conversion:') ?? false,
)

const blockDetailsIsTagging = computed(
  () => blockDetailsItem.value?.id.startsWith('tagging:') ?? false,
)

/** Which kind of tag-queue job the dialog is about, so it can speak about the right thing. */
const blockDetailsTagKind = computed(() => {
  const id = blockDetailsItem.value?.id
  if (!id?.startsWith('tagging:')) return null
  const jobId = id.slice('tagging:'.length).toLowerCase()
  return tagJobsStore.jobs.find((job) => job.jobId.toLowerCase() === jobId)?.kind ?? 'Tags'
})

const blockDetailsHeading = computed(() => {
  if (!blockDetailsItem.value) return ''
  if (blockDetailsIsConversion.value) return 'Conversion Failed'
  switch (blockDetailsTagKind.value) {
    case 'Audit':
      return 'Transcription Failed'
    case 'Plan':
      return 'Chapter Planning Failed'
    case 'Chapters':
      return 'Chapter Repair Failed'
    case 'Tags':
      return 'Tag Write Failed'
    default:
      return formatStatus(blockDetailsItem.value.status)
  }
})

const blockDetailsRetryLabel = computed(() =>
  blockDetailsIsConversion.value || blockDetailsIsTagging.value ? 'Retry' : 'Retry Import',
)

/**
 * Whether the failed tag write is holding a library file's only copy. That is not an
 * ordinary failure and must not read like one: the book is missing a file until this
 * job is retried.
 */
const blockDetailsTagJobHoldsFile = computed(() => {
  const id = blockDetailsItem.value?.id
  if (!id?.startsWith('tagging:')) return false
  const jobId = id.slice('tagging:'.length).toLowerCase()
  return tagJobsStore.jobs.some(
    (job) => job.jobId.toLowerCase() === jobId && job.holdingUnpublishedFile,
  )
})

const openBlockDetails = (item: QueueItem) => {
  blockDetailsItem.value = item
}

/**
 * The sentence the server gave for refusing, when it gave one.
 *
 * A refusal arrives two ways: a body saying `queued: false` with a reason, or a 409
 * carrying the same JSON as the error's body. Both used to be dropped on the floor,
 * so pressing Retry on a job the server would not re-run looked like a dead button.
 */
const refusalReason = (result: unknown, err?: unknown): string | null => {
  const fromResult = (result as { queued?: boolean; reason?: string } | undefined) ?? undefined
  if (fromResult && fromResult.queued === false) {
    return fromResult.reason ?? 'The server would not queue it again.'
  }

  const body = (err as { body?: unknown } | undefined)?.body
  if (typeof body === 'string' && body.length > 0) {
    try {
      const parsed = JSON.parse(body) as { reason?: string }
      if (parsed?.reason) return parsed.reason
    } catch {
      // Not JSON; fall through to the error's own message.
    }
  }

  return null
}

const retryImport = async (item: QueueItem) => {
  retryingImportId.value = item.id
  const toast = useToast()
  try {
    let result: unknown
    if (item.id.startsWith('conversion:')) {
      result = await conversionJobsStore.retry(item.id.slice('conversion:'.length))
    } else if (item.id.startsWith('tagging:')) {
      result = await tagJobsStore.retry(item.id.slice('tagging:'.length))
    } else {
      result = await apiService.retryImport(item.id)
    }

    const refused = refusalReason(result)
    if (refused) {
      toast.warning('Not queued again', refused)
      return
    }

    blockDetailsItem.value = null
    await refreshQueue()
  } catch (err) {
    const refused = refusalReason(undefined, err)
    toast.warning(
      refused ? 'Not queued again' : 'Retry failed',
      refused ?? (err instanceof Error ? err.message : String(err)),
    )
    errorTracking.captureException(err as Error, {
      component: 'ActivityView',
      operation: 'retryImport',
    })
  } finally {
    retryingImportId.value = null
  }
}

/**
 * Conversion and tagging rows carry their job id in the row id, because a row is
 * synthesised from a job rather than fetched as one. This is what turns it back.
 */
const jobControlTargetFor = (
  item: QueueItem,
): { kind: 'conversion' | 'tagging'; jobId: string } | null => {
  const id = String(item.id || '')
  if (id.startsWith('conversion:'))
    return { kind: 'conversion', jobId: id.slice('conversion:'.length) }
  if (id.startsWith('tagging:')) return { kind: 'tagging', jobId: id.slice('tagging:'.length) }
  return null
}

const jobControlBusyId = ref<string | null>(null)

/**
 * A refusal is the interesting case: the server declines when a tag write is holding
 * the book's only copy, and the operator needs that reason rather than a row that
 * silently stays put.
 */
const runJobControl = async (item: QueueItem, action: 'cancel' | 'dismiss'): Promise<void> => {
  const target = jobControlTargetFor(item)
  if (!target || jobControlBusyId.value) return

  jobControlBusyId.value = item.id
  const toast = useToast()
  try {
    const call =
      action === 'cancel'
        ? target.kind === 'conversion'
          ? apiService.cancelConversion(target.jobId)
          : apiService.cancelTagWrite(target.jobId)
        : target.kind === 'conversion'
          ? apiService.dismissConversion(target.jobId)
          : apiService.dismissTagWrite(target.jobId)

    const result = await call
    if (result?.ok === false) {
      toast.error(
        action === 'cancel' ? 'Could not cancel' : 'Could not dismiss',
        result.reason || 'The server declined.',
      )
      return
    }

    if (target.kind === 'conversion') {
      conversionJobsStore.forget(target.jobId)
    } else {
      tagJobsStore.forget(target.jobId)
    }
  } catch (err) {
    errorTracking.captureException(err as Error, {
      component: 'ActivityView',
      operation: action === 'cancel' ? 'cancelJob' : 'dismissJob',
      metadata: { jobId: target.jobId, kind: target.kind },
    })
    toast.error(
      action === 'cancel' ? 'Could not cancel' : 'Could not dismiss',
      err instanceof Error ? err.message : String(err),
    )
  } finally {
    jobControlBusyId.value = null
  }
}

const cancelJob = (item: QueueItem) => runJobControl(item, 'cancel')
const dismissJob = (item: QueueItem) => runJobControl(item, 'dismiss')

const refreshQueue = async () => {
  loading.value = true
  try {
    const [queueSnapshot] = await Promise.all([
      apiService.getQueue(),
      downloadsStore.loadDownloads(),
    ])
    applyQueueSnapshot(queueSnapshot)
    await refetchLibraryIfRowsUnnamed()
  } catch (err) {
    errorTracking.captureException(err as Error, {
      component: 'ActivityView',
      operation: 'refreshQueue',
    })
  } finally {
    loading.value = false
  }
}

const removeFromQueue = async (item: QueueItem) => {
  itemToRemove.value = item

  if (
    (item.downloadClientId || '').toString().toUpperCase() === 'DDL' ||
    (item.downloadClientType || '').toString().toUpperCase() === 'DDL'
  ) {
    clientHasQueueEntry.value = true
    showRemoveModal.value = true
    return
  }

  const found = queue.value.some((q) => q.id === item.id)
  clientHasQueueEntry.value = found
  showRemoveModal.value = true
}

const confirmRemove = async () => {
  if (!itemToRemove.value) return

  removing.value = true
  try {
    if (
      (itemToRemove.value.downloadClientId || '').toString().toUpperCase() === 'DDL' ||
      (itemToRemove.value.downloadClientType || '').toString().toUpperCase() === 'DDL'
    ) {
      await apiService.cancelDownload(itemToRemove.value.id)
      await downloadsStore.loadDownloads()
    } else {
      if (clientHasQueueEntry.value === false) {
        await apiService.cancelDownload(itemToRemove.value.id)
        await downloadsStore.loadDownloads()
      } else {
        await apiService.removeFromQueue(itemToRemove.value.id, itemToRemove.value.downloadClientId)
        await refreshQueue()
      }
    }

    showRemoveModal.value = false
    itemToRemove.value = null
    clientHasQueueEntry.value = null
  } catch (err) {
    errorTracking.captureException(err as Error, {
      component: 'ActivityView',
      operation: 'removeFromQueue',
    })
    const toast = useToast()
    toast.error('Remove failed', (err as Error).message)
  } finally {
    removing.value = false
  }
}

const formatStatus = (status: string): string => {
  const labels: Record<string, string> = {
    downloading: 'Downloading',
    queued: 'Queued',
    paused: 'Paused',
    completed: 'Completed',
    failed: 'Failed',
    processing: 'Processing',
    moving: 'Moving',
    importpending: 'Importing',
    importblocked: 'Import Blocked',
    imported: 'Imported',
  }
  return labels[status] ?? status.charAt(0).toUpperCase() + status.slice(1)
}

/**
 * What the row's badge says. A failure names itself - "Damaged", "Health" - because a
 * page of rows all reading "Failed" cannot be triaged without opening every one.
 */
const statusLabel = (item: QueueItem): string => {
  if (item.status === 'failed') {
    const reason = failureReasonLabel(item.failureReason)
    if (reason) return reason
  }
  return formatStatus(item.status)
}

const formatEta = (seconds: number): string => {
  if (seconds < 60) return `${seconds}s`
  if (seconds < 3600) return `${Math.floor(seconds / 60)}m`
  if (seconds < 86400) return `${Math.floor(seconds / 3600)}h ${Math.floor((seconds % 3600) / 60)}m`
  return `${Math.floor(seconds / 86400)}d`
}

// Subscribe to SignalR for real-time updates
onMounted(async () => {
  moveJobsStore.start()
  conversionJobsStore.start()
  tagJobsStore.start()
  updateActivityLayoutMode()
  if (typeof window !== 'undefined') {
    window.addEventListener('resize', handleViewportResize, { passive: true })
  }

  await downloadsStore.loadDownloads()
  await configStore.loadApplicationSettings()

  // Rows name their book through this store, so without it every conversion, move and
  // tag row falls back to its action name - a list of "Convert to M4B" above badges
  // already saying "Convert to M4B". Activity is reachable directly, so it cannot
  // assume the library page has been visited. The fetch de-duplicates itself, so
  // arriving with it already loaded costs nothing.
  if (libraryStore.audiobooks.length === 0) {
    try {
      await libraryStore.fetchLibrary()
    } catch {
      // A row falling back to "Audiobook #267" is a worse label, not a broken page.
    }
  }

  unsubscribeQueue = signalRService.onQueueUpdate((updatedQueue) => {
    applyQueueSnapshot(updatedQueue)
  })

  await refreshQueue()
  await syncActivityLayout()

  queueRefreshInterval = setInterval(async () => {
    try {
      await refreshQueue()
    } catch (err) {
      errorTracking.captureException(err as Error, {
        component: 'ActivityView',
        operation: 'queueRefreshInterval',
      })
    }
  }, 30000)
})

onUnmounted(() => {
  if (typeof window !== 'undefined') {
    window.removeEventListener('resize', handleViewportResize)
  }

  if (unsubscribeQueue) {
    unsubscribeQueue()
  }

  if (queueRefreshInterval) {
    clearInterval(queueRefreshInterval)
    queueRefreshInterval = null
  }
})
</script>

<style scoped>
.activity-view {
  padding: 1em;
}

.page-header {
  display: flex;
  justify-content: space-between;
  align-items: center;
  margin-bottom: 0.75rem;
  flex-wrap: wrap;
  gap: 0.75rem;
}

.page-header h1 {
  margin: 0;
  color: white;
  font-size: 2rem;
  display: flex;
  align-items: center;
  gap: 0.5rem;
  font-weight: 500;
}

.page-header h1 svg {
  width: 32px;
  height: 32px;
}

.activity-actions {
  display: flex;
  gap: 0.75rem;
  align-items: center;
}

.filter-input-wrapper {
  position: relative;
  display: flex;
  align-items: center;
}

.filter-icon {
  position: absolute;
  left: 0.75rem;
  color: #868e96;
  width: 16px;
  height: 16px;
  pointer-events: none;
}

.filter-input {
  background: #2a2a2a;
  border: 1px solid rgba(255, 255, 255, 0.1);
  border-radius: 6px;
  color: #fff;
  padding: 0.5rem 2rem 0.5rem 2.25rem;
  font-size: 0.875rem;
  width: 220px;
  height: var(--control-height, 40px);
  box-sizing: border-box;
  transition:
    border-color 0.2s,
    box-shadow 0.2s;
}

.filter-input::placeholder {
  color: #868e96;
}

.filter-input:focus {
  outline: none;
  border-color: #4dabf7;
  box-shadow: 0 0 0 2px rgba(77, 171, 247, 0.15);
}

.filter-clear {
  position: absolute;
  right: 0.5rem;
  background: none;
  border: none;
  color: #868e96;
  cursor: pointer;
  padding: 0.25rem;
  border-radius: 4px;
  display: flex;
  align-items: center;
  justify-content: center;
  transition: color 0.2s;
}

.filter-clear:hover {
  color: #fa5252;
  background: rgba(250, 82, 82, 0.15);
}

.filter-clear svg {
  width: 14px;
  height: 14px;
}

/* Queue health banner */
.queue-health-banner {
  display: flex;
  align-items: flex-start;
  gap: 0.75rem;
  padding: 0.9rem 1rem;
  margin-bottom: 1rem;
  border: 1px solid rgba(217, 119, 6, 0.28);
  background: rgba(245, 158, 11, 0.12);
  color: var(--color-text, #1f2937);
  border-radius: 0.85rem;
}

.queue-health-copy {
  display: flex;
  flex-direction: column;
  gap: 0.2rem;
}

.queue-health-copy strong {
  font-size: 0.95rem;
}

.queue-health-copy span {
  font-size: 0.88rem;
  opacity: 0.86;
}

/* Grid container with virtual scrolling */
.queue-grid-container {
  height: calc(100vh - 200px);
  overflow-y: auto;
  position: relative;
  border: 1px solid rgba(255, 255, 255, 0.06);
  border-radius: 6px;
  background: #1e1e1e;
}

.queue-grid-container.is-static {
  height: auto;
  overflow-y: visible;
}

/* Desktop grid columns shared by header and rows */
.queue-header,
.queue-row {
  display: grid;
  grid-template-columns:
    minmax(0, 3fr) minmax(0, 1fr) minmax(0, 1fr) minmax(0, 2fr) minmax(0, 1fr)
    minmax(0, 1fr) 40px;
  align-items: center;
}

.queue-header {
  position: sticky;
  top: 0;
  z-index: 2;
  background: #252525;
  padding: 0.5rem 0;
  border-bottom: 1px solid rgba(255, 255, 255, 0.08);
}

.queue-header > div {
  padding: 0 0.75rem;
  font-size: 0.75rem;
  font-weight: 600;
  text-transform: uppercase;
  letter-spacing: 0.5px;
  color: #868e96;
  white-space: nowrap;
}

.queue-body-spacer {
  position: relative;
  width: 100%;
}

.queue-body-spacer.is-static {
  position: static;
}

.queue-body {
  position: absolute;
  top: 0;
  left: 0;
  width: 100%;
  overflow: hidden;
}

.queue-body.is-static {
  position: static;
}

/* Grid rows */
.queue-row {
  transition: background-color 0.15s;
}

.queue-row:hover {
  background-color: rgba(255, 255, 255, 0.03);
}

.queue-row > div {
  padding: 0.5rem 0.75rem;
  font-size: 0.85rem;
  color: #adb5bd;
  border-bottom: 1px solid rgba(255, 255, 255, 0.04);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
  display: flex;
  align-items: center;
  align-self: stretch;
}

/* Progress column needs visible overflow for its flex layout */
.queue-row > .col-progress {
  overflow: visible;
}

/* Actions column: center the button */
.queue-row > .col-actions {
  justify-content: center;
  overflow: visible;
}

/* Title cell */
.title-cell {
  display: flex;
  /* The action sits under the book title, so the cell stacks rather than sits in a row. */
  flex-direction: column;
  align-items: flex-start;
  gap: 0.2rem;
  min-width: 0;
}

.action-cell {
  display: flex;
  align-items: baseline;
  gap: 0.4rem;
  min-width: 0;
  max-width: 100%;
}

/* Colour separates the kinds of work at a glance; the word itself carries the meaning. */
.action-label {
  flex-shrink: 0;
  font-size: 0.68rem;
  font-weight: 600;
  text-transform: uppercase;
  letter-spacing: 0.03em;
  padding: 0.05rem 0.35rem;
  border-radius: 3px;
  color: #a5d8ff;
  background-color: rgba(77, 171, 247, 0.12);
  border: 1px solid rgba(77, 171, 247, 0.35);
}

.action-label.action-conversion {
  color: #d0bfff;
  background-color: rgba(151, 117, 250, 0.12);
  border-color: rgba(151, 117, 250, 0.35);
}

.action-label.action-tagging {
  color: #b2f2bb;
  background-color: rgba(81, 207, 102, 0.12);
  border-color: rgba(81, 207, 102, 0.35);
}

.action-label.action-move {
  color: #ffd8a8;
  background-color: rgba(255, 169, 77, 0.12);
  border-color: rgba(255, 169, 77, 0.35);
}

.action-detail {
  font-size: 0.75rem;
  color: #868e96;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.title-text,
.title-link {
  color: white;
  font-weight: 500;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.title-link {
  text-decoration: none;
}

.title-link:hover {
  color: #4dabf7;
}

.quality-tag {
  flex-shrink: 0;
  font-size: 0.7rem;
  padding: 0.1rem 0.4rem;
  border-radius: 4px;
  background: rgba(81, 207, 102, 0.12);
  color: #51cf66;
  font-weight: 500;
}

/* Language cell */
.language-text {
  color: #adb5bd;
  font-size: 0.8rem;
}

/* Progress cell */
.progress-cell {
  display: flex;
  align-items: center;
  gap: 0.5rem;
  width: 100%;
  min-width: 0;
}

.progress-cell :deep(.progress-wrapper) {
  flex: 1;
  min-width: 0;
}

.progress-label {
  font-size: 0.8rem;
  font-weight: 500;
  color: white;
  white-space: nowrap;
  min-width: 40px;
  text-align: right;
}

/* Size */
.size-text {
  font-size: 0.8rem;
  color: #868e96;
}

/* Speed */
.speed-text {
  color: #51cf66;
  font-size: 0.8rem;
}

/* ETA */
.eta-text {
  color: #ffd43b;
  font-size: 0.8rem;
}

.muted {
  color: #495057;
  font-size: 0.8rem;
}

/* Status badges */
.status-badge-actionable {
  display: inline-flex;
  align-items: center;
  gap: 0.3rem;
  border: none;
  font: inherit;
  cursor: pointer;
}

.status-badge-actionable:hover,
.status-badge-actionable:focus-visible {
  filter: brightness(1.25);
}

.status-badge-hint {
  flex-shrink: 0;
  opacity: 0.75;
}

.block-reason-list {
  margin: 0.75rem 0 0;
  padding-left: 1.1rem;
  display: flex;
  flex-direction: column;
  gap: 0.35rem;
  line-height: 1.45;
  overflow-wrap: anywhere;
}

.status-badge {
  padding: 0.2rem 0.5rem;
  border-radius: 4px;
  font-size: 0.7rem;
  font-weight: 600;
  text-transform: uppercase;
  letter-spacing: 0.3px;
  display: inline-block;
}

.status-badge.completed {
  background-color: rgba(81, 207, 102, 0.15);
  color: #51cf66;
}

.status-badge.downloading {
  background-color: rgba(77, 171, 247, 0.15);
  color: #4dabf7;
}

.status-badge.failed {
  background-color: rgba(250, 82, 82, 0.15);
  color: #fa5252;
}

.status-badge.paused {
  background-color: rgba(255, 212, 59, 0.15);
  color: #ffd43b;
}

.status-badge.queued {
  background-color: rgba(134, 142, 150, 0.15);
  color: #868e96;
}

.status-badge.processing,
.status-badge.moving {
  background-color: rgba(190, 75, 219, 0.15);
  color: #be4bdb;
}

.status-badge.importpending {
  background-color: rgba(255, 146, 43, 0.15);
  color: #ff922b;
}

.status-badge.importblocked {
  background-color: rgba(250, 82, 82, 0.15);
  color: #fa5252;
}

.status-badge.imported {
  background-color: rgba(32, 201, 151, 0.15);
  color: #20c997;
}

.stale-badge {
  display: inline-block;
  margin-left: 0.35rem;
  padding: 0.1rem 0.35rem;
  border-radius: 4px;
  background: rgba(245, 158, 11, 0.16);
  color: #b45309;
  font-size: 0.65rem;
  font-weight: 600;
}

/* Actions */
/* Every button in the actions column looks the same at rest; only the hover colour
   says whether it is destructive. Without a .btn-icon rule the dismiss button fell
   back to the browser's default button chrome - a pale background and a border -
   beside two flat ones. */
.btn-icon,
.btn-danger-icon {
  background: none;
  border: none;
  color: #868e96;
  cursor: pointer;
  padding: 0.35rem;
  border-radius: 4px;
  display: flex;
  align-items: center;
  justify-content: center;
  transition: all 0.2s;
}

.btn-icon:hover:not(:disabled) {
  background: rgba(255, 255, 255, 0.08);
  color: #ced4da;
}

.btn-danger-icon:hover:not(:disabled) {
  background: rgba(250, 82, 82, 0.15);
  color: #fa5252;
}

.btn-icon:disabled,
.btn-danger-icon:disabled {
  opacity: 0.4;
  cursor: not-allowed;
}

.btn-icon svg,
.btn-danger-icon svg {
  width: 16px;
  height: 16px;
}

/* Modal Styles */
.modal-overlay {
  position: fixed;
  top: 0;
  left: 0;
  right: 0;
  bottom: 0;
  background-color: rgba(0, 0, 0, 0.85);
  display: flex;
  align-items: center;
  justify-content: center;
  z-index: 1000;
  animation: fadeIn 0.2s ease;
  backdrop-filter: blur(4px);
}

.modal-content {
  background-color: #2a2a2a;
  border-radius: 6px;
  width: 90%;
  max-width: 500px;
  box-shadow: 0 20px 60px rgba(0, 0, 0, 0.5);
  animation: slideUp 0.3s ease;
  border: 1px solid rgba(255, 255, 255, 0.1);
}

@keyframes slideUp {
  from {
    transform: translateY(20px);
    opacity: 0;
  }
  to {
    transform: translateY(0);
    opacity: 1;
  }
}

.modal-header {
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 1.5rem;
  border-bottom: 1px solid rgba(255, 255, 255, 0.1);
}

.modal-header h3 {
  margin: 0;
  color: white;
  font-size: 1.25rem;
  font-weight: 500;
  display: flex;
  align-items: center;
  gap: 0.625rem;
}

.modal-header h3 svg {
  color: #ffd43b;
  width: 24px;
  height: 24px;
}

.modal-close {
  background: none;
  border: none;
  color: #868e96;
  cursor: pointer;
  padding: 0.5rem;
  border-radius: 6px;
  transition: all 0.2s;
  font-size: 1.5rem;
  line-height: 1;
}

.modal-close:hover {
  background-color: rgba(255, 255, 255, 0.08);
  color: white;
}

.modal-close svg {
  width: 20px;
  height: 20px;
}

.modal-body {
  padding: 1.5rem;
}

.modal-body > p:first-child {
  color: #adb5bd;
  margin: 0 0 1rem 0;
  font-size: 1rem;
  line-height: 1.5;
}

.remove-item-info {
  background-color: rgba(0, 0, 0, 0.3);
  border-left: 4px solid #ffd43b;
  padding: 1rem;
  border-radius: 6px;
  margin-bottom: 1rem;
}

.remove-item-info strong {
  color: white;
  display: block;
  margin-bottom: 0.5rem;
  font-size: 1rem;
  font-weight: 500;
}

.item-details {
  display: flex;
  gap: 1rem;
  font-size: 0.875rem;
  color: #868e96;
  flex-wrap: wrap;
}

.item-details span {
  display: flex;
  align-items: center;
  gap: 0.35rem;
}

.item-details svg {
  width: 14px;
  height: 14px;
}

.warning-text {
  color: #ffd43b;
  font-size: 0.875rem;
  display: flex;
  align-items: flex-start;
  gap: 0.625rem;
  background-color: rgba(255, 212, 59, 0.1);
  padding: 0.875rem;
  border-radius: 6px;
  margin: 0;
  border: 1px solid rgba(255, 212, 59, 0.25);
  line-height: 1.5;
}

.warning-text svg {
  flex-shrink: 0;
  margin-top: 0.1rem;
  width: 18px;
  height: 18px;
}

/* A book that is missing a file until this job is retried is not a yellow-notice
   problem, and reading like one would get it left for later. */
.warning-text-urgent {
  color: #ff6b6b;
  background-color: rgba(255, 107, 107, 0.12);
  border-color: rgba(255, 107, 107, 0.3);
}

.modal-footer {
  justify-content: flex-end;
  gap: 0.75rem;
}

.btn-danger {
  background: #fa5252;
  color: white;
  border: none;
  padding: 0.65rem 1.25rem;
  border-radius: 6px;
  cursor: pointer;
  font-weight: 500;
  display: flex;
  align-items: center;
  gap: 0.5rem;
  transition: all 0.2s;
  font-size: 0.9rem;
  box-shadow: 0 2px 8px rgba(250, 82, 82, 0.3);
}

.btn-danger:hover:not(:disabled) {
  background: #e03131;
  transform: translateY(-1px);
  box-shadow: 0 4px 12px rgba(250, 82, 82, 0.4);
}

.btn-danger:active:not(:disabled) {
  transform: translateY(0);
}

.btn-danger:disabled {
  opacity: 0.5;
  cursor: not-allowed;
  transform: none;
}

.btn-danger svg {
  width: 16px;
  height: 16px;
}

/* Mobile responsive */
@media (max-width: 768px) {
  .page-header {
    flex-direction: column;
    align-items: flex-start;
    gap: 0.75rem;
    margin-bottom: 1rem;
  }

  .activity-actions {
    width: 100%;
    flex-wrap: wrap;
  }

  .filter-input-wrapper {
    flex: 1;
    min-width: 0;
  }

  .filter-input {
    width: 100%;
  }

  .queue-grid-container {
    height: auto;
    overflow-y: visible;
    border: none;
    background: transparent;
  }

  .queue-header {
    display: none;
  }

  .queue-body-spacer {
    height: auto !important;
    position: static !important;
  }

  .queue-body {
    position: static !important;
    transform: none !important;
  }

  /* Each row becomes a card */
  .queue-row {
    grid-template-columns: 1fr auto;
    grid-template-rows: auto auto auto;
    gap: 0.3rem 0.5rem;
    padding: 0.75rem;
    margin-bottom: 0.5rem;
    background: #2a2a2a;
    border-radius: 6px;
    border: 1px solid rgba(255, 255, 255, 0.06);
  }

  .queue-row:hover {
    background-color: #2f2f2f;
  }

  .queue-row > div {
    padding: 0;
    border: none;
    overflow: visible;
    white-space: normal;
  }

  /* Hide columns that don't fit mobile */
  .queue-row .col-quality,
  .queue-row .col-language,
  .queue-row .col-eta {
    display: none;
  }

  /* Row 1: Title (left) + Status badge (right) */
  .queue-row .col-title {
    grid-column: 1;
    grid-row: 1;
    min-width: 0;
  }

  .queue-row .col-status {
    grid-column: 2;
    grid-row: 1;
    display: flex;
    align-items: center;
    justify-content: flex-end;
    white-space: nowrap;
  }

  /* Row 2: Progress bar (left) + Actions (right) */
  .queue-row .col-progress {
    grid-column: 1;
    grid-row: 2;
  }

  .queue-row .col-actions {
    grid-column: 2;
    grid-row: 2;
    display: flex;
    align-items: center;
    justify-content: flex-end;
  }
}
</style>
