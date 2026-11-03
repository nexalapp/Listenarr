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
      When two jobs want the same thing at once, the one higher up gets it. A job only
      ever competes with the jobs it shares something with — shown beside each one — so
      moving a job above one it shares nothing with changes nothing.
    </p>

    <LoadingState v-if="loading && !jobs.length" message="Reading the order…" />
    <p v-else-if="error" class="joborder-error">{{ error }}</p>

    <template v-else>
      <ReorderableList :items="rows" numbered empty="No job has registered yet." @move="move" />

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

const rows = computed<ReorderableItem[]>(() =>
  jobs.value.map((job) => ({
    key: job.name,
    label: job.label,
    note: job.lanes.length ? `competes for: ${job.lanes.join(', ')}` : 'competes for nothing',
    aside: job.running ? 'running' : undefined,
    title: job.description || undefined,
    muted: !job.registered,
  })),
)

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

function move(index: number, by: number) {
  const target = index + by
  if (target < 0 || target >= jobs.value.length) return
  const next = [...jobs.value]
  const [moved] = next.splice(index, 1)
  next.splice(target, 0, moved!)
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
