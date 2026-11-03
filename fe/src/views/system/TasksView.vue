<!--
  Listenarr - Audiobook Management System
  Copyright (C) 2024-2026 Listenarr Contributors

  This program is free software: you can redistribute it and/or modify
  it under the terms of the GNU Affero General Public License as published
  by the Free Software Foundation, either version 3 of the License, or
  (at your option) any later version.
-->
<template>
  <section class="tasks">
    <header class="tasks-head">
      <div>
        <h1>Tasks</h1>
        <p>
          Every background loop, when it last ran and when it will run again. Times are
          for this run of the application: a restart starts the record over.
        </p>
      </div>
      <button type="button" class="tasks-refresh" :disabled="loading" @click="load">
        Refresh
      </button>
    </header>

    <LoadingState v-if="loading && !tasks.length" message="Reading the schedule…" />

    <p v-else-if="error" class="tasks-error">{{ error }}</p>

    <template v-else>
      <section v-if="lanes.length" class="lanes">
        <h2>What the work is queuing behind</h2>
        <p class="lanes-intro">
          A task can say it is running and still appear to do nothing, because it is
          waiting for a place. Each of these is one thing the work contends for — a
          server that should not be hammered, a card, the machine's own CPU. A freed
          place goes to whatever is finishing a book before it goes to anything looking
          for new ones.
        </p>
        <ul class="lane-list">
          <li
            v-for="lane in lanes"
            :key="lane.key"
            class="lane"
            :class="{ busy: lane.running > 0, blocked: lane.waiting > 0 }"
          >
            <div class="lane-head">
              <span class="lane-label">{{ lane.label }}</span>
              <span class="lane-count">{{ occupancy(lane) }}</span>
            </div>
            <div v-if="lane.limit" class="lane-bar" :title="occupancy(lane)">
              <span
                v-for="slot in lane.limit"
                :key="slot"
                class="lane-slot"
                :class="{ taken: slot <= lane.running }"
              />
            </div>
            <p class="lane-detail">{{ lane.detail }}</p>
            <p v-if="lane.note" class="lane-note">{{ lane.note }}</p>
            <p v-if="lane.waiting > 0" class="lane-waiting">
              {{ lane.waiting }} waiting for a place<template v-if="lane.waitingToFinish > 0">, {{ lane.waitingToFinish }} of them finishing a
                book — those go first</template>
            </p>
            <p class="lane-control">
              {{
                lane.control === 'enforced'
                  ? `At most ${lane.limit} at once, held here.`
                  : 'Limited elsewhere; shown so the picture is complete.'
              }}
            </p>
            <ul v-if="lane.tasks.length" class="lane-tasks">
              <li
                v-for="task in lane.tasks"
                :key="task.name"
                :class="{ running: task.running, exploring: task.priority === 'exploring' }"
                :title="task.priority === 'exploring'
                  ? `${task.label} waits here while anything finishing a book is queued`
                  : `${task.label} takes a place here before anything exploring`"
              >
                {{ task.label }}
              </li>
            </ul>
            <p v-else class="lane-tasks-empty">No scheduled task; asked for on demand.</p>
          </li>
        </ul>
      </section>

      <h2 class="tasks-heading">Every loop</h2>
      <table class="tasks-table">
        <thead>
          <tr>
            <th>Name</th>
            <th>Goes first?</th>
            <th>Queues behind</th>
            <th>Interval</th>
            <th>Last run</th>
            <th>Took</th>
            <th>Next run</th>
            <th><span class="sr-only">Run now</span></th>
          </tr>
        </thead>
        <tbody>
          <tr v-for="task in tasks" :key="task.name" :class="{ running: task.running }">
            <td class="tasks-name">
              <span class="tasks-label">
                {{ task.label }}
                <button
                  v-if="task.description"
                  type="button"
                  class="tasks-info"
                  :aria-label="`What ${task.label} does`"
                  :title="task.description"
                  @click="explain(task)"
                >
                  i
                </button>
              </span>
              <span class="tasks-key">{{ task.name }}</span>
              <span v-if="task.lastOutcome === 'Failed'" class="tasks-failed">last run failed</span>
            </td>
            <td>
              <span
                class="tasks-priority"
                :class="task.priority"
                :title="task.priority === 'finishing'
                  ? 'Finishes a book already started. Takes a contended place ahead of anything exploring, whatever order they asked in.'
                  : 'Goes looking for books nobody has asked for yet. Waits while anything finishing a book is queued.'"
              >{{ task.priority === 'finishing' ? 'first' : 'waits' }}</span>
            </td>
            <td class="tasks-lanes">
              <span v-if="!task.lanes.length" class="tasks-lane-none">nothing</span>
              <span
                v-for="key in task.lanes"
                :key="key"
                class="tasks-lane"
                :title="laneLabel(key)"
              >{{ laneLabel(key) }}</span>
            </td>
            <td>{{ duration(task.intervalSeconds) }}</td>
            <td>{{ task.lastStartedAt ? ago(task.lastStartedAt) : 'never this run' }}</td>
            <td>{{ task.lastDurationSeconds === null ? '—' : took(task.lastDurationSeconds) }}</td>
            <td>
              <span v-if="task.running">running now</span>
              <span v-else-if="task.nextDueAt">{{ until(task.nextDueAt) }}</span>
              <span v-else>—</span>
            </td>
            <td class="tasks-run">
              <button
                type="button"
                :disabled="task.running || waking === task.name"
                :title="`Wake ${task.name} so its next cycle starts now`"
                @click="run(task.name)"
              >
                Run now
              </button>
            </td>
          </tr>
        </tbody>
      </table>
    </template>

    <p class="tasks-note">
      <strong>Goes first</strong> is not a setting — it follows from what a job is for, and
      is fixed in the build. A job that finishes a book already started takes a contended
      place ahead of one looking for new books, whatever order they asked in. Auto-grab,
      the search for monitored books, downloading, importing, converting and tagging all go
      first; checking what is available, refreshing Discover, rebuilding the suggestion
      lists, preparing releases ahead of time and the author and series monitors all wait.
      The order <em>within</em> auto-grab — whose list its allowance is spent on — is on the
      Suggested page, behind the button beside the auto-grab switch.
    </p>

    <p class="tasks-note">
      Run now wakes a sleeping loop; it does not overrule a task that keeps an interval of
      its own. Auto-grab counts an hour between runs whoever asked, so waking it will have
      it look at its own clock and go back to sleep — use Run now on the auto-grab panel
      for that one.
    </p>
  </section>
