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
        <div class="aq-budget-figure">{{ b.figure }}</div>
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
          ><strong>{{ queue.queued }}</strong> waiting for a verdict</span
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
           tells you whether there is room to go faster. -->
      <ul v-if="slots.length" class="aq-flight">
        <li
          v-for="(slot, i) in slots"
          :key="slot.asin ?? `idle-${i}`"
          class="aq-flight-row"
          :class="{ idle: !slot.asin }"
        >
          <PhSpinner v-if="slot.asin" class="ph-spin" :size="13" />
          <span v-else class="aq-slot-idle" />
          <span class="aq-slot-n">{{ i + 1 }}</span>
          <span class="aq-flight-title">{{ slot.asin ? slot.title : 'idle' }}</span>
          <span v-if="slot.asin" class="aq-step">{{ stepLabel(slot) }}</span>
          <span v-if="slot.asin" class="aq-flight-from">{{ sourceName(slot.sourceKey) }}</span>
          <span v-if="slot.asin" class="aq-elapsed">{{ since(slot.startedAt) }}</span>
        </li>
      </ul>
      <p v-if="!inFlight.length" class="aq-empty">
        {{
          queue && !queue.checking
            ? 'Nothing is being checked: the background loops are off.'
            : queue && queue.queued === 0
              ? 'Nothing is due to be checked right now.'
              : 'Between batches.'
        }}
      </p>
    </section>

    <!-- The lists, in the order the grab-order modal sets, which is the order they are
         checked in. A list the order disables is still shown, greyed: "why is this one
         never checked" is a question the page should answer. -->
    <section class="aq-section">
      <h3 class="aq-h">Lists, in grab order</h3>
      <ol v-if="sections.length" class="aq-sections">
        <li v-for="s in sections" :key="s.key" class="aq-section-row" :class="{ off: !s.enabled }">
          <div class="aq-section-head">
            <span class="aq-pos">{{ s.position }}</span>
            <span class="aq-section-name">{{ sourceName(s.key) }}</span>
            <span class="aq-section-kind">{{ kindLabel(s.kind) }}</span>
            <span v-if="!s.enabled" class="aq-section-off">not grabbed from</span>
            <span v-else-if="s.queued" class="aq-section-count">{{ s.queued }} waiting</span>
          </div>
          <!-- The books this list will actually be asked about, in the order they will
               be taken. The number is each book's place in the whole run, so two lists
               can be read against each other. -->
          <ol v-if="s.next.length" class="aq-next">
            <li v-for="b in s.next" :key="b.asin" class="aq-next-row">
              <span class="aq-next-pos">{{ b.position }}</span>
              <span class="aq-next-title">{{ b.title }}</span>
              <span class="aq-due" :class="{ now: b.dueNow }">{{ dueLabel(b) }}</span>
            </li>
            <li v-if="s.queued > s.next.length" class="aq-next-more">
              and {{ s.queued - s.next.length }} more
            </li>
          </ol>
          <p v-else-if="s.enabled" class="aq-next-empty">Nothing from this list is due.</p>
        </li>
      </ol>
      <p v-else class="aq-empty">No list is followed yet.</p>
    </section>

    <section v-if="queue && queue.library.queued" class="aq-section">
      <h3 class="aq-h">
        From your library
        <span class="aq-pill">{{ queue.library.queued }}</span>
      </h3>
      <ol class="aq-next">
        <li v-for="b in queue.library.next" :key="b.asin" class="aq-next-row">
          <span class="aq-next-pos">{{ b.position }}</span>
          <span class="aq-next-title">{{ b.title }}</span>
          <span class="aq-due" :class="{ now: b.dueNow }">{{ dueLabel(b) }}</span>
        </li>
        <li v-if="queue.library.queued > queue.library.next.length" class="aq-next-more">
          and {{ queue.library.queued - queue.library.next.length }} more
        </li>
      </ol>
    </section>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref } from 'vue'
import { PhSpinner } from '@phosphor-icons/vue'
import { apiService } from '@/services/api'
import { useAutoGrabStore } from '@/stores/autoGrab'
import type { AcquisitionQueue } from '@/types'

/**
 * How often the queue is re-read. Five seconds: the in-flight list turns over in
 * about that, and the endpoint spends no allowance to answer, so there is nothing to
 * save by asking less often.
 */
const PollMs = 5000

const autoGrab = useAutoGrabStore()
const queue = ref<AcquisitionQueue | null>(null)
const error = ref<string | null>(null)
let timer: number | null = null

const inFlight = computed(() => queue.value?.inFlight ?? [])
const sections = computed(() => queue.value?.sections ?? [])

/**
 * A clock that ticks on its own, so an elapsed time and a countdown move every second
 * without asking the server every second. The poll brings new facts; this moves the
 * numbers between polls.
 */
