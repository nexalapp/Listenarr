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

    <template v-else-if="mode === 'form'">
      <p class="own-index-note">
        Reads the audiobook newsgroup's listing straight from your Usenet provider, so a post no
        public index lists can still be found. It is asked for an abook.link post's own search
        string, after the free indexes; it is not searched by title. It needs the account your
        download client uses: have it copied from NZBGet, or type it in.
      </p>

      <div class="own-index-actions">
        <button type="button" :disabled="busy" @click="copy">Copy the login from NZBGet</button>
      </div>
      <p v-if="copied" class="own-index-note">{{ copied }}</p>

      <div class="own-index-fields">
        <label class="wide">
          <span>Server</span>
          <input v-model.trim="form.host" placeholder="news.example.com" autocomplete="off" />
        </label>
        <label>
          <span>Port</span>
          <input v-model.number="form.port" type="number" min="1" max="65535" />
        </label>
        <label class="check">
          <input v-model="form.useTls" type="checkbox" />
          <span>TLS</span>
        </label>
        <label class="full">
          <span>Username</span>
          <input v-model.trim="form.username" autocomplete="off" />
        </label>
        <label class="full">
          <span>Password</span>
          <input
            v-model="form.password"
            type="password"
            autocomplete="new-password"
            :placeholder="view?.server.hasPassword ? 'saved - leave empty to keep it' : ''"
          />
        </label>
      </div>

      <div class="own-index-actions">
        <button type="button" :disabled="busy" @click="save">Save the login</button>
      </div>
      <p v-if="savedNote" class="own-index-note">{{ savedNote }}</p>
      <p v-if="error" class="own-index-error">{{ error }}</p>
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
import { computed, onBeforeUnmount, onMounted, reactive, ref } from 'vue'
import { RouterLink } from 'vue-router'
import { apiService } from '@/services/api'
import { describeApiError } from '@/utils/apiError'
import type { UsenetIndexProbeResult, UsenetIndexView } from '@/types'

/**
 * `card`: how it stands and the controls for reading it, for its card in the indexer list.
 * `form`: where its news-server login is entered, for the Add Indexer form.
 * `pointer`: one line of standing beside the other index switches, pointing at Settings.
 */
const props = withDefaults(defineProps<{ mode?: 'card' | 'form' | 'pointer' }>(), { mode: 'card' })

const emit = defineEmits<{
  /** The index as last read, so whoever shows it knows whether there is one to show. */
  (e: 'state', view: UsenetIndexView): void
  /** A login was saved or copied in. */
  (e: 'saved'): void
}>()

const busy = ref(false)
const measuring = ref(false)
const error = ref('')
const copied = ref('')
const savedNote = ref('')
const view = ref<UsenetIndexView | null>(null)
const probe = ref<UsenetIndexProbeResult | null>(null)
const form = reactive({ host: '', port: 563, useTls: true, username: '', password: '' })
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

function show(next: UsenetIndexView, fillForm: boolean) {
  view.value = next
  emit('state', next)
  if (fillForm) {
    Object.assign(form, {
      host: next.server.host,
      port: next.server.port,
      useTls: next.server.useTls,
      username: next.server.username,
      password: '',
    })
  }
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

async function refresh(fillForm = false) {
  try {
    show(await apiService.getUsenetIndex(), fillForm)
  } catch {
    // A missed poll is not worth a message: the next one says the same thing.
  }
}

function save() {
  savedNote.value = ''
  return run(async () => {
    show(
      await apiService.saveNewsServer({
        host: form.host,
        port: form.port,
        useTls: form.useTls,
        username: form.username,
        password: form.password || undefined,
      }),
      true,
    )
    savedNote.value = form.host
      ? 'Saved. Measure the group and start reading from its card in the list.'
      : 'Removed.'
    emit('saved')
  })
}

function copy() {
  copied.value = ''
  savedNote.value = ''
  return run(async () => {
    const taken = await apiService.copyNewsServerFromDownloadClient()
    show(taken.view, true)
    copied.value = taken.note
    emit('saved')
  })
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
    show(await apiService.setUsenetIndexing(enabled), false)
  })
}

onMounted(() => {
  void refresh(true)
  // The form and the standing line are read once; the card is kept current while it reads.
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

.own-index.card,
.own-index.form {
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

.own-index-fields {
  display: grid;
  grid-template-columns: 1fr 5.5rem auto;
  gap: 0.4rem 0.5rem;
  margin-top: 0.5rem;
  align-items: end;
}

.own-index-fields label {
  display: flex;
  flex-direction: column;
  font-size: 0.72rem;
  color: #888;
  gap: 0.15rem;
}

.own-index-fields label.check {
  flex-direction: row;
  align-items: center;
  gap: 0.3rem;
  padding-bottom: 0.3rem;
}

.own-index-fields label.full {
  grid-column: 1 / -1;
}

.own-index-fields input:not([type='checkbox']) {
  background: #1b1b1b;
  border: 1px solid #444;
  border-radius: 4px;
  color: inherit;
  padding: 0.25rem 0.4rem;
  font: inherit;
  font-size: 0.82rem;
  min-width: 0;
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
