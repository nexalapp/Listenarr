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
  <div class="form-section">
    <h3><PhTelevisionSimple /> Media Server</h3>
    <div class="form-body">
      <FormRow
        label="Plex Server"
        help="Plex's address as this server reaches it, e.g. http://192.168.1.10:32400. Leave empty to tell no media server anything."
      >
        <input
          v-model="serverUrl"
          type="text"
          class="form-input"
          placeholder="http://plex:32400"
          @change="updateField('plexServerUrl', serverUrl.trim())"
        />
      </FormRow>

      <FormRow
        label="Plex Token"
        help="An X-Plex-Token for an account with access to the audiobook library."
      >
        <input
          v-model="token"
          type="password"
          class="form-input"
          autocomplete="off"
          placeholder="X-Plex-Token"
          @change="updateField('plexToken', token.trim())"
        />
        <p class="media-note">
          Plex reads an audiobook's album, author and summary only from its files, and only the
          first time it sees the album: a later scan finds moved files but keeps the old title. So
          after Listenarr writes tags, converts or renames a book, it asks Plex to scan that
          book's folder and re-read its album.
        </p>
        <div class="media-test">
          <button type="button" class="btn btn-secondary" :disabled="testing" @click="test">
            <PhSpinner v-if="testing" class="spin" :size="14" />
            Test connection
          </button>
          <span v-if="result" :class="['media-result', result.success ? 'ok' : 'bad']">
            <PhCheckCircle v-if="result.success" :size="16" />
            <PhWarningCircle v-else :size="16" />
            {{ result.message }}
            <template v-if="result.libraries.length">({{ result.libraries.join(', ') }})</template>
          </span>
        </div>
      </FormRow>
    </div>
  </div>
</template>

<script setup lang="ts">
import { ref, watch } from 'vue'
import {
  PhCheckCircle,
  PhSpinner,
  PhTelevisionSimple,
  PhWarningCircle,
} from '@phosphor-icons/vue'
import FormRow from '@/components/settings/FormRow.vue'
import { apiService } from '@/services/api'
import { logger } from '@/utils/logger'
import type { ApplicationSettings, MediaServerConnectionResult } from '@/types'

const props = defineProps<{ settings: Partial<ApplicationSettings> }>()
const emit = defineEmits<{
  'update:settings': [value: Partial<ApplicationSettings>]
}>()

const serverUrl = ref(props.settings.plexServerUrl ?? '')
const token = ref(props.settings.plexToken ?? '')
const testing = ref(false)
const result = ref<MediaServerConnectionResult | null>(null)

watch(
  () => props.settings.plexServerUrl,
  (value) => (serverUrl.value = value ?? ''),
)
watch(
  () => props.settings.plexToken,
  (value) => (token.value = value ?? ''),
)

const updateField = <K extends keyof ApplicationSettings>(
  key: K,
  value: ApplicationSettings[K],
) => {
  result.value = null
  emit('update:settings', { ...props.settings, [key]: value })
}

async function test() {
  testing.value = true
  result.value = null
  try {
    result.value = await apiService.testMediaServer(serverUrl.value.trim(), token.value.trim())
  } catch (err) {
    logger.error('Could not test the media server connection', err)
    result.value = { success: false, message: 'The test request failed.', libraries: [] }
  } finally {
    testing.value = false
  }
}
</script>

<style scoped>
.media-note {
  margin: 0.5rem 0 0;
  font-size: 0.8125rem;
  color: var(--text-secondary, #adb5bd);
  line-height: 1.5;
}

.media-test {
  margin-top: 0.75rem;
  display: flex;
  align-items: center;
  gap: 0.75rem;
  flex-wrap: wrap;
}

.media-result {
  display: inline-flex;
  align-items: center;
  gap: 0.35rem;
  font-size: 0.875rem;
}

.media-result.ok {
  color: var(--success-color, #51cf66);
}

.media-result.bad {
  color: var(--danger-color, #ff6b6b);
}

.spin {
  animation: spin 1s linear infinite;
}

@keyframes spin {
  to {
    transform: rotate(360deg);
  }
}
</style>
