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
  <div class="aq">
    <!-- What is holding the pipeline back, before anything about what is in it: a
         queue of nineteen hundred books says nothing on its own, and the budget that
         is shut is the whole answer to "why has nothing moved". -->
    <div class="aq-budgets">
      <div v-for="b in budgets" :key="b.key" class="aq-budget" :class="{ shut: !b.open }">
        <div class="aq-budget-top">
          <span class="aq-dot" :class="b.open ? 'ok' : 'shut'" />
          <span class="aq-budget-name">{{ b.label }}</span>
        </div>
        <div class="aq-budget-figure">
          <template v-if="b.editable && editingCeiling">
            <input
              ref="ceilingInput"
              v-model.number="ceiling"
              class="aq-ceiling"
              type="number"
              min="1"
              max="1000"
              aria-label="Thanks an hour"
              @keyup.enter="saveCeiling"
              @keyup.esc="editingCeiling = false"
              @blur="saveCeiling"
            />
            <span class="aq-ceiling-unit">an hour</span>
          </template>
          <button
            v-else-if="b.editable"
            type="button"
            class="aq-ceiling-btn"
            title="Change how many thanks an hour"
            @click="startEditingCeiling"
          >
            {{ b.figure }}
          </button>
          <template v-else>{{ b.figure }}</template>
        </div>
        <div class="aq-budget-note">{{ b.note }}</div>
      </div>
    </div>

    <div class="aq-rates">
      <template v-if="queue">
        <span
          ><strong>{{ queue.rates.checkedLastHour }}</strong> checked in the last hour</span
        >
        <span class="aq-sep">·</span>
        <span
          ><strong>{{ queue.rates.foundLastHour }}</strong> found</span
        >
        <span class="aq-sep">·</span>
        <span
          ><strong>{{ queue.queued }}</strong> waiting their turn</span
        >
        <span v-if="!queue.checking" class="aq-off">Checking is switched off.</span>
      </template>
      <span v-else-if="error" class="aq-off">{{ error }}</span>
      <span v-else>Reading the queue…</span>
    </div>

    <!-- Being checked this second. The point of the panel: "Checking indexers…" on a
         card was true of this book and of the sixteen hundredth alike, and nothing
         could tell them apart. -->
    <section class="aq-section">
      <h3 class="aq-h">
        Checking now
        <span v-if="queue" class="aq-pill">{{ inFlight.length }} of {{ queue.concurrency }}</span>
        <span class="aq-cadence">{{ cadence }}</span>
      </h3>
      <!-- One row per parallel slot, idle ones included: "three of four busy" is a
           different thing from "three books are being checked", and only the first
           tells you whether there is room to go faster.

           A table, like the queue below it, because these were four slots laid side by
           side on one line and every title was cut to "De…" and "Full…" to fit. A row
           each costs three lines of height and keeps the one field that identifies the
           book. -->
      <table v-if="slots.length" class="aq-table">
        <thead>
          <tr>
            <th class="aq-c-n" scope="col">#</th>
            <th class="aq-c-name" scope="col">Book</th>
            <th class="aq-c-step" scope="col">Step</th>
            <th class="aq-c-from" scope="col">List</th>
            <th class="aq-c-eta" scope="col">Elapsed</th>
          </tr>
        </thead>
        <tbody>
          <tr
            v-for="(slot, i) in slots"
            :key="slot.asin ?? `idle-${i}`"
            class="aq-row"
            :class="{ idle: !slot.asin }"
          >
            <td class="aq-c-n">{{ i + 1 }}</td>
            <td class="aq-c-name" :title="slot.asin ? slot.title : ''">
              <PhSpinner v-if="slot.asin" class="ph-spin" :size="12" />
              <span v-else class="aq-slot-idle" />
              {{ slot.asin ? slot.title : 'idle' }}
            </td>
            <td class="aq-c-step">{{ slot.asin ? stepLabel(slot) : '' }}</td>
            <td class="aq-c-from">{{ slot.asin ? sourceName(slot.sourceKey) : '' }}</td>
            <td class="aq-c-eta">{{ slot.asin ? since(slot.startedAt) : '' }}</td>
          </tr>
        </tbody>
      </table>
      <p v-if="!inFlight.length" class="aq-empty">
        {{
          queue && !queue.checking
            ? 'Nothing is being checked: the background loops are off.'
            : 'Between batches.'
        }}
      </p>
    </section>

    <!-- The lists, in the order the grab-order modal sets, which is the order they are
         checked in. A list the order disables is still shown, greyed: "why is this one
         never checked" is a question the page should answer. -->
    <section class="aq-section">
      <h3 class="aq-h">
        The queue
        <span class="aq-h-note">in your grab order</span>
        <span class="aq-cadence">{{ grabPace }}</span>
      </h3>
      <!-- One table, because there is one queue, with a heading wherever it moves on to
           the next list. The numbering stays the queue's own throughout: a position is
           how many books are served before this one, not its place within its group. -->
      <table v-if="rows.length" class="aq-table">
        <thead>
          <tr>
            <th class="aq-c-n" scope="col">#</th>
            <th class="aq-c-name" scope="col">Book</th>
            <th class="aq-c-rel" scope="col">Release</th>
            <th class="aq-c-from" scope="col">List</th>
            <th class="aq-c-eta" scope="col">ETA</th>
          </tr>
        </thead>
        <tbody>
          <template v-for="b in rows" :key="b.asin">
            <tr v-if="startsGroup(b)" class="aq-cat">
              <th colspan="5" scope="colgroup">
                <span class="aq-pos">{{ positionOf(b.sourceKey) }}</span>
                <span class="aq-section-name">{{ sourceName(b.sourceKey) }}</span>
                <span class="aq-section-kind">{{ tabOf(b.sourceKey) }}</span>
                <span class="aq-section-count">{{ waitingIn(b.sourceKey) }} waiting</span>
              </th>
            </tr>
            <tr class="aq-row">
            <td class="aq-c-n">{{ b.position }}</td>
            <td class="aq-c-name" :title="b.title">{{ b.title }}</td>
            <td class="aq-c-rel" :title="b.releaseTitle ?? ''">
              {{ b.releaseTitle ?? 'not looked for yet' }}
              <span v-if="b.sizeBytes" class="aq-size">{{ size(b.sizeBytes) }}</span>
            </td>
            <td class="aq-c-from">{{ sourceName(b.sourceKey) }}</td>
            <td class="aq-c-eta" :class="{ now: isNext(b) }">{{ etaLabel(b) }}</td>
            </tr>
          </template>
          <!-- The sentinel: once it scrolls into view the next page is fetched and
               appended, so a queue of thousands costs one page at a time. The button is
               the same action, for anyone who cannot scroll it into view. -->
          <tr v-if="hasMore" class="aq-row more">
            <td class="aq-c-n"></td>
            <td class="aq-c-name">
              <button
                :ref="(el) => bindSentinel(el as Element | null)"
                type="button"
                class="aq-more-btn"
                :disabled="loadingMore"
                @click="loadMore"
              >
                {{ loadingMore ? 'Loading…' : `Show more (${remaining} left)` }}
              </button>
            </td>
            <td class="aq-c-rel"></td>
            <td class="aq-c-from"></td>
            <td class="aq-c-eta"></td>
          </tr>
        </tbody>
      </table>
      <p v-else class="aq-empty">Nothing is waiting: every book has been asked about and taken.</p>
    </section>

    <IndexCoveragePanel />
  </div>