</template>

<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref } from 'vue'
import { LoadingState } from '@/components/base'
import { apiService } from '@/services/api'
import { useToast } from '@/services/toastService'
import { describeApiError } from '@/utils/apiError'
import type { BackgroundTask, WorkLane } from '@/types'

const toast = useToast()
const tasks = ref<BackgroundTask[]>([])
const lanes = ref<WorkLane[]>([])
const loading = ref(false)
const error = ref<string | null>(null)
const waking = ref<string | null>(null)
let timer: ReturnType<typeof setInterval> | null = null

async function load() {
  loading.value = true
  try {
    const [schedule, occupancy] = await Promise.all([
      apiService.getBackgroundTasks(),
      // The lanes are the same page's second half; a failure to read them must not
      // take the schedule down with it.
      apiService.getWorkLanes().catch(() => [] as WorkLane[]),
    ])
    tasks.value = schedule
    lanes.value = occupancy
    error.value = null
  } catch (e) {
    error.value = describeApiError(e, 'The task schedule could not be read.')
  } finally {
    loading.value = false
  }
}

/** "1 of 2", or just the count where only a rate limits the lane. */
function occupancy(lane: WorkLane): string {
  return lane.limit === null ? `${lane.running} running` : `${lane.running} of ${lane.limit}`
}

