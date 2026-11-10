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
        <span v-if="inFlight.length" class="aq-pill">{{ inFlight.length }}</span>
      </h3>
      <ul v-if="inFlight.length" class="aq-flight">
        <li v-for="book in inFlight" :key="book.asin" class="aq-flight-row">
          <PhSpinner class="ph-spin" :size="13" />
          <span class="aq-flight-title">{{ book.title }}</span>
          <span class="aq-flight-from">{{ sourceName(book.sourceKey) }}</span>
        </li>
      </ul>
      <p v-else class="aq-empty">
        {{
          queue && !queue.checking
            ? 'Nothing is being checked: the background loops are off.'
            : 'Nothing in flight at this instant.'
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
          <span class="aq-pos">{{ s.position }}</span>
          <span class="aq-section-name">{{ sourceName(s.key) }}</span>
          <span class="aq-section-kind">{{ kindLabel(s.kind) }}</span>
          <span v-if="!s.enabled" class="aq-section-off">not grabbed from</span>
        </li>
      </ol>
      <p v-else class="aq-empty">No list is followed yet.</p>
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
function sourceName(key: string | null): string {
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
})

onUnmounted(() => {
  if (timer !== null) window.clearInterval(timer)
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
</style>
