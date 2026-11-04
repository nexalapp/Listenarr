<!--
  Listenarr - Audiobook Management System
  Copyright (C) 2024-2026 Listenarr Contributors

  This program is free software: you can redistribute it and/or modify
  it under the terms of the GNU Affero General Public License as published
  by the Free Software Foundation, either version 3 of the License, or
  (at your option) any later version.
-->
<!--
  Every background job, in the order a contended place is offered to them.

  The same control as the followed-list order, over the same ReorderableList, because
  it is the same gesture: this is an order, and the auto-grab list order is an order,
  and two implementations of that would drift.

  What it must not pretend: a position is global and contention is not. Two jobs race
  only where they want the same thing, so each row carries what it contends for and
  the note says plainly that moving one above another it shares no lane with changes
  nothing.
-->
<template>
  <div class="joborder">
    <p class="joborder-hint">
      Jobs only compete where they want the same thing, so they are grouped by what that
      is. Within a group, the one higher up gets it first. A job that wants several things
      appears in each group it competes in, and moving it moves it everywhere — there is
      one order, shown where it has an effect.
    </p>

    <LoadingState v-if="loading && !jobs.length" message="Reading the order…" />
    <p v-else-if="error" class="joborder-error">{{ error }}</p>

    <template v-else>
      <section v-for="group in groups" :key="group.key" class="joborder-group">
        <h3>
          {{ group.label }}
          <small>{{ group.detail }}</small>
        </h3>
        <ReorderableList
          :items="group.items"
          empty="Nothing competes for this."
          @move="(index, by) => moveWithin(group, index, by)"
        />
      </section>

      <section v-if="idle.length" class="joborder-group inert">
        <h3>
          Competes for nothing
          <small>These never wait on another job, so their order has no effect.</small>
        </h3>
        <ul class="joborder-idle">
          <li v-for="job in idle" :key="job.name">{{ job.label }}</li>
        </ul>
      </section>

      <div class="joborder-actions">
        <button type="button" :disabled="saving || !dirty" @click="save">
          {{ saving ? 'Saving…' : 'Save order' }}
        </button>
        <button type="button" class="link-btn" :disabled="saving" @click="reset">
          Restore the shipped order
        </button>
        <span v-if="customised && !dirty" class="joborder-state">Your own order is in use.</span>
        <span v-else-if="!dirty" class="joborder-state">The order this build ships.</span>
      </div>
    </template>
  </div>
</template>

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { LoadingState, ReorderableList } from '@/components/base'
import type { ReorderableItem } from '@/components/base'
import { apiService } from '@/services/api'
import { useToast } from '@/services/toastService'
import { describeApiError } from '@/utils/apiError'
import type { JobPriorityEntry } from '@/types'

const toast = useToast()
const jobs = ref<JobPriorityEntry[]>([])
const original = ref<string[]>([])
const customised = ref(false)
const loading = ref(false)
const saving = ref(false)
const error = ref<string | null>(null)

const dirty = computed(
  () => jobs.value.map((job) => job.name).join('\u0000') !== original.value.join('\u0000'),
)

interface JobGroup {
  key: string
  label: string
  detail: string
  items: ReorderableItem[]
  /** The job names in this group, in the order shown - what a move reorders against. */
  names: string[]
}

/**
 * One group per contended thing, each listing the jobs that want it in the order they
 * are offered it. A flat list of every job invited a comparison that mostly does not
 * exist: most pairs share no lane and ordering them changes nothing.
 */
const groups = computed<JobGroup[]>(() => {
  const byLane = new Map<string, JobPriorityEntry[]>()
  for (const job of jobs.value) {
    for (const lane of job.lanes) {
      const existing = byLane.get(lane)
      if (existing) existing.push(job)
      else byLane.set(lane, [job])
    }
  }

  return [...byLane.entries()]
    .filter(([, members]) => members.length > 1)
    .sort((a, b) => a[0].localeCompare(b[0]))
    .map(([lane, members]) => ({
      key: lane,
      label: laneLabels[lane] ?? lane,
      detail: laneDetails[lane] ?? '',
      names: members.map((job) => job.name),
      items: members.map<ReorderableItem>((job) => ({
        key: job.name,
        label: job.label,
        aside: job.running ? 'running' : undefined,
        title: job.description || undefined,
        muted: !job.registered,
      })),
    }))
})