function laneLabel(key: string): string {
  return lanes.value.find((lane) => lane.key === key)?.label ?? key
}

/** The tooltip is enough with a mouse; tapping needs somewhere for the words to go. */
function explain(task: BackgroundTask) {
  toast.info(task.label, task.description)
}

async function run(name: string) {
  waking.value = name
  try {
    await apiService.runBackgroundTask(name)
    toast.success('Woken', `${name} will start its next cycle now.`)
    await load()
  } catch (e) {
    toast.error('Not woken', describeApiError(e, `${name} could not be woken.`))
  } finally {
    waking.value = null
  }
}

/** "5 minutes", "6 hours" - the interval as a person would say it. */
function duration(seconds: number): string {
  if (seconds < 60) return `${seconds} seconds`
  const minutes = Math.round(seconds / 60)
  if (minutes < 60) return minutes === 1 ? 'a minute' : `${minutes} minutes`
  const hours = Math.round(minutes / 60)
  if (hours < 24) return hours === 1 ? 'an hour' : `${hours} hours`
  const days = Math.round(hours / 24)
  return days === 1 ? 'a day' : `${days} days`
}

function took(seconds: number): string {
  if (seconds < 1) return 'under a second'
  if (seconds < 60) return `${seconds.toFixed(1)}s`
  return duration(Math.round(seconds))
}

function ago(iso: string): string {
  const seconds = Math.max(0, (Date.now() - Date.parse(iso)) / 1000)
  return seconds < 10 ? 'just now' : `${duration(Math.round(seconds))} ago`
}

function until(iso: string): string {
  const seconds = (Date.parse(iso) - Date.now()) / 1000
  return seconds <= 5 ? 'any moment' : `in ${duration(Math.round(seconds))}`
}

onMounted(() => {
  load()
  // The point of the page is watching a wait tick down, so it refreshes itself.
  timer = setInterval(load, 10_000)
})

onBeforeUnmount(() => {
  if (timer) clearInterval(timer)
})
</script>

<style scoped>
.tasks {
  padding: 1.5rem;
}

.tasks-head {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  gap: 1rem;
  margin-bottom: 1.25rem;
}

.tasks-head h1 {
  margin: 0 0 0.25rem;
  font-size: 1.4rem;
}

.tasks-head p {
  margin: 0;
  max-width: 54ch;
  opacity: 0.75;
  font-size: 0.9rem;
}

.lanes {
  margin-bottom: 2rem;
}

.lanes h2,
.tasks-heading {
  margin: 0 0 0.3rem;
  font-size: 1.05rem;
}

.lanes-intro {
  margin: 0 0 1rem;
  max-width: 68ch;
  font-size: 0.87rem;
  opacity: 0.72;
}

.lane-list {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(17rem, 1fr));
  gap: 0.75rem;
  margin: 0;
  padding: 0;
  list-style: none;
}

.lane {
  border: 1px solid rgba(128, 128, 128, 0.28);
  border-radius: 0.5rem;
  padding: 0.7rem 0.8rem;
}

.lane.busy {
  border-color: rgba(120, 180, 140, 0.6);
}

.lane.blocked {
  border-color: rgba(220, 170, 110, 0.7);
}

.lane-head {
  display: flex;
  align-items: baseline;
  justify-content: space-between;
  gap: 0.5rem;
}

.lane-label {
  font-weight: 600;
  font-size: 0.95rem;
}

.lane-count {
  font-size: 0.8rem;
  opacity: 0.7;
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
}

.lane-bar {
  display: flex;
  gap: 0.2rem;
  margin: 0.45rem 0 0.1rem;
}

.lane-slot {
  flex: 1;
  height: 0.3rem;
  border-radius: 0.15rem;
  background: rgba(128, 128, 128, 0.25);
}

.lane-slot.taken {
  background: rgba(120, 180, 140, 0.85);
}