</template>

<script setup lang="ts">
import { computed, nextTick, onMounted, onUnmounted, ref } from 'vue'
import { PhSpinner } from '@phosphor-icons/vue'
import { apiService } from '@/services/api'
import { useToast } from '@/services/toastService'
import { describeApiError } from '@/utils/apiError'
import { useAutoGrabStore } from '@/stores/autoGrab'
import IndexCoveragePanel from '@/components/domain/audiobook/IndexCoveragePanel.vue'
import type { AcquisitionQueue, AcquisitionQueueBook } from '@/types'

/**
 * How often the queue is re-read. Ten seconds: the plan behind it is cached for
 * twenty, and books are found about three an hour, so asking faster buys nothing and
 * only risks stacking requests.
 */
const PollMs = 10000

const autoGrab = useAutoGrabStore()
const toast = useToast()
const queue = ref<AcquisitionQueue | null>(null)
const error = ref<string | null>(null)
let timer: number | null = null

const inFlight = computed(() => queue.value?.inFlight ?? [])

/**
 * A clock that ticks on its own, so an elapsed time and a countdown move every second
 * without asking the server every second. The poll brings new facts; this moves the
 * numbers between polls.
 */
const now = ref(Date.now())
let clockTimer: number | null = null


/** How many rows a scroll fetches. */
const PageSize = 50