const now = ref(Date.now())
let clockTimer: number | null = null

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
function dueLabel(book: { dueAt: string | null; dueNow: boolean }): string {
  if (book.dueNow) return 'due now'
  if (!book.dueAt) return 'never checked'
  const at = new Date(book.dueAt).getTime()
  if (Number.isNaN(at)) return ''
  return `in ${duration(Math.round((at - now.value) / 1000))}`
}

/** The pacing line in the header: a countdown where there is one, else the real cadence. */
const cadence = computed(() => {
  const q = queue.value
  if (!q || !q.checking) return ''
  if (q.nextCheckAt) {
    const left = Math.round((new Date(q.nextCheckAt).getTime() - now.value) / 1000)
    return left > 0 ? `next batch in ${duration(left)}` : 'next batch due'
  }
  // Interval 0 is not "every zero seconds", it is "whenever a book falls due", and a
  // countdown that sits at 0:00 would read as stuck. Say when the last one went instead.
  const last = q.lastCheckAt ? Math.round((now.value - new Date(q.lastCheckAt).getTime()) / 1000) : null
  return last === null ? 'runs as work falls due' : `continuous · last batch ${duration(last)} ago`
})

/** Seconds as a clock a person reads at a glance. */
function duration(seconds: number): string {
  const s = Math.max(0, seconds)
  if (s < 60) return `${s}s`
  const m = Math.floor(s / 60)
  if (m < 60) return `${m}m ${String(s % 60).padStart(2, '0')}s`
  return `${Math.floor(m / 60)}h ${String(m % 60).padStart(2, '0')}m`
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
      figure: `${t.usedThisHour} / ${t.perHour} this hour`,
      note: t.allowed
        ? `${t.usedToday} today.`
        : (t.reason ?? 'Spent for this hour.') +
          (t.nextAllowedAt ? ` Next at ${clock(t.nextAllowedAt)}.` : ''),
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
      open: lane.limit === null || lane.running < lane.limit,
      figure: lane.limit === null ? `${lane.running} running` : `${lane.running} / ${lane.limit}`,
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

function kindLabel(kind: string): string {
  if (kind === 'abook') return 'abook.link board'
  if (kind === 'discover') return 'Audible chart'
  if (kind === 'authors') return 'your authors'
  if (kind === 'series') return 'your series'
  return kind
}

function clock(iso: string): string {
  const at = new Date(iso)
  return Number.isNaN(at.getTime())
    ? iso
    : at.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' })
}

async function read() {
  try {
    queue.value = await apiService.getAcquisitionQueue()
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

.aq-flight,
.aq-sections {
  list-style: none;
  margin: 0;
  padding: 0;
}

.aq-flight-row {
  display: flex;
  align-items: center;
  gap: 9px;
  padding: 5px 0;
  font-size: 13px;
}

.aq-flight-title {
  flex: 1;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.aq-flight-from,
.aq-section-kind {
  font-size: 11.5px;
  color: #9aa0a6;
  flex: none;
}

.aq-section-row {
  display: flex;
  align-items: center;
  gap: 10px;
  padding: 5px 0;
  font-size: 13px;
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
}

@keyframes aq-spin {
  to {
    transform: rotate(360deg);
  }
}

/* A slot with nothing in it is still a slot: dimmed, never hidden, so the ceiling is
   visible even when the pipeline is idle. */
.aq-flight-row.idle {
  opacity: 0.45;
}
.aq-slot-idle {
  width: 13px;
  height: 13px;
  border: 1px dashed #4a4f55;
  border-radius: 50%;
  flex: none;
}
.aq-slot-n {
  font-size: 10.5px;
  color: #6f757c;
  font-variant-numeric: tabular-nums;
  min-width: 12px;
  flex: none;
}
.aq-step {
  font-size: 11.5px;
  color: #c7a76c;
  flex: none;
  white-space: nowrap;
}
.aq-elapsed {
  font-size: 11.5px;
  color: #9aa0a6;
  font-variant-numeric: tabular-nums;
  margin-left: auto;
  flex: none;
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
.aq-next {
  list-style: none;
  margin: 4px 0 2px 26px;
  padding: 0;
}
.aq-next-row {
  display: flex;
  align-items: baseline;
  gap: 8px;
  padding: 2px 0;
  font-size: 12.5px;
}
.aq-next-pos {
  font-size: 10.5px;
  color: #6f757c;
  font-variant-numeric: tabular-nums;
  min-width: 26px;
  text-align: right;
  flex: none;
}
.aq-next-title {
  color: #c8ccd0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.aq-next-more,
.aq-next-empty {
  font-size: 11.5px;
  color: #6f757c;
  margin: 2px 0 2px 26px;
  list-style: none;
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
</style>
