<!--
  A short list somebody puts in order with arrows.

  The ordering control the auto-grab panel grew for its followed lists, lifted out
  so the job-priority control is the same thing rather than a second one that drifts
  from it. Drag is overkill for a dozen rows and hostile on a phone, so it is arrows.

  It owns no data: it renders the rows it is handed and reports the move. Whether a
  row can be ticked, what its aside says, what a move means - all of that belongs to
  whoever is using it.
-->
<template>
  <ul class="reorder">
    <li v-for="(item, index) in items" :key="item.key" :class="{ muted: item.muted }">
      <input
        v-if="item.enabled !== undefined"
        type="checkbox"
        :checked="item.enabled"
        :aria-label="`Include ${item.label}`"
        @change="emit('toggle', item.key)"
      />
      <span v-if="numbered" class="reorder-position">{{ index + 1 }}</span>
      <span class="reorder-label" :title="item.title">
        {{ item.label }}
        <small v-if="item.note">{{ item.note }}</small>
      </span>
      <span v-if="item.aside" class="reorder-aside">{{ item.aside }}</span>
      <button
        type="button"
        class="reorder-move"
        :disabled="index === 0"
        :aria-label="`Move ${item.label} up`"
        @click="emit('move', index, -1)"
      >
        ↑
      </button>
      <button
        type="button"
        class="reorder-move"
        :disabled="index === items.length - 1"
        :aria-label="`Move ${item.label} down`"
        @click="emit('move', index, 1)"
      >
        ↓
      </button>
    </li>
    <li v-if="items.length === 0" class="reorder-empty">
      {{ empty ?? 'Nothing to order.' }}
    </li>
  </ul>
</template>

<script setup lang="ts">
export interface ReorderableItem {
  key: string
  label: string
  /** A second line under the label. */
  note?: string
  /** Shown right-aligned before the arrows - a count, a state. */
  aside?: string
  /** Tooltip for the label. */
  title?: string
  /** Omit for a list that is only ordered; present for one that is also ticked. */
  enabled?: boolean
  /** Dimmed, for a row that is in the list but not currently doing anything. */
  muted?: boolean
}

defineProps<{
  items: ReorderableItem[]
  /** Show each row's position, for a list where the number is the point. */
  numbered?: boolean
  empty?: string
}>()

const emit = defineEmits<{
  move: [index: number, by: number]
  toggle: [key: string]
}>()
</script>

<style scoped>
.reorder {
  list-style: none;
  margin: 0;
  padding: 0;
  display: flex;
  flex-direction: column;
  gap: 0.3rem;
}

.reorder li {
  display: flex;
  align-items: center;
  gap: 0.5rem;
  font-size: 0.9rem;
}

.reorder li.muted {
  opacity: 0.55;
}

.reorder-position {
  min-width: 1.4rem;
  text-align: right;
  font-size: 0.78rem;
  opacity: 0.5;
  font-variant-numeric: tabular-nums;
}

.reorder-label {
  flex: 1;
  display: flex;
  flex-direction: column;
}

.reorder-label small {
  font-size: 0.74rem;
  opacity: 0.6;
}

.reorder-aside {
  font-size: 0.8rem;
  opacity: 0.65;
  white-space: nowrap;
}

.reorder-move {
  background: none;
  border: 1px solid rgba(128, 128, 128, 0.4);
  border-radius: 4px;
  color: inherit;
  width: 1.5rem;
  height: 1.5rem;
  line-height: 1;
  cursor: pointer;
  flex: none;
}

.reorder-move:disabled {
  opacity: 0.3;
  cursor: default;
}

.reorder-empty {
  opacity: 0.6;
  font-size: 0.85rem;
}
</style>