/**
 * The rows on screen, grown as the table scrolls.
 *
 * Held here rather than read straight off the queue response because the response
 * carries only the first page: the queue can be thousands long, and re-sending all of
 * it every ten seconds to show fifty would be absurd. A poll refreshes the front in
 * place and leaves anything already scrolled past alone.
 */
const rows = ref<AcquisitionQueueBook[]>([])
const total = ref(0)
const loadingMore = ref(false)
let sentinel: IntersectionObserver | null = null

const groups = computed(() => queue.value?.lists ?? [])

/**
 * Whether this row opens a new group.
 *
 * Read off the rows themselves rather than from the group list, because the rows are
 * the queue in order and a group is just a run of them from the same list. Comparing
 * with the row before is what keeps the heading in the right place however the page
 * was paged in.
 */
function startsGroup(book: AcquisitionQueueBook): boolean {
  const at = rows.value.indexOf(book)
  if (at <= 0) return at === 0
  return (rows.value[at - 1]?.sourceKey ?? '') !== (book.sourceKey ?? '')
}

/** How many that list has waiting in the whole queue, not just on this page. */
function waitingIn(key: string | null | undefined): string {
  return (groupFor(key)?.waiting ?? 0).toLocaleString()
}

/** Its place in the order, which is what the grab-order modal sets. */
function positionOf(key: string | null | undefined): number {
  return groupFor(key)?.position ?? 0
}

/**
 * Which tab the list lives on.
 *
 * A board's name - "Horror", "General Fiction" - does not say where it came from, and
 * two tabs can hold a list with the same sort of name. The queue is the one place both
 * are mixed together, so it is the one place that has to say.
 */
function tabOf(key: string | null | undefined): string {
  if (!key) return 'Your library'
  return whichTab[key.split(':')[0]] ?? ''
}

function groupFor(key: string | null | undefined) {
  return groups.value.find((g) => (g.key || '') === (key || ''))
}

const remaining = computed(() => Math.max(0, total.value - rows.value.length))
const hasMore = computed(() => remaining.value > 0)

/** Fetch the next page and append it, ignoring a second call while one runs. */
async function loadMore() {
  if (loadingMore.value || !hasMore.value) return
  loadingMore.value = true
  try {
    const page = await apiService.getAcquisitionQueueBooks(rows.value.length, PageSize)
    // Re-read after the await: a poll may have replaced the front meanwhile, and
    // appending to the array as it was would duplicate or drop rows.
    const seen = new Set(rows.value.map((b) => b.asin))
    rows.value = [...rows.value, ...page.books.filter((b) => !seen.has(b.asin))]
    total.value = page.total
  } catch {
    // Left as it is: a failed page should not empty what is already on screen.
  } finally {
    loadingMore.value = false
  }
}

/**
 * Watch the "show more" button and fetch when it comes into view.
 *
 * Vue hands null when the row is removed, which is when the observer is dropped - an
 * observer kept on a detached node holds the node and fires for ever.
 */
function bindSentinel(el: Element | null) {
  sentinel?.disconnect()
  sentinel = null
  if (!el || typeof IntersectionObserver === 'undefined') return
  sentinel = new IntersectionObserver(
    (entries) => {
      if (entries.some((entry) => entry.isIntersecting)) void loadMore()
    },
    { rootMargin: '200px' },
  )
  sentinel.observe(el)
}

