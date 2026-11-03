<!--
  Listenarr - Audiobook Management System
  Copyright (C) 2024-2026 Listenarr Contributors

  This program is free software: you can redistribute it and/or modify
  it under the terms of the GNU Affero General Public License as published
  by the Free Software Foundation, either version 3 of the License, or
  (at your option) any later version.
-->
<!--
  The way in to the job order, beside the auto-grab button rather than inside it.

  It started at the bottom of the auto-grab popover, under the switch, the budget,
  the interval, two checkboxes and the list order - which is nowhere, and is the same
  mistake that put the auto-grab button itself below a thousand books. A control
  nobody can find is a control that does not exist.
-->
<template>
  <span class="jobpriority">
    <button
      type="button"
      class="btn btn-secondary"
      title="When two background jobs want the same indexer, forum or card at once, which one gets it"
      @click="open = true"
    >
      <PhSlidersHorizontal :size="14" />
      Job order
    </button>

    <div
      v-if="open"
      class="jobpriority-backdrop"
      role="dialog"
      aria-modal="true"
      aria-label="Which job goes first"
      @click.self="open = false"
    >
      <div class="jobpriority-card">
        <header>
          <h2>Which job goes first</h2>
          <button type="button" aria-label="Close" @click="open = false">×</button>
        </header>
        <JobPriorityOrder />
      </div>
    </div>
  </span>
</template>

<script setup lang="ts">
import { ref } from 'vue'
import { PhSlidersHorizontal } from '@phosphor-icons/vue'
import JobPriorityOrder from './JobPriorityOrder.vue'

const open = ref(false)
</script>

<style scoped>
.jobpriority-backdrop {
  position: fixed;
  inset: 0;
  background: rgba(0, 0, 0, 0.55);
  display: flex;
  align-items: flex-start;
  justify-content: center;
  padding: 2rem 1rem;
  overflow: auto;
  z-index: 200;
}

.jobpriority-card {
  background: var(--color-background, #1b1b1b);
  border: 1px solid rgba(128, 128, 128, 0.35);
  border-radius: 0.6rem;
  padding: 1.25rem;
  width: min(46rem, 100%);
  text-align: left;
}

.jobpriority-card header {
  display: flex;
  align-items: baseline;
  justify-content: space-between;
  gap: 1rem;
  margin-bottom: 0.75rem;
}

.jobpriority-card h2 {
  margin: 0;
  font-size: 1.1rem;
}

.jobpriority-card header button {
  background: none;
  border: none;
  color: inherit;
  font-size: 1.3rem;
  line-height: 1;
  cursor: pointer;
  opacity: 0.7;
}
</style>
