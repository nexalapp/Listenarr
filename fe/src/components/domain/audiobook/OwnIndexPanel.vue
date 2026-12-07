<template>
  <div class="own-index" :class="mode">
    <template v-if="mode === 'pointer'">
      <div class="own-index-head">
        <span>Own index of the audiobook newsgroup</span>
        <small>{{ summary }}</small>
      </div>
      <p class="own-index-note">
        Asked after the free indexes, for posts they do not list.
        <RouterLink :to="{ name: 'settings-indexers' }"
          >Set it up under Settings, Indexers</RouterLink
        >
      </p>
    </template>

    <template v-else>
      <p v-if="view" class="own-index-note">{{ statusLine }}</p>

      <div class="own-index-actions">
        <button type="button" :disabled="busy || !hasServer" @click="measure">
          {{ measuring ? 'Measuring…' : 'Measure the group' }}
        </button>
        <button
          v-if="!view?.server.indexing"
          type="button"
          :disabled="busy || !hasServer"
          @click="setIndexing(true)"
        >
          Start reading
        </button>
        <button v-else type="button" :disabled="busy" @click="setIndexing(false)">
          Stop reading
        </button>
      </div>

      <p v-if="error" class="own-index-error">{{ error }}</p>

      <p v-if="probe && probe.problem" class="own-index-error">{{ probe.problem }}</p>
      <p v-else-if="probe" class="own-index-note">
        The provider lists {{ count(probe.articles) }} articles for {{ probe.group }}, from
        {{ day(probe.oldestPostedUtc) }} to {{ day(probe.newestPostedUtc) }}. Reading all of it is
        about {{ size(probe.estimatedDownloadBytes) }} of headers and
        {{ duration(probe.estimatedHours) }} at the speed just measured, and the index would hold
        about {{ count(probe.estimatedFiles) }} files in {{ size(probe.estimatedStoreBytes) }}.
        Reading holds one of the account's connections.
      </p>
    </template>
  </div>
</template>

<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { RouterLink } from 'vue-router'
import { apiService } from '@/services/api'
import { describeApiError } from '@/utils/apiError'
import type { UsenetIndexProbeResult, UsenetIndexView } from '@/types'

/**
 * `card`: how it stands and the controls for reading it, on its card in the indexer list.
 * `pointer`: one line of standing beside the other index switches, pointing at Settings.
 *
 * Its server and login are not here: it is a row of the indexer list and they are entered
 * in the indexer form, as every other indexer's are.
 */
const props = withDefaults(defineProps<{ mode?: 'card' | 'pointer' }>(), { mode: 'card' })

const busy = ref(false)
const measuring = ref(false)
const error = ref('')
const view = ref<UsenetIndexView | null>(null)
const probe = ref<UsenetIndexProbeResult | null>(null)
let timer: ReturnType<typeof setInterval> | undefined

const hasServer = computed(() => Boolean(view.value?.server.host))

const summary = computed(() => {
  const status = view.value?.status
  if (!status) return 'not set up'
  if (status.state === 'failing') return 'cannot read'
  if (status.state === 'reading') {
    return status.fraction != null ? `reading, ${percent(status.fraction)}` : 'reading'
  }
  if (status.files > 0) return `${count(status.files)} files`
  return view.value?.server.host ? 'not reading' : 'not set up'
})

const statusLine = computed(() => {
  const status = view.value?.status
  if (!status) return ''
  const held =
    status.files > 0
      ? `${count(status.files)} files in ${size(status.storeBytes)}, back to ${day(status.readBackTo)}`
      : 'nothing read yet'
  switch (status.state) {
    case 'failing':
      return `Cannot read: ${status.problem ?? 'no reason given'} It tries again by itself. So far: ${held}.`
    case 'reading':
      return (
        `Reading${status.fraction != null ? `, ${percent(status.fraction)} of the group` : ''}: ${held}` +
        (status.articlesPerSecond
          ? `, at ${count(Math.round(status.articlesPerSecond))} articles a second.`
          : '.')
      )
    case 'caught-up':
      return `Read ${status.readToTheStart ? 'to the start' : 'as far as it goes'}: ${held}. New posts are picked up every quarter of an hour.`
    default:
      return `Not reading: ${held}.`
  }
})

function count(value?: number | null) {
  return value == null ? 'an unknown number of' : Math.round(value).toLocaleString()
}

function size(bytes?: number | null) {
  if (bytes == null) return 'an unknown amount'
  const gigabytes = bytes / 1024 ** 3
  return gigabytes >= 1
    ? `${gigabytes.toFixed(1)} GB`
    : `${Math.max(1, Math.round(bytes / 1024 ** 2))} MB`
}

function duration(hours?: number | null) {
  if (hours == null) return 'an unknown time'
  if (hours < 1) return `${Math.max(1, Math.round(hours * 60))} minutes`
  return hours < 48 ? `${hours.toFixed(1)} hours` : `${(hours / 24).toFixed(1)} days`
}

function day(value?: string | null) {
  return value ? value.slice(0, 10) : 'an unknown date'
}

function percent(fraction: number) {
  return `${(fraction * 100).toFixed(fraction < 0.1 ? 1 : 0)}%`
}

async function run(work: () => Promise<void>) {
  busy.value = true
  error.value = ''
  try {
    await work()
  } catch (problem) {
    error.value = describeApiError(problem, 'That did not work.')
  } finally {
    busy.value = false
  }
}

async function refresh() {
  try {
    view.value = await apiService.getUsenetIndex()
  } catch {
    // A missed poll is not worth a message: the next one says the same thing.
  }
}

function measure() {
  measuring.value = true
  probe.value = null
  return run(async () => {
    probe.value = await apiService.probeUsenetIndex()
  }).finally(() => {
    measuring.value = false
  })
}

function setIndexing(enabled: boolean) {
  return run(async () => {
    view.value = await apiService.setUsenetIndexing(enabled)
  })
}

onMounted(() => {
  void refresh()
  // The standing line is read once; the card is kept current while it reads.
  if (props.mode === 'card') timer = setInterval(() => void refresh(), 10_000)
})

onBeforeUnmount(() => clearInterval(timer))
</script>

<style scoped>
.own-index {
  border-bottom: 1px solid #333;
  padding-bottom: 0.6rem;
  margin-bottom: 0.6rem;
}

.own-index.card {
  border-bottom: none;
  margin-bottom: 0;
  padding-bottom: 0;
}

.own-index-head {
  display: flex;
  flex-direction: column;
  align-items: flex-start;
}

.own-index-head small {
  color: #888;
  font-size: 0.72rem;
}

.own-index-note a {
  color: #4dabf7;
}

.own-index-body {
  margin-top: 0.5rem;
}

.own-index-note {
  color: #aaa;
  font-size: 0.78rem;
  margin: 0.3rem 0 0;
}

.own-index-error {
  color: #e57373;
  font-size: 0.78rem;
  margin: 0.4rem 0 0;
}

.own-index-actions {
  display: flex;
  gap: 0.4rem;
  flex-wrap: wrap;
  margin-top: 0.5rem;
}

.own-index-actions button {
  background: #2a2a2a;
  border: 1px solid #444;
  border-radius: 4px;
  color: inherit;
  padding: 0.25rem 0.6rem;
  font-size: 0.78rem;
  cursor: pointer;
}

.own-index-actions button:disabled {
  opacity: 0.5;
  cursor: default;
}
</style>