type Slot = AcquisitionQueue['inFlight'][number]

/** A busy slot carries a whole in-flight row; an idle one carries a null asin and nothing else. */
type SlotRow = Omit<Partial<Slot>, 'asin'> & { asin: string | null }

/**
 * The parallel slots, idle ones included.
 *
 * Showing only what is running cannot answer "is it going as fast as it can": three
 * busy rows look identical whether the ceiling is three or sixteen.
 */
const slots = computed<SlotRow[]>(() => {
  const q = queue.value
  if (!q) return []
  const rows: SlotRow[] = [...q.inFlight]
  for (let i = rows.length; i < q.concurrency; i++) rows.push({ asin: null })
  return rows
})

/**
 * When a coming book falls due. "due now" rather than a negative countdown for one
 * already waiting, and "never checked" said plainly rather than shown as a date in
 * 1900, which is what the minimum timestamp would read as.
 */

/**
 * When this book is expected to be sent.
 *
 * The server does the projecting, because only it knows when the next run is and what
 * is left of the thank allowance. Here it is only read: "next" for anything the coming
 * run will take, and a wait for everything behind the allowance. A book with no time
 * at all is one nothing is going to send - auto-grab is off, or the allowance is zero -
 * and saying "paused" is better than an empty cell that reads as a bug.
 */
function etaLabel(book: { etaAt?: string | null }): string {
  if (book.etaAt) {
    const at = new Date(book.etaAt).getTime()
    if (Number.isNaN(at)) return ''
    const seconds = Math.round((at - now.value) / 1000)
    return seconds <= 30 ? 'next' : `in ${duration(seconds)}`
  }

  // No time means nothing is going to send it, and the three reasons for that are
  // different enough to be worth saying apart. "Paused" for all of them read as a
  // lie for the five minutes after a restart, when the first run simply has not
  // come round yet.
  const q = queue.value
  if (!q?.enabled) return 'paused'
  return 'no thanks left'
}

/** Whether the coming run takes this one, which is what the column highlights. */
function isNext(book: { etaAt?: string | null }): boolean {
  if (!book.etaAt) return false
  const at = new Date(book.etaAt).getTime()
  return !Number.isNaN(at) && at - now.value <= 30000
}

/**
 * The pace the ETAs are projected at, said out loud.
 *
 * The column used to claim the whole free half of the queue inside the hour, because
 * nothing caps a run. What paces it is the add itself - each one waits on its own
 * search - so the honest figure is how many books have actually left the queue, and
 * the page says which figure it is using rather than leaving a reader to trust it.
 */
const grabPace = computed(() => {
  const q = queue.value
  if (!q) return ''
  const rate = q.rates.servedLastHour
  return rate == null
    ? 'nothing finished in the last hour, so the times below are a slow guess'
    : `${rate} books an hour, which is the pace below`
})

/** A release's size, for judging what is about to be pulled. */
function size(bytes: number): string {
  const gb = bytes / 1024 ** 3
  return gb >= 1 ? `${gb.toFixed(1)} GB` : `${Math.round(bytes / 1024 ** 2)} MB`
}

/**
 * What is holding the grabbing back, said in the header.
 *
 * The thank allowance is the only thing that paces it: free releases go at once, and
 * everything else waits on a hundred and twenty thanks an hour.
 */
const cadence = computed(() => {
  const q = queue.value
  if (!q) return ''
  if (!q.enabled) return 'auto-grab is off'
  const t = q.budgets.abookThanks
  return t.allowed
    ? `${t.perHour - t.usedThisHour} thanks left this hour`
    : t.nextAllowedAt
      ? `thanks spent · next at ${clock(t.nextAllowedAt)}`
      : 'thanks spent for this hour'
})

/**
 * The allowance, changed from where it is watched.
 *
 * It paces the whole abook.link half of the queue, and every ETA under it, so being
 * able to see it and not change it was the odd part. Settings still holds the same
 * number; this writes the one field rather than the whole settings object.
 */
const editingCeiling = ref(false)
const ceiling = ref(0)
const ceilingInput = ref<HTMLInputElement | null>(null)