/** Jobs in no group: either they want nothing, or nothing else wants what they want. */
const idle = computed(() => {
  const grouped = new Set(groups.value.flatMap((group) => group.names))
  return jobs.value.filter((job) => !grouped.has(job.name))
})

const laneLabels: Record<string, string> = {
  'abook:read': 'Reading abook.link',
  'abook:thank': 'Pressing thank on abook.link',
  audible: 'Asking Audible',
  prowlarr: 'Asking your indexers',
  nzbking: 'Spending NZBKing tokens',
  gpu: 'The GPU',
  cpu: 'This machine\u2019s own CPU',
  book: 'One job per book',
}

const laneDetails: Record<string, string> = {
  'abook:read': 'Two at a time. Searching the forum and opening a topic.',
  'abook:thank': 'Held to an hourly budget rather than a count.',
  audible: 'Two at a time. Chart pages, book details, chapter lists.',
  prowlarr: 'Four at a time, across every Newznab indexer.',
  nzbking: 'Metered; held to the token ledger.',
  gpu: 'Whichever enhancer worker has a card free.',
  cpu: 'ffmpeg and the local model.',
  book: 'A book is never worked on by two jobs at once.',
}

async function load() {
  loading.value = true
  try {
    const order = await apiService.getJobPriorityOrder()
    jobs.value = order.jobs
    original.value = order.jobs.map((job) => job.name)
    customised.value = order.customised
    error.value = null
  } catch (e) {
    error.value = describeApiError(e, 'The job order could not be read.')
  } finally {
    loading.value = false
  }
}

/**
 * Swaps a job with its neighbour *in this group*, which is the only comparison the
 * arrows in a group can honestly offer. There is one global order underneath, so the
 * move is applied by lifting the job out and dropping it on the other side of that
 * neighbour - the jobs in between, which compete for other things, keep their places
 * relative to each other.
 */
function moveWithin(group: JobGroup, index: number, by: number) {
  const neighbour = group.names[index + by]
  const moving = group.names[index]
  if (!neighbour || !moving) return

  const order = jobs.value.map((job) => job.name)
  const from = order.indexOf(moving)
  const to = order.indexOf(neighbour)
  if (from < 0 || to < 0) return

  // Removing the job first shifts everything after it down one, which is exactly what
  // makes `to` the right index either way: moving down it lands after the neighbour,
  // moving up it lands before it.
  const next = [...jobs.value]
  const [lifted] = next.splice(from, 1)
  next.splice(to, 0, lifted!)
  jobs.value = next
}

async function save() {
  saving.value = true
  try {
    await apiService.setJobPriorityOrder(jobs.value.map((job) => job.name))
    toast.success('Order saved', 'Each job reads its place at the start of its next cycle.')
    await load()
  } catch (e) {
    toast.error('Not saved', describeApiError(e, 'The order could not be saved.'))
  } finally {
    saving.value = false
  }
}

async function reset() {
  saving.value = true
  try {
    await apiService.setJobPriorityOrder([])
    toast.success('Restored', 'Back to the order this build ships.')
    await load()
  } catch (e) {
    toast.error('Not restored', describeApiError(e, 'The order could not be restored.'))
  } finally {
    saving.value = false
  }
}

onMounted(load)
</script>

<style scoped>
.joborder-hint {
  margin: 0 0 0.75rem;
  max-width: 62ch;
  font-size: 0.82rem;
  opacity: 0.72;
}

.joborder-group {
  margin-bottom: 1.1rem;
}

.joborder-group h3 {
  margin: 0 0 0.4rem;
  font-size: 0.9rem;
  font-weight: 600;
  display: flex;
  flex-direction: column;
}

.joborder-group h3 small {
  font-weight: 400;
  font-size: 0.76rem;
  opacity: 0.6;
}

.joborder-group.inert {
  opacity: 0.6;
}

.joborder-idle {
  list-style: none;
  margin: 0;
  padding: 0;
  display: flex;
  flex-wrap: wrap;
  gap: 0.3rem;
}

.joborder-idle li {
  font-size: 0.78rem;
  padding: 0.1rem 0.45rem;
  border-radius: 0.75rem;
  background: rgba(128, 128, 128, 0.16);
}

.joborder-actions {
  display: flex;
  align-items: center;
  gap: 0.75rem;
  margin-top: 1rem;
  flex-wrap: wrap;
}

.joborder-state {
  font-size: 0.8rem;
  opacity: 0.6;
}

.joborder-error {
  color: #d98b8b;
}
</style>
