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
  <!-- Which index has been asked about which book. The question it exists for is the
       one an added index raises - what has it never been asked about - which the
       queue above cannot answer: a release there keeps how its last attempt ended,
       not who was asked. -->
  <section class="ic-section">
    <h3 class="ic-h">
      Indexes asked
      <span class="ic-h-note">the latest answer each has given, per release</span>
    </h3>
    <p v-if="error" class="ic-empty">{{ error }}</p>
    <p v-else-if="!groups.length" class="ic-empty">
      {{ loaded ? 'Nothing has been recorded yet.' : 'Reading…' }}
    </p>
    <table v-else class="ic-table">
      <thead>
        <tr>
          <th class="ic-c-name" scope="col">Index</th>
          <th
            v-for="column in columns"
            :key="column.key"
            class="ic-c-n"
            scope="col"
            :title="column.hint"
          >
            {{ column.label }}
          </th>
          <th class="ic-c-when" scope="col">Last asked</th>
        </tr>
      </thead>
      <tbody v-for="group in groups" :key="group.kind">
        <tr class="ic-cat">
          <th :colspan="columns.length + 2" scope="colgroup">
            {{ group.label }}
            <span class="ic-cat-note">{{ group.note }}</span>
          </th>
        </tr>
        <tr
          v-for="index in group.indexes"
          :key="`${index.kind}:${index.indexName}`"
          class="ic-row"
          :class="{ off: !index.inUse }"
        >
          <td class="ic-c-name" :title="index.indexName">
            {{ index.indexName }}
            <span v-if="!index.inUse" class="ic-off">not in use</span>
          </td>
          <td
            v-for="column in columns"
            :key="column.key"
            class="ic-c-n"
            :class="{
              zero: !index[column.key],
              flag: column.key === 'neverAsked' && index.inUse && index[column.key] > 0,
            }"
          >
            {{ index[column.key].toLocaleString() }}
          </td>
          <td class="ic-c-when">{{ index.latest ? ago(index.latest) : 'never' }}</td>
        </tr>
      </tbody>
    </table>
    <p v-if="groups.length" class="ic-foot">
      Never asked counts the releases an index could be asked about and has no record for. When an
      index is added, the releases given up on without it are put back to be asked, twenty every
      half hour. Releases given up on before this record began are filled in at their next check.
    </p>
  </section>
</template>

<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref } from 'vue'
import { apiService } from '@/services/api'
import { describeApiError } from '@/utils/apiError'
import type { IndexCoverage } from '@/types'

type CountKey =
  | 'held'
  | 'notHeld'
  | 'incomplete'
  | 'pastRetention'
  | 'unreachable'
  | 'notAsked'
  | 'neverAsked'

const columns: { key: CountKey; label: string; hint: string }[] = [
  { key: 'held', label: 'Has it', hint: 'Releases this index has' },
  { key: 'notHeld', label: 'Does not', hint: 'It answered, and has nothing for the release' },
  { key: 'incomplete', label: 'Incomplete', hint: 'It has the release with parts missing' },
  {
    key: 'pastRetention',
    label: 'Too old',
    hint: 'Posted longer ago than this index keeps anything',
  },
  { key: 'unreachable', label: 'No answer', hint: 'It was asked and did not answer' },
  { key: 'notAsked', label: 'Not asked', hint: 'Passed over, with the reason recorded' },
  { key: 'neverAsked', label: 'Never asked', hint: 'No record at all for the release' },
]

// The record moves at the pace of the queue, a few rows a minute. A minute is often
// enough to watch a number change and seldom enough to cost nothing.
const PollMs = 60_000

const coverage = ref<IndexCoverage[]>([])
const loaded = ref(false)
const error = ref('')
const now = ref(Date.now())
let timer: number | null = null

const groups = computed(() =>
  [
    {
      kind: 'Search',
      label: 'Finding the book',
      note: 'asked by title and author',
    },
    {
      kind: 'Resolve',
      label: 'Fetching a forum post',
      note: "asked by the post's search string",
    },
  ]
    .map((group) => ({
      ...group,
      indexes: coverage.value.filter((index) => index.kind === group.kind),
    }))
    .filter((group) => group.indexes.length > 0),
)

function ago(iso: string): string {
  const minutes = Math.max(0, Math.round((now.value - new Date(iso).getTime()) / 60_000))
  if (minutes < 1) return 'just now'
  if (minutes < 60) return `${minutes}m ago`
  const hours = Math.round(minutes / 60)
  return hours < 48 ? `${hours}h ago` : `${Math.round(hours / 24)}d ago`
}

async function read() {
  try {
    coverage.value = await apiService.getIndexCoverage()
    error.value = ''
  } catch (cause) {
    error.value = describeApiError(
      cause,
      'The record of which indexes were asked could not be read.',
    )
  } finally {
    loaded.value = true
    now.value = Date.now()
  }
}

onMounted(async () => {
  await read()
  timer = window.setInterval(read, PollMs)
})

onUnmounted(() => {
  if (timer !== null) window.clearInterval(timer)
})
</script>

<style scoped>
.ic-section {
  background: #121417;
  border: 1px solid rgba(255, 255, 255, 0.07);
  border-radius: 10px;
  padding: 14px 18px;
  margin-bottom: 12px;
}
.ic-h {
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
.ic-h-note {
  margin-left: 10px;
  font-size: 11px;
  font-weight: 400;
  letter-spacing: 0;
  text-transform: none;
  color: #6f757c;
}
.ic-empty,
.ic-foot {
  margin: 0;
  font-size: 12.5px;
  color: #9aa0a6;
}
.ic-foot {
  margin-top: 10px;
  font-size: 11.5px;
  color: #6f757c;
}
.ic-table {
  width: 100%;
  border-collapse: collapse;
  font-size: 13px;
}
.ic-table thead th {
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
.ic-cat th {
  text-align: left;
  font-weight: 500;
  color: #c8ccd0;
  padding: 9px 0 5px;
  border-bottom: 1px solid #2a2d31;
}
.ic-cat-note {
  margin-left: 9px;
  font-size: 11px;
  font-weight: 400;
  color: #6f757c;
}
.ic-row td {
  padding-block: 3px;
  border-bottom: 1px solid #202326;
}
.ic-row.off td {
  opacity: 0.5;
}
.ic-c-name {
  color: #c8ccd0;
  white-space: nowrap;
}
.ic-off {
  margin-left: 8px;
  font-size: 11px;
  color: #6f757c;
}
.ic-table thead th.ic-c-n,
.ic-row td.ic-c-n {
  text-align: right;
  font-variant-numeric: tabular-nums;
  padding-inline-start: 14px;
  white-space: nowrap;
}
.ic-row td.ic-c-n {
  color: #c8ccd0;
}
.ic-row td.ic-c-n.zero {
  color: #4b5057;
}
/* The one figure that asks for something to be done: an index in use that has never
   been asked about releases it could hold. */
.ic-row td.ic-c-n.flag {
  color: #e5b567;
}
.ic-table thead th.ic-c-when,
.ic-row td.ic-c-when {
  text-align: right;
  padding-inline-start: 14px;
  white-space: nowrap;
}
.ic-row td.ic-c-when {
  color: #6f757c;
  font-size: 11px;
  font-variant-numeric: tabular-nums;
}
</style>