function startEditingCeiling() {
  ceiling.value = queue.value?.budgets.abookThanks.perHour ?? 0
  editingCeiling.value = true
  void nextTick(() => ceilingInput.value?.select())
}

async function saveCeiling() {
  if (!editingCeiling.value) return
  editingCeiling.value = false
  const wanted = Math.round(ceiling.value)
  if (!Number.isFinite(wanted) || wanted === queue.value?.budgets.abookThanks.perHour) return
  if (wanted < 1 || wanted > 1000) {
    toast.error('That allowance is out of range', 'Between 1 and 1000 thanks an hour.')
    return
  }
  try {
    await apiService.setThankCeiling(wanted)
    await read()
  } catch (e) {
    toast.error('The allowance did not change', describeApiError(e, 'Nothing was saved.'))
  }
}

/** Seconds as a clock a person reads at a glance. */
function duration(seconds: number): string {
  const s = Math.max(0, seconds)
  if (s < 60) return `${s}s`
  const m = Math.floor(s / 60)
  if (m < 60) return `${m}m ${String(s % 60).padStart(2, '0')}s`
  const h = Math.floor(m / 60)
  if (h < 24) return `${h}h ${String(m % 60).padStart(2, '0')}m`
  return `${Math.floor(h / 24)}d ${h % 24}h`
}

/** How long this check has been running. */
function since(iso: string | null | undefined): string {
  if (!iso) return ''
  const at = new Date(iso).getTime()
  if (Number.isNaN(at)) return ''
  return duration(Math.round((now.value - at) / 1000))
}

/**
 * What the check is doing, said in words rather than a code.
 *
 * The indexer count rides along with the search step because "asking NZBgeek" alone
 * does not say whether that is the first of six or the last.
 */
function stepLabel(slot: SlotRow): string {
  const detail = slot.detail ?? ''
  switch (slot.step) {
    case 'blocklist':
      return 'reading what it has already tried'
    case 'searching':
      return slot.indexersTotal
        ? `asking ${detail} (${slot.indexersAsked} of ${slot.indexersTotal})`
        : `asking ${detail}`
    case 'matching':
      return `reading the post on ${detail}`
    case 'choosing':
      return 'choosing the best match'
    case 'resolving':
      return 'resolving the NZB'
    case 'saving':
      return 'saving the verdict'
    case 'waiting':
      return `waiting on ${detail}`
    default:
      return 'starting'
  }
}

/**
 * The limits, each as its own card with its own light.
 *
 * Every budget pauses only the books that need it - a run of NZBgeek books is not
 * stopped by a spent thank allowance - so there is no single "blocked" light to show
 * and showing one would be a lie about which books are waiting.
 */
const budgets = computed(() => {
  const q = queue.value
  if (!q) return []

  const t = q.budgets.abookThanks
  const n = q.budgets.nzbKing
  const cards = [
    {
      key: 'thanks',
      label: 'abook.link thanks',
      open: t.allowed,
      // "in the last hour", not "this hour": the budget counts a sliding sixty
      // minutes, so slots come back one at a time as each thank ages out rather
      // than all together on the hour.
      figure: `${t.usedThisHour} / ${t.perHour} in the last hour`,
      editable: true,
      note: t.allowed
        ? `${t.usedToday} today.`
        : (t.reason ?? 'All spent.') +
          (t.nextAllowedAt ? ` One frees at ${clock(t.nextAllowedAt)}.` : ''),
    },
    {
      key: 'nzbking',
      label: 'NZBKing tokens',
      open: n.tokens > 0,
      figure: `${n.tokens} across ${n.keys} ${n.keys === 1 ? 'key' : 'keys'}`,
      note:
        n.keys === 0
          ? 'No key is configured.'
          : `Sustains ${n.perHour}/hour.` +
            (n.tokens === 0 && n.nextRefillAt ? ` Next token at ${clock(n.nextRefillAt)}.` : ''),
    },
  ]

  // Only the lanes that bound this pipeline. The GPU and the encoder have their own
  // page and would read here as limits on something they do not limit.
  const wanted = new Set(['abook:read', 'audible', 'prowlarr', 'nzbking', 'book'])
  for (const lane of q.budgets.lanes) {
    if (!wanted.has(lane.key) || lane.key === 'nzbking') continue
    cards.push({
      key: `lane:${lane.key}`,
      label: lane.label,
      // `== null`, not `=== null`: the API omits a null rather than sending it, so an
      // unlimited lane arrives as undefined and the strict test rendered "0 / undefined".
      open: lane.limit == null || lane.running < lane.limit,
      figure: lane.limit == null ? `${lane.running} running` : `${lane.running} / ${lane.limit}`,
      note: lane.waiting > 0 ? `${lane.waiting} waiting.` : (lane.note ?? 'Nothing waiting.'),
    })
  }

  return cards
})

