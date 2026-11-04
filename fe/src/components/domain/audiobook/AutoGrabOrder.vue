<!--
  Listenarr - Audiobook Management System
  Copyright (C) 2024-2026 Listenarr Contributors

  This program is free software: you can redistribute it and/or modify
  it under the terms of the GNU Affero General Public License as published
  by the Free Software Foundation, either version 3 of the License, or
  (at your option) any later version.
-->
<!--
  The followed lists, in the order a run spends its allowance on them.

  Lifted out of the auto-grab panel so the tab that arms a list can show the same
  control rather than linking away to it. One implementation, two places: the tick
  and the order are halves of one decision and were in rooms that could not see
  each other.
-->
<template>
  <div class="autograb-order">
    <p v-if="hint" class="autograb-hint">
      The order decides whose books a run's allowance is spent on. Drag is overkill for five
      rows, so use the arrows.
    </p>

    <ReorderableList
      :items="rows"
      empty="No list is ticked. Tick one here, or on the list itself."
      @move="move"
      @toggle="toggle"
    />
  </div>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import { ReorderableList } from '@/components/base'
import type { ReorderableItem } from '@/components/base'
import { useAutoGrabStore } from '@/stores/autoGrab'

const props = defineProps<{
  /**
   * How to name a followed list, keyed "kind" or "kind:sectionId". A chart category or
   * board names itself in the preview, which is where its name is known.
   */
  labels?: Record<string, string>
  /** The explanatory line; off where the surrounding page already says it. */
  hint?: boolean
}>()

const store = useAutoGrabStore()

function planned(key: string) {
  return store.plan?.bySource.find(
    (count) => (count.sectionId ? `${count.kind}:${count.sectionId}` : count.kind) === key,
  )
}

/**
 * Which tab a row came from. Sixteen rows of category names say nothing about whether
 * "Horror" is an Audible chart or an abook.link board, and the two read alike - the
 * list was unreadable without it.
 */
const whichTab: Record<string, string> = {
  authors: 'Your library',
  series: 'Your library',
  discover: 'Discover',
  abook: 'Newly posted',
}

const rows = computed<ReorderableItem[]>(() =>
  store.sources.map((source) => {
    const key = source.sectionId ? `${source.kind}:${source.sectionId}` : source.kind
    return {
      key,
      enabled: source.enabled,
      // The preview first - it knows a chart category's name best - then the cached
      // catalogue, which survives a save clearing the preview, and only then the raw key.
      label: planned(key)?.label ?? store.nameFor(key) ?? props.labels?.[key] ?? key,
      note: whichTab[source.kind],
      aside: planned(key)?.available != null ? `${planned(key)!.available} ready` : undefined,
    }
  }),
)

function toggle(key: string) {
  const source = store.sources.find(
    (candidate) =>
      (candidate.sectionId ? `${candidate.kind}:${candidate.sectionId}` : candidate.kind) === key,
  )
  if (source) store.toggle(source.kind, source.sectionId)
}

async function move(index: number, by: number) {
  const current = store.settings ?? { enabled: false, intervalMinutes: 60, sources: [] }
  const sources = [...current.sources]
  const target = index + by
  if (target < 0 || target >= sources.length) return
  const [moved] = sources.splice(index, 1)
  sources.splice(target, 0, moved!)
  await store.save({ ...current, sources })
}
</script>

<style scoped>
.autograb-hint {
  margin: 0 0 0.5rem;
  font-size: 0.82rem;
  opacity: 0.7;
}









</style>