.lane-detail {
  margin: 0.45rem 0 0;
  font-size: 0.8rem;
  opacity: 0.68;
}

.lane-note {
  margin: 0.3rem 0 0;
  font-size: 0.8rem;
  opacity: 0.9;
}

.lane-waiting {
  margin: 0.3rem 0 0;
  font-size: 0.8rem;
  color: #d9ad7b;
}

.lane-control {
  margin: 0.3rem 0 0;
  font-size: 0.74rem;
  opacity: 0.5;
}

.lane-tasks {
  display: flex;
  flex-wrap: wrap;
  gap: 0.25rem;
  margin: 0.55rem 0 0;
  padding: 0;
  list-style: none;
}

.lane-tasks li {
  font-size: 0.74rem;
  padding: 0.1rem 0.4rem;
  border-radius: 0.75rem;
  background: rgba(128, 128, 128, 0.16);
}

.lane-tasks li.running {
  background: rgba(120, 180, 140, 0.3);
  font-weight: 600;
}

.lane-tasks-empty {
  margin: 0.55rem 0 0;
  font-size: 0.74rem;
  opacity: 0.45;
}

.tasks-priority {
  font-size: 0.72rem;
  padding: 0.08rem 0.4rem;
  border-radius: 0.75rem;
  cursor: help;
  white-space: nowrap;
}

.tasks-priority.finishing {
  background: rgba(120, 180, 140, 0.28);
}

.tasks-priority.exploring {
  background: rgba(128, 128, 128, 0.18);
  opacity: 0.8;
}

.lane-tasks li.exploring {
  opacity: 0.62;
}

.tasks-lanes {
  max-width: 14rem;
}

.tasks-lane {
  display: inline-block;
  font-size: 0.72rem;
  padding: 0.08rem 0.38rem;
  margin: 0.08rem 0.15rem 0.08rem 0;
  border-radius: 0.75rem;
  background: rgba(128, 128, 128, 0.16);
  font-weight: 400;
}

.tasks-lane-none {
  font-size: 0.74rem;
  opacity: 0.4;
}

.tasks-table {
  width: 100%;
  border-collapse: collapse;
  font-size: 0.92rem;
}

.tasks-table th {
  text-align: left;
  font-weight: 600;
  padding: 0.5rem 0.75rem;
  border-bottom: 1px solid rgba(128, 128, 128, 0.35);
  opacity: 0.8;
}

.tasks-table td {
  padding: 0.55rem 0.75rem;
  border-bottom: 1px solid rgba(128, 128, 128, 0.15);
}

.tasks-table tr.running td {
  font-weight: 600;
}

.tasks-name {
  display: flex;
  flex-direction: column;
  gap: 0.15rem;
}

.tasks-label {
  display: inline-flex;
  align-items: center;
  gap: 0.4rem;
  font-weight: 500;
}

.tasks-info {
  width: 1.05rem;
  height: 1.05rem;
  border-radius: 50%;
  border: 1px solid currentColor;
  background: none;
  color: inherit;
  opacity: 0.55;
  font-size: 0.7rem;
  font-style: italic;
  line-height: 1;
  cursor: help;
  padding: 0;
}

.tasks-info:hover,
.tasks-info:focus-visible {
  opacity: 1;
}

.tasks-key {
  font-size: 0.74rem;
  opacity: 0.45;
  font-family: var(--font-mono, monospace);
}

.tasks-failed {
  font-size: 0.78rem;
  color: #d98b8b;
  font-weight: 400;
}

.tasks-run {
  text-align: right;
}

.tasks-note {
  margin-top: 1rem;
  max-width: 70ch;
  font-size: 0.85rem;
  opacity: 0.7;
}

.tasks-error {
  color: #d98b8b;
}

.sr-only {
  position: absolute;
  width: 1px;
  height: 1px;
  overflow: hidden;
  clip: rect(0 0 0 0);
}
</style>