/**
 * A followed list's name, falling back to its key while the catalogues load.
 *
 * The fallback matters: before the names were cached, every save of the order turned
 * these rows into "abook:43" and "discover:18574597011" until a preview came back.
 */
function sourceName(key: string | null | undefined): string {
  if (!key) return 'Your library'
  return autoGrab.nameFor(key) ?? key
}

/**
 * The tab a list belongs to, named exactly as the grab-order modal names it.
 *
 * Calling the same section an "Audible chart" here and "Discover" there made the
 * order look wrong when it was not: the first five rows read as Audible lists sitting
 * ahead of the Discover lists they actually are. One vocabulary, or the page argues
 * with the dialogue that sets the order it displays.
 */
const whichTab: Record<string, string> = {
  authors: 'Your library',
  series: 'Your library',
  discover: 'Discover',
  abook: 'Newly posted',
}

function clock(iso: string): string {
  const at = new Date(iso)
  return Number.isNaN(at.getTime())
    ? iso
    : at.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })
}

/** Seed or refresh each list's first page from a queue reading. */
function seed(q: AcquisitionQueue) {
  // Keep whatever has been scrolled to; replace only the part the response covers, so
  // a poll moves the ETAs without collapsing the table back to one page.
  rows.value =
    rows.value.length > q.queue.length ? [...q.queue, ...rows.value.slice(q.queue.length)] : q.queue
  total.value = q.queued
}

async function read() {
  try {
    queue.value = await apiService.getAcquisitionQueue()
    seed(queue.value)
    error.value = null
  } catch (e) {
    // Kept on screen rather than clearing the last good reading: a page that empties
    // on one failed poll says the queue drained, which is the opposite of the truth.
    error.value = e instanceof Error ? e.message : 'Could not read the queue.'
  }
}

onMounted(async () => {
  await Promise.all([read(), autoGrab.loadSections()])
  timer = window.setInterval(read, PollMs)
  clockTimer = window.setInterval(() => {
    now.value = Date.now()
  }, 1000)
})

onUnmounted(() => {
  if (timer !== null) window.clearInterval(timer)
  if (clockTimer !== null) window.clearInterval(clockTimer)
  sentinel?.disconnect()
})
</script>

<style scoped>
.aq {
  font-family: 'Helvetica Neue', Helvetica, Arial, sans-serif;
  color: #e8eaed;
}

.aq-budgets {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(190px, 1fr));
  gap: 10px;
  margin-bottom: 14px;
}

.aq-budget {
  background: #121417;
  border: 1px solid rgba(255, 255, 255, 0.07);
  border-radius: 10px;
  padding: 12px 14px;
}

.aq-budget.shut {
  border-color: rgba(229, 160, 61, 0.45);
}

.aq-budget-top {
  display: flex;
  align-items: center;
  gap: 7px;
  margin-bottom: 7px;
}

.aq-dot {
  width: 7px;
  height: 7px;
  border-radius: 50%;
  flex: none;
}

.aq-dot.ok {
  background: #4ea75b;
}

.aq-dot.shut {
  background: #e5a03d;
}

.aq-budget-name {
  font-size: 11px;
  letter-spacing: 0.04em;
  text-transform: uppercase;
  color: #9aa0a6;
}

.aq-budget-figure {
  font-size: 18px;
  font-weight: 600;
}

