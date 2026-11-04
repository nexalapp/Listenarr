<!--
  Listenarr - Audiobook Management System
  Copyright (C) 2024-2026 Listenarr Contributors

  This program is free software: you can redistribute it and/or modify
  it under the terms of the GNU Affero General Public License as published
  by the Free Software Foundation, either version 3 of the License, or
  (at your option) any later version.
-->
<!--
  The way in to the grab order: which followed list a run spends its allowance on first.

  This is the order people come to the Suggested page looking for, and until now it was
  the last thing inside the auto-grab popover, under the switch, the interval and two
  checkboxes. Asked for as "a config button that opens a modal", which is what this is.
-->
<template>
  <span class="graborder">
    <button
      type="button"
      class="btn btn-secondary"
      title="Which of your followed lists auto-grab spends each run on first"
      @click="open = true"
    >
      <PhSortAscending :size="14" />
      Grab order
    </button>

    <div
      v-if="open"
      class="graborder-backdrop"
      role="dialog"
      aria-modal="true"
      aria-label="The order auto-grab spends a run on your lists"
      @click.self="open = false"
    >
      <div class="graborder-card">
        <header>
          <h2>Which list auto-grab draws from first</h2>
          <button type="button" aria-label="Close" @click="open = false">×</button>
        </header>

        <AutoGrabOrder :labels="labels" hint />

        <section class="graborder-add">
          <h3>
            Add a list
            <small>
              Anything ticked here joins the order above. Chart categories are Discover;
              abook.link boards are Newly posted.
            </small>
          </h3>

          <LoadingState v-if="loading" message="Reading the categories and boards…" />
          <p v-else-if="error" class="graborder-error">{{ error }}</p>

          <template v-else>
            <div v-for="group in available" :key="group.key" class="graborder-group">
              <h4>{{ group.label }}</h4>
              <p v-if="!group.options.length" class="graborder-none">
                Everything here is already in the order.
              </p>
              <label v-for="option in group.options" :key="option.key" class="graborder-option">
                <input type="checkbox" :checked="false" @change="add(group.kind, option.id)" />
                <span>{{ option.name }}</span>
              </label>
            </div>
          </template>
        </section>
      </div>
    </div>
  </span>
</template>

<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { PhSortAscending } from '@phosphor-icons/vue'
import { LoadingState } from '@/components/base'
import { apiService } from '@/services/api'
import { useAutoGrabStore } from '@/stores/autoGrab'
import { describeApiError } from '@/utils/apiError'
import AutoGrabOrder from './AutoGrabOrder.vue'
import type { AutoGrabKind, DiscoverSectionOption } from '@/types'

defineProps<{ labels?: Record<string, string> }>()

const store = useAutoGrabStore()
const open = ref(false)
const loading = ref(false)
const error = ref<string | null>(null)
const charts = ref<DiscoverSectionOption[]>([])
const boards = ref<DiscoverSectionOption[]>([])

/**
 * Everything auto-grab could draw from that it is not drawing from yet.
 *
 * Both section catalogues are read here rather than only on their own tabs, because
 * "how do I set up auto-grab for Discover" had no answer in one place: the order
 * listed what was already ticked, and the ticking lived inside each tab's section
 * picker, which is a different page and a different question.
 */
const available = computed(() => [
  {
    key: 'library',
    kind: 'authors' as AutoGrabKind,
    label: 'From your library',
    options: [
      { key: 'authors', id: null, name: 'From your authors', kind: 'authors' as AutoGrabKind },
      { key: 'series', id: null, name: 'From your series', kind: 'series' as AutoGrabKind },
    ].filter((option) => !store.includes(option.kind)),
  },
  {
    key: 'discover',
    kind: 'discover' as AutoGrabKind,
    label: 'Discover — Audible chart categories',
    options: charts.value
      .filter((option) => !store.includes('discover', option.id))
      .map((option) => ({ key: `discover:${option.id}`, id: option.id, name: option.name })),
  },
  {
    key: 'abook',
    kind: 'abook' as AutoGrabKind,
    label: 'Newly posted — abook.link boards',
    options: boards.value
      .filter((option) => !store.includes('abook', option.id))
      .map((option) => ({ key: `abook:${option.id}`, id: option.id, name: option.name })),
  },
])

async function add(kind: AutoGrabKind, sectionId: string | null) {
  await store.toggle(kind, sectionId)
}

async function load() {
  loading.value = true
  try {
    // The settings and the preview as well as the catalogues: the order list reads the
    // followed sources from the store and their names from the preview, and this button
    // is now the only thing that opens it - the panel used to do this loading.
    await store.load()
    const [chartCatalog, boardCatalog] = await Promise.all([
      store.preview(),
      apiService.getDiscoverSections('charts').catch(() => ({ options: [] })),
      apiService.getDiscoverSections('abook').catch(() => ({ options: [] })),
    ]).then(([, charts_, boards_]) => [charts_, boards_] as const)
    charts.value = chartCatalog.options ?? []
    boards.value = boardCatalog.options ?? []
    error.value = null
  } catch (e) {
    error.value = describeApiError(e, 'The categories and boards could not be read.')
  } finally {
    loading.value = false
  }
}

// Read when it is opened, not on mount: two catalogue requests for a modal nobody has
// opened is two requests nobody asked for.
watch(open, (isOpen) => {
  if (isOpen && !charts.value.length && !boards.value.length) load()
})
</script>

<style scoped>
.graborder-backdrop {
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

.graborder-card {
  background: var(--color-background, #1b1b1b);
  border: 1px solid rgba(128, 128, 128, 0.35);
  border-radius: 0.6rem;
  padding: 1.25rem;
  width: min(34rem, 100%);
  text-align: left;
}

.graborder-card header {
  display: flex;
  align-items: baseline;
  justify-content: space-between;
  gap: 1rem;
  margin-bottom: 0.75rem;
}

.graborder-card h2 {
  margin: 0;
  font-size: 1.1rem;
}

.graborder-card header button {
  background: none;
  border: none;
  color: inherit;
  font-size: 1.3rem;
  line-height: 1;
  cursor: pointer;
  opacity: 0.7;
}

.graborder-add {
  margin-top: 1.25rem;
  padding-top: 1rem;
  border-top: 1px solid rgba(128, 128, 128, 0.25);
}

.graborder-add h3 {
  margin: 0 0 0.6rem;
  font-size: 0.92rem;
  display: flex;
  flex-direction: column;
}

.graborder-add h3 small {
  font-weight: 400;
  font-size: 0.76rem;
  opacity: 0.62;
}

.graborder-group {
  margin-bottom: 0.8rem;
}

.graborder-group h4 {
  margin: 0 0 0.3rem;
  font-size: 0.8rem;
  opacity: 0.75;
  font-weight: 600;
}

.graborder-option {
  display: flex;
  align-items: center;
  gap: 0.4rem;
  font-size: 0.85rem;
  padding: 0.1rem 0;
}

.graborder-none {
  margin: 0;
  font-size: 0.78rem;
  opacity: 0.5;
}

.graborder-error {
  color: #d98b8b;
  font-size: 0.85rem;
}
</style>