.aq-budget-note {
  font-size: 11.5px;
  color: #9aa0a6;
  margin-top: 3px;
}

.aq-rates {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 7px;
  font-size: 12.5px;
  color: #c3c7cb;
  margin-bottom: 16px;
}

.aq-sep {
  color: #5f656b;
}

.aq-off {
  color: #e5a03d;
}

.aq-section {
  background: #121417;
  border: 1px solid rgba(255, 255, 255, 0.07);
  border-radius: 10px;
  padding: 14px 18px;
  margin-bottom: 12px;
}

.aq-h {
  display: flex;
  align-items: center;
  gap: 8px;
  font-size: 12px;
  letter-spacing: 0.04em;
  text-transform: uppercase;
  color: #9aa0a6;
  margin: 0 0 10px;
  font-weight: 600;
}

.aq-pill {
  background: rgba(255, 255, 255, 0.08);
  border-radius: 9px;
  padding: 1px 7px;
  font-size: 11px;
  letter-spacing: 0;
}

.aq-section-kind {
  font-size: 11.5px;
  color: #9aa0a6;
  flex: none;
}


.aq-section-row.off {
  color: #6f757b;
}

.aq-pos {
  width: 20px;
  flex: none;
  color: #6f757b;
  font-variant-numeric: tabular-nums;
  font-size: 12px;
}

.aq-section-name {
  flex: 1;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.aq-section-off {
  font-size: 11px;
  color: #e5a03d;
  flex: none;
}

.aq-empty {
  margin: 0;
  font-size: 12.5px;
  color: #9aa0a6;
}

.ph-spin {
  animation: aq-spin 0.9s linear infinite;
  color: #9aa0a6;
  flex: none;
  vertical-align: -2px;
}

@keyframes aq-spin {
  to {
    transform: rotate(360deg);
  }
}

/* A slot with nothing in it is still a slot: dimmed, never hidden, so the ceiling is
   visible even when the pipeline is idle. */
.aq-row.idle {
  opacity: 0.45;
}
.aq-slot-idle {
  display: inline-block;
  width: 12px;
  height: 12px;
  border: 1px dashed #4a4f55;
  border-radius: 50%;
  vertical-align: -2px;
}

/* What the check is doing, and which list sent it. Both are short and must not be the
   column that gives way: the title is the one worth ellipsing. */
.aq-row td.aq-c-step {
  color: #c7a76c;
  font-size: 11.5px;
  white-space: nowrap;
  width: 1%;
  padding-inline-start: 8px;
}
.aq-row td.aq-c-from {
  color: #9aa0a6;
  font-size: 11.5px;
  white-space: nowrap;
  width: 1%;
  padding-inline-start: 8px;
}
.aq-table thead th.aq-c-step,
.aq-table thead th.aq-c-from {
  white-space: nowrap;
  padding-inline-start: 8px;
}
.aq-cadence {
  margin-left: auto;
  font-size: 11.5px;
  font-weight: 400;
  color: #9aa0a6;
  font-variant-numeric: tabular-nums;
}
.aq-section-head {
  display: flex;
  align-items: center;
  gap: 9px;
}
.aq-section-count {
  font-size: 11.5px;
  color: #9aa0a6;
  margin-left: auto;
  font-variant-numeric: tabular-nums;
}

.aq-due {
  font-size: 10.5px;
  color: #6f757c;
  margin-left: auto;
  flex: none;
  font-variant-numeric: tabular-nums;
}
.aq-due.now {
  color: #c7a76c;
}

/* One table for every list. The category row sticks so a long list scrolls under its
   own name; `position: sticky` on a <th> needs the cell itself, not the row. */
.aq-table {
  width: 100%;
  border-collapse: collapse;
  font-size: 13px;
}
.aq-table thead th {
  position: sticky;
  top: 0;
  z-index: 2;
  background: #141619;
  text-align: left;
  font-weight: 500;
  font-size: 10.5px;
  letter-spacing: 0.08em;
  text-transform: uppercase;
  color: #6f757c;
  padding-block: 4px 5px;
  border-bottom: 1px solid #2a2d31;
  white-space: nowrap;
}
.aq-cat th {
  position: sticky;
  /* Below the column headers, which own top: 0. */
  top: 22px;
  z-index: 1;
  background: #1b1d20;
  text-align: left;
  font-weight: 500;
  padding: 7px 0 5px;
  border-bottom: 1px solid #2a2d31;
}
.aq-cat th > * {
  margin-right: 9px;
}
.aq-table tbody.off .aq-cat th,
.aq-table tbody.off .aq-row td {
  opacity: 0.5;
}
/* Vertical only. The horizontal gutters belong to each column and are set below at
   a specificity this cannot beat: `.aq-row td` is (0,1,1) and a bare `.aq-c-n` is
   (0,1,0), so `padding: 3px 0` silently won and the position ran into the due time
   as "2in 136h 14m". */
.aq-row td {
  padding-block: 3px;
  border-bottom: 1px solid #202326;
}
/* Two elastic columns sharing the row. `width: 100%` here took all of it and left
   the release title eight characters wide; percentages that sum to the elastic space
   divide it instead. Both keep max-width: 0 so the ellipsis works in a table cell. */
.aq-c-eta {
  width: 1%;
  white-space: nowrap;
  text-align: right;
}
.aq-c-name {
  color: #c8ccd0;
  max-width: 0;
  width: 46%;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
/* The number leads, so it is right-aligned in a narrow fixed column with its own
   gutter before the title. Specificity beats `.aq-row td` (0,1,1) deliberately: a
   bare `.aq-c-n` is (0,1,0) and lost, which rendered "2in 136h 14m". */
.aq-table thead th.aq-c-n,
.aq-row td.aq-c-n {
  color: #6f757c;
  font-size: 11px;
  font-variant-numeric: tabular-nums;
  text-align: right;
  width: 1%;
  padding-inline: 0 14px;
  white-space: nowrap;
}
/* The one figure on these cards that is a setting rather than a reading. */
.aq-ceiling-btn {
  background: none;
  border: none;
  border-bottom: 1px dashed #4a4f55;
  padding: 0;
  font: inherit;
  color: inherit;
  cursor: pointer;
}
.aq-ceiling-btn:hover {
  border-bottom-color: #9aa0a6;
}
.aq-ceiling {
  width: 4.5ch;
  font: inherit;
  color: inherit;
  background: #15181b;
  border: 1px solid #4a4f55;
  border-radius: 4px;
  padding: 0 4px;
}
.aq-ceiling-unit {
  font-size: 12px;
  color: #9aa0a6;
  margin-left: 6px;
}

.aq-h-note {
  margin-left: 10px;
  font-size: 11px;
  font-weight: 400;
  color: #6f757c;
}
.aq-row td.aq-c-eta {
  color: #6f757c;
  font-size: 11px;
  font-variant-numeric: tabular-nums;
  text-align: right;
  padding-inline-start: 8px;
  white-space: nowrap;
}
.aq-row td.aq-c-eta.now {
  color: #c7a76c;
}
.aq-row.more td {
  color: #6f757c;
  font-size: 11.5px;
  border-bottom: none;
}
.aq-section-count {
  font-size: 11.5px;
  color: #9aa0a6;
  font-variant-numeric: tabular-nums;
}

.aq-more-btn {
  background: none;
  border: none;
  padding: 0;
  font: inherit;
  font-size: 11.5px;
  color: #8fb0c7;
  cursor: pointer;
}
.aq-more-btn:disabled {
  color: #6f757c;
  cursor: default;
}
.aq-more-btn:hover:not(:disabled) {
  text-decoration: underline;
}

.aq-row td.aq-c-rel {
  color: #6f757c;
  font-size: 11.5px;
  max-width: 0;
  width: 44%;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  padding-inline: 18px 12px;
}
.aq-table thead th.aq-c-rel {
  text-align: left;
}
.aq-author {
  color: #6f757c;
  font-size: 11px;
  margin-left: 8px;
}
.aq-size {
  color: #565c63;
  margin-left: 8px;
}
</style>
