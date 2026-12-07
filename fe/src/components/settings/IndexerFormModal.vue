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
  <Modal :visible="visible" size="lg" @close="closeModal">
    <template #header>
      <ModalHeader
        :title="editingIndexer || editingOwnIndex ? 'Edit Indexer' : 'Add Indexer'"
        :icon="PhGlobe"
        iconLabel="Indexer"
        @close="closeModal"
      />
    </template>

    <template #default>
      <ModalForm :submitting="saving" @submit="handleSubmit">
        <ModalBody>
          <!-- What kind of source this is comes first: it decides every field below. -->
          <FormSection title="Type" :icon="PhGlobe">
            <div class="indexer-types" role="radiogroup" aria-label="Indexer type">
              <button
                v-for="option in typeOptions"
                :key="option.value"
                type="button"
                role="radio"
                class="indexer-type-option"
                :class="{ selected: selectedType === option.value }"
                :aria-checked="selectedType === option.value"
                :data-type="option.value"
                @click="chooseType(option.value)"
              >
                <strong>{{ option.label }}</strong>
                <small>{{ option.hint }}</small>
              </button>
            </div>
          </FormSection>

          <!-- The own index is not somebody's service with an address and a key: it is
               read by this app from the operator's news provider, so its form is its own. -->
          <FormSection v-if="isOwnIndex" title="Your Usenet provider" :icon="PhGear">
            <OwnIndexPanel mode="form" @saved="emit('saved')" />
          </FormSection>

          <template v-else>
            <!-- Activation -->
            <FormSection title="Activation" :icon="PhToggleRight">
              <CheckboxCard
                v-model="formData.isEnabled"
                title="Enable"
                description="Enable this indexer"
              />
            </FormSection>

            <!-- Basic Information -->
            <FormSection title="Basic Information" :icon="PhGlobe">
              <FormRow label="Name *" labelFor="name">
                <input
                  id="name"
                  v-model="formData.name"
                  type="text"
                  required
                  placeholder="e.g., My Indexer"
                />
              </FormRow>

              <FormRow
                v-if="formData.implementation !== 'InternetArchive'"
                label="URL *"
                labelFor="url"
              >
                <select
                  v-if="formData.implementation === 'MyAnonamouse'"
                  id="url"
                  v-model="formData.url"
                  required
                >
                  <option value="https://www.myanonamouse.net">https://www.myanonamouse.net</option>
                </select>
                <input
                  v-else
                  id="url"
                  v-model="formData.url"
                  type="url"
                  required
                  :placeholder="'https://indexer.example.com'"
                />
              </FormRow>

              <!-- MyAnonamouse Authentication & Options -->
              <div v-if="formData.implementation === 'AbookLink'" class="form-section">
                <h4>abook.link Settings</h4>
                <FormRow label="Username *" labelFor="abook-username">
                  <input
                    id="abook-username"
                    v-model="abookUsername"
                    type="text"
                    autocomplete="off"
                    :required="formData.implementation === 'AbookLink'"
                    placeholder="Your abook.link forum username"
                  />
                </FormRow>
                <FormRow label="Password *" labelFor="abook-password">
                  <input
                    id="abook-password"
                    v-model="abookPassword"
                    type="password"
                    autocomplete="new-password"
                    :required="formData.implementation === 'AbookLink'"
                    placeholder="Your abook.link forum password"
                  />
                </FormRow>
                <small class="info-text">
                  <PhInfo />
                  Listenarr signs in once and keeps the session, so it only needs your password when
                  the session expires. It is encrypted before it is stored and is never sent back to
                  this page.
                </small>
                <FormRow label="New forum username" labelFor="abook-new-username">
                  <input
                    id="abook-new-username"
                    v-model="abookNewUsername"
                    type="text"
                    autocomplete="off"
                    placeholder="Only if it differs from the one above"
                  />
                </FormRow>
                <FormRow label="New forum password" labelFor="abook-new-password">
                  <input
                    id="abook-new-password"
                    v-model="abookNewPassword"
                    type="password"
                    autocomplete="new-password"
                    placeholder="Only if it differs from the one above"
                  />
                </FormRow>
                <small class="info-text">
                  <PhInfo />
                  abook.link moved to a new forum and kept the old one as an archive. Accounts were
                  carried across, so these can stay empty unless the new forum has its own sign-in.
                </small>
                <FormRow label="NZBKing API keys" labelFor="abook-nzbking-key-0">
                  <div class="nzbking-keys">
                    <div
                      v-for="(key, index) in abookNzbKingApiKeys"
                      :key="index"
                      class="nzbking-key"
                    >
                      <input
                        :id="`abook-nzbking-key-${index}`"
                        v-model="key.value"
                        type="text"
                        autocomplete="off"
                        placeholder="Optional"
                      />
                      <button
                        type="button"
                        class="nzbking-key-remove"
                        title="Remove this key"
                        @click="removeNzbKingKey(index)"
                      >
                        <PhX :size="14" />
                      </button>
                    </div>
                    <button type="button" class="btn btn-secondary btn-sm" @click="addNzbKingKey">
                      <PhPlus :size="14" /> Add another key
                    </button>
                  </div>
                </FormRow>
                <small class="info-text">
                  <PhInfo />
                  Optional. Releases are looked up on NZBIndex and Binsearch first, which are free.
                  NZBKing is only asked when those have nothing. Each key allows about 100 lookups
                  and earns one back an hour, so several keys are several allowances rather than a
                  bigger one — a grab is charged to whichever key has most left.
                  <a href="https://nzbking.com/rss/" target="_blank" rel="noopener noreferrer"
                    >Request a key</a
                  >; NZBKing issues one per CAPTCHA you solve, so each one here is a solve.
                </small>
              </div>

              <div v-if="formData.implementation === 'MyAnonamouse'" class="form-section">
                <h4>MyAnonamouse Settings</h4>
                <FormRow label="MAM ID *" labelFor="mam-id">
                  <input
                    id="mam-id"
                    v-model="mamId"
                    type="text"
                    :required="formData.implementation === 'MyAnonamouse'"
                    placeholder="Your MyAnonamouse MAM ID"
                  />
                </FormRow>
                <small class="info-text">
                  <PhInfo />
                  MyAnonamouse requires your MAM ID for authentication. This is a unique identifier
                  for your account. These are stored securely and only used to search the indexer.
                </small>

                <div class="form-row mam-options">
                  <FormRow label="Filter">
                    <select v-model="mamFilter">
                      <option value="">Search everything</option>
                      <option value="Active">Active</option>
                      <option value="Freeleech">Freeleech</option>
                      <option value="FreeleechOrVip">Freeleech or VIP</option>
                      <option value="Vip">VIP only</option>
                      <option value="NotVip">Not VIP</option>
                    </select>
                  </FormRow>

                  <FormRow>
                    <Checkbox v-model="mamSearchInDescription">Search in description</Checkbox>
                  </FormRow>

                  <FormRow>
                    <Checkbox v-model="mamSearchInSeries">Search in series</Checkbox>
                  </FormRow>

                  <FormRow>
                    <Checkbox v-model="mamSearchInFilenames">Search in filenames</Checkbox>
                  </FormRow>

                  <FormRow label="Language (numeric id)">
                    <input type="text" v-model="mamLanguage" placeholder="e.g., 1" />
                  </FormRow>

                  <FormRow label="Freeleech wedge">
                    <select v-model="mamFreeleechWedge">
                      <option value="">Never</option>
                      <option value="Preferred">Preferred</option>
                      <option value="Required">Required</option>
                    </select>
                  </FormRow>

                  <FormRow>
                    <Checkbox v-model="mamEnrichResults"
                      >Enrich results (fetch item page for missing fields)</Checkbox
                    >
                  </FormRow>

                  <FormRow label="Enrich top results">
                    <input type="number" v-model.number="mamEnrichTopResults" min="1" max="20" />
                  </FormRow>
                </div>
              </div>

              <!-- Internet Archive Collection Selection -->
              <div v-if="formData.implementation === 'InternetArchive'" class="form-section">
                <h4>Collection</h4>
                <div class="form-group">
                  <label for="ia-collection">Collection *</label>
                  <select
                    id="ia-collection"
                    v-model="iaCollection"
                    :required="formData.implementation === 'InternetArchive'"
                  >
                    <option value="librivoxaudio">Librivox (Free Audiobooks)</option>
                    <option value="audio_bookspoetry">Audio Books & Poetry</option>
                  </select>
                </div>
                <small class="info-text">
                  <PhInfo />
                  Choose which Internet Archive collection to search. Librivox contains public
                  domain audiobooks read by volunteers.
                </small>
              </div>

              <!-- API Key for other implementations -->
              <FormRow
                v-if="
                  formData.implementation !== 'MyAnonamouse' &&
                  formData.implementation !== 'InternetArchive'
                "
                label="API Key"
                labelFor="apiKey"
              >
                <PasswordInput
                  id="apiKey"
                  v-model="formData.apiKey"
                  autocomplete="off"
                  placeholder="Your API key"
                  class="admin-input"
                />
              </FormRow>

              <FormRow
                v-if="formData.implementation !== 'InternetArchive'"
                label="Categories"
                labelFor="categories"
                help="Leave empty to search all categories"
              >
                <input
                  id="categories"
                  v-model="formData.categories"
                  type="text"
                  placeholder="Comma-separated category IDs (e.g., 3030,3040)"
                />
              </FormRow>
            </FormSection>

            <!-- Features -->
            <FormSection title="Features" :icon="PhGear">
              <CheckboxCard
                v-if="formData.implementation !== 'InternetArchive'"
                v-model="formData.enableRss"
                title="Enable RSS"
                description="Use RSS feeds to monitor for new releases"
              />

              <CheckboxCard
                v-model="formData.enableAutomaticSearch"
                title="Enable Automatic Search"
                description="Use this indexer for automatic searches"
              />

              <CheckboxCard
                v-model="formData.enableInteractiveSearch"
                title="Enable Interactive Search"
                description="Use this indexer for manual searches"
              />
            </FormSection>

            <!-- Advanced Settings -->
            <FormSection title="Advanced Settings" :icon="PhGear">
              <div class="form-row">
                <FormRow
                  label="Priority"
                  labelFor="priority"
                  help="Higher priority indexers are searched first (1-100)"
                >
                  <input
                    id="priority"
                    v-model.number="formData.priority"
                    type="number"
                    min="1"
                    max="100"
                  />
                </FormRow>

                <FormRow
                  v-if="formData.implementation !== 'InternetArchive'"
                  label="Minimum Age (minutes)"
                  labelFor="minimumAge"
                  help="Wait time before grabbing new releases (0 = disabled)"
                >
                  <input
                    id="minimumAge"
                    v-model.number="formData.minimumAge"
                    type="number"
                    min="0"
                  />
                </FormRow>
              </div>

              <div class="form-row" v-if="formData.implementation === 'Newznab'">
                <FormRow
                  label="Retention (days)"
                  labelFor="retention"
                  help="Usenet retention in days (0 = unlimited)"
                >
                  <input id="retention" v-model.number="formData.retention" type="number" min="0" />
                </FormRow>
              </div>

              <FormRow
                label="Maximum Size (MB)"
                labelFor="maximumSize"
                help="Maximum allowed size in megabytes (0 = unlimited)"
              >
                <input
                  id="maximumSize"
                  v-model.number="formData.maximumSize"
                  type="number"
                  min="0"
                />
              </FormRow>
            </FormSection>
          </template>
        </ModalBody>
      </ModalForm>
    </template>

    <template #footer>
      <ModalFooter
        :showCancel="true"
        :showTest="!isOwnIndex"
        :showSave="!isOwnIndex"
        :cancelLabel="isOwnIndex ? 'Close' : 'Cancel'"
        :testing="testing"
        :saving="saving"
        @cancel="closeModal"
        @test="testConnection"
        @save="handleSubmit"
      />
    </template>
  </Modal>
</template>

<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { Modal, ModalHeader, ModalFooter, ModalBody, ModalForm } from '@/components/feedback'
import PasswordInput from '@/components/form/PasswordInput.vue'
import Checkbox from '@/components/form/Checkbox.vue'
import FormRow from '@/components/settings/FormRow.vue'
import CheckboxCard from '@/components/settings/CheckboxCard.vue'
import FormSection from '@/components/settings/FormSection.vue'
import OwnIndexPanel from '@/components/domain/audiobook/OwnIndexPanel.vue'
import { PhGlobe, PhGear, PhToggleRight, PhInfo, PhPlus, PhX } from '@phosphor-icons/vue'
import type { Indexer } from '@/types'
import {
  createIndexer,
  updateIndexer,
  testIndexerDraft as apiTestIndexerDraft,
} from '@/services/api'
import { useToast } from '@/services/toastService'

interface Props {
  visible: boolean
  editingIndexer: Indexer | null
  /** Open on the own index, which is edited here but is not one of the listed indexers. */
  editingOwnIndex?: boolean
}

interface Emits {
  (e: 'close'): void
  (e: 'saved'): void
}

const props = defineProps<Props>()
const emit = defineEmits<Emits>()
const toast = useToast()

const saving = ref(false)
const testing = ref(false)

// MyAnonamouse authentication field
const mamId = ref('')
// MyAnonamouse options
const mamFilter = ref('')
const mamSearchInDescription = ref(false)
const mamSearchInSeries = ref(true)
const mamSearchInFilenames = ref(true)
const mamLanguage = ref('')
const mamFreeleechWedge = ref('')
const mamEnrichResults = ref(false)
const mamEnrichTopResults = ref(3)

// Internet Archive collection field
const iaCollection = ref('librivoxaudio')

// abook.link credentials. The password is write-only: the API redacts it, so an
// untouched field must not overwrite what is stored.
const abookUsername = ref('')
const abookPassword = ref('')
// The new forum's own sign-in, used only where it differs from the old forum's.
const abookNewUsername = ref('')
const abookNewPassword = ref('')

// Wrapped in objects rather than held as bare strings so each row keeps its identity
// while the list is edited; v-model on an index would rebind the input under it when a
// row above is removed.
const abookNzbKingApiKeys = ref<{ value: string }[]>([{ value: '' }])

const addNzbKingKey = () => {
  abookNzbKingApiKeys.value.push({ value: '' })
}

const removeNzbKingKey = (index: number) => {
  abookNzbKingApiKeys.value.splice(index, 1)
  // One empty row always remains: with none there is nowhere to type, and an empty row
  // saves as no key at all.
  if (abookNzbKingApiKeys.value.length === 0) {
    abookNzbKingApiKeys.value.push({ value: '' })
  }
}

const defaultFormData = {
  name: '',
  type: 'Torrent',
  implementation: 'Torznab',
  url: '',
  apiKey: '',
  categories: '',
  enableRss: true,
  enableAutomaticSearch: true,
  enableInteractiveSearch: true,
  enableAnimeStandardSearch: false,
  isEnabled: true,
  priority: 25,
  minimumAge: 0,
  retention: 0,
  maximumSize: 0,
  additionalSettings: '',
}

const formData = ref({ ...defaultFormData })

/** The one type that is not a listed service: an index this app reads for itself. */
const OWN_INDEX = 'OwnIndex'

const indexerTypes = [
  { value: 'Newznab', label: 'Newznab', hint: 'A Usenet indexer with a Newznab API' },
  { value: 'Torznab', label: 'Torznab', hint: 'A torrent indexer, or Prowlarr or Jackett' },
  { value: 'MyAnonamouse', label: 'MyAnonamouse', hint: 'The private tracker, with your session' },
  {
    value: 'InternetArchive',
    label: 'Internet Archive',
    hint: 'Public recordings, downloaded directly',
  },
  { value: 'AbookLink', label: 'abook.link', hint: 'The forum, with your account' },
  {
    value: OWN_INDEX,
    label: 'Own index',
    hint: 'The audiobook newsgroup, read from your own Usenet provider',
  },
  { value: 'Custom', label: 'Custom', hint: 'Anything else' },
]

const selectedType = ref<string>(defaultFormData.implementation)
const isOwnIndex = computed(() => selectedType.value === OWN_INDEX)

// A listed indexer cannot turn into the own index or the other way about: they are kept
// in different places, and changing the type would have to move one into the other.
const typeOptions = computed(() => {
  if (props.editingOwnIndex) return indexerTypes.filter((option) => option.value === OWN_INDEX)
  if (props.editingIndexer) return indexerTypes.filter((option) => option.value !== OWN_INDEX)
  return indexerTypes
})

function chooseType(value: string) {
  selectedType.value = value
  if (value !== OWN_INDEX) formData.value.implementation = value
}

watch(
  () => [props.visible, props.editingOwnIndex, props.editingIndexer] as const,
  ([visible, ownIndex, indexer]) => {
    if (!visible) return
    selectedType.value = ownIndex
      ? OWN_INDEX
      : (indexer?.implementation ?? formData.value.implementation)
  },
  { immediate: true },
)

type IndexerPayload = Omit<Indexer, 'id' | 'createdAt' | 'updatedAt'>

const buildIndexerPayload = (): IndexerPayload => {
  const payload = { ...formData.value } as IndexerPayload
  payload.additionalSettings = payload.additionalSettings || ''

  if (payload.implementation === 'MyAnonamouse') {
    const mamOpts: Record<string, unknown> = {
      searchInDescription: mamSearchInDescription.value,
      searchInSeries: mamSearchInSeries.value,
      searchInFilenames: mamSearchInFilenames.value,
      language: mamLanguage.value || undefined,
      filter: mamFilter.value || undefined,
      freeleechWedge: mamFreeleechWedge.value || undefined,
      enrichResults: mamEnrichResults.value,
      enrichTopResults: mamEnrichTopResults.value,
    }
    payload.additionalSettings = JSON.stringify({ mam_id: mamId.value, mam_options: mamOpts })
    payload.apiKey = ''
  } else if (payload.implementation === 'AbookLink') {
    // Secrets are sent back as-is, including the redacted placeholder, because the
    // server restores the stored value from it. Omitting a field would delete it.
    // Every property that should survive is sent: the merge keeps what arrives and drops
    // what does not, so omitting one deletes it. nzbking_api_key is deliberately omitted -
    // the server folds it into the array before merging, and sending it back would keep a
    // second copy of a key the list may no longer hold.
    payload.additionalSettings = JSON.stringify({
      abook_username: abookUsername.value,
      abook_password: abookPassword.value,
      abook_new_username: abookNewUsername.value,
      abook_new_password: abookNewPassword.value,
      nzbking_api_keys: abookNzbKingApiKeys.value
        .map((key) => key.value.trim())
        .filter((key) => key.length > 0),
    })
    payload.apiKey = ''
    payload.url = 'https://abook.link'
    payload.categories = ''
    // Interactive only by default: automatic search would poll every wanted book,
    // and each grab posts a public thanks on the configured forum account.
    payload.enableRss = false
    payload.enableAutomaticSearch = false
  } else if (payload.implementation === 'InternetArchive') {
    payload.additionalSettings = JSON.stringify({ collection: iaCollection.value })
    payload.apiKey = ''
    // Always set to archive.org since backend hardcodes this URL
    payload.url = 'https://archive.org'
    // Set sensible defaults for hidden fields
    payload.categories = ''
    payload.enableRss = false
    payload.minimumAge = 0
  }

  return payload
}

// Watch for editing indexer changes
watch(
  () => props.editingIndexer,
  (newIndexer) => {
    if (newIndexer) {
      formData.value = {
        name: newIndexer.name,
        type: newIndexer.type,
        implementation: newIndexer.implementation,
        url: newIndexer.url,
        apiKey: newIndexer.apiKey || '',
        categories: newIndexer.categories || '',
        enableRss: newIndexer.enableRss,
        enableAutomaticSearch: newIndexer.enableAutomaticSearch,
        enableInteractiveSearch: newIndexer.enableInteractiveSearch,
        enableAnimeStandardSearch: newIndexer.enableAnimeStandardSearch,
        isEnabled: newIndexer.isEnabled,
        priority: newIndexer.priority,
        minimumAge: newIndexer.minimumAge,
        retention: newIndexer.retention,
        maximumSize: newIndexer.maximumSize,
        additionalSettings: newIndexer.additionalSettings || '',
      }

      // Parse MyAnonamouse credentials from additionalSettings
      if (newIndexer.implementation === 'MyAnonamouse' && newIndexer.additionalSettings) {
        try {
          const settings = JSON.parse(newIndexer.additionalSettings)
          mamId.value = settings.mam_id || ''
          // Parse options if present
          if (settings.mam_options) {
            mamSearchInDescription.value =
              settings.mam_options.searchInDescription ?? mamSearchInDescription.value
            mamSearchInSeries.value = settings.mam_options.searchInSeries ?? mamSearchInSeries.value
            mamSearchInFilenames.value =
              settings.mam_options.searchInFilenames ?? mamSearchInFilenames.value
            mamLanguage.value = settings.mam_options.language ?? mamLanguage.value
            mamFilter.value = settings.mam_options.filter ?? mamFilter.value
            mamFreeleechWedge.value = settings.mam_options.freeleechWedge ?? mamFreeleechWedge.value
            mamEnrichResults.value = settings.mam_options.enrichResults ?? mamEnrichResults.value
            mamEnrichTopResults.value =
              settings.mam_options.enrichTopResults ?? mamEnrichTopResults.value
          } else {
            // Also allow flat properties for backward compatibility
            mamSearchInDescription.value =
              settings.searchInDescription ?? mamSearchInDescription.value
            mamSearchInSeries.value = settings.searchInSeries ?? mamSearchInSeries.value
            mamSearchInFilenames.value = settings.searchInFilenames ?? mamSearchInFilenames.value
            mamLanguage.value = settings.language ?? mamLanguage.value
            mamFilter.value = settings.filter ?? mamFilter.value
            mamFreeleechWedge.value = settings.freeleechWedge ?? mamFreeleechWedge.value
            mamEnrichResults.value = settings.enrichResults ?? mamEnrichResults.value
            mamEnrichTopResults.value = settings.enrichTopResults ?? mamEnrichTopResults.value
          }
        } catch (e) {
          console.error('Failed to parse MyAnonamouse settings:', e)
          mamId.value = ''
        }
      }

      // Parse abook.link settings from additionalSettings
      if (newIndexer.implementation === 'AbookLink' && newIndexer.additionalSettings) {
        try {
          const settings = JSON.parse(newIndexer.additionalSettings)
          abookUsername.value = settings.abook_username || ''
          // Keep the redacted placeholder the API returns. The server restores the stored
          // value when it sees it, so an untouched field leaves the secret alone - whereas
          // blanking it saves an empty password over a working one.
          abookPassword.value = settings.abook_password || ''
          abookNewUsername.value = settings.abook_new_username || ''
          abookNewPassword.value = settings.abook_new_password || ''
          // Both shapes: an install that has not been saved since the pool landed holds
          // only the single property. Whatever arrives is kept verbatim, redaction
          // placeholders included - those are what the server resolves back to the
          // stored keys.
          const storedKeys: string[] = Array.isArray(settings.nzbking_api_keys)
            ? settings.nzbking_api_keys.filter(
                (key: unknown): key is string => typeof key === 'string',
              )
            : settings.nzbking_api_key
              ? [settings.nzbking_api_key]
              : []
          abookNzbKingApiKeys.value =
            storedKeys.length > 0 ? storedKeys.map((value) => ({ value })) : [{ value: '' }]
        } catch (e) {
          console.error('Failed to parse abook.link settings:', e)
          abookUsername.value = ''
          abookNewUsername.value = ''
        }
      }

      // Parse Internet Archive collection from additionalSettings
      if (newIndexer.implementation === 'InternetArchive' && newIndexer.additionalSettings) {
        try {
          const settings = JSON.parse(newIndexer.additionalSettings)
          iaCollection.value = settings.collection || 'librivoxaudio'
        } catch (e) {
          console.error('Failed to parse Internet Archive settings:', e)
          iaCollection.value = 'librivoxaudio'
        }
      }
    } else {
      formData.value = { ...defaultFormData }
      mamId.value = ''
      iaCollection.value = 'librivoxaudio'
      abookUsername.value = ''
      abookPassword.value = ''
      abookNewUsername.value = ''
      abookNewPassword.value = ''
      abookNzbKingApiKeys.value = [{ value: '' }]
    }
  },
  { immediate: true },
)

// Watch for implementation changes to auto-set type
watch(
  () => formData.value.implementation,
  (newImplementation) => {
    // Internet Archive is DDL only, set type to Usenet
    if (newImplementation === 'InternetArchive') {
      formData.value.type = 'Usenet'
    }
    // MyAnonamouse is torrent only
    else if (newImplementation === 'AbookLink') {
      formData.value.type = 'Usenet'
      formData.value.url = 'https://abook.link'
    } else if (newImplementation === 'MyAnonamouse') {
      formData.value.type = 'Torrent'
      // Set default URL for MyAnonamouse
      formData.value.url = 'https://www.myanonamouse.net'
    }
    // Torznab defaults to Torrent
    else if (newImplementation === 'Torznab') {
      formData.value.type = 'Torrent'
    }
    // Newznab defaults to Usenet
    else if (newImplementation === 'Newznab') {
      formData.value.type = 'Usenet'
    }
  },
)

const closeModal = () => {
  formData.value = { ...defaultFormData }
  emit('close')
}

const testConnection = async () => {
  if (isOwnIndex.value) return
  testing.value = true
  try {
    const payload = buildIndexerPayload()
    // If API key is empty and editing an existing indexer, include the ID so server merges the saved API key
    if (!payload.apiKey && props.editingIndexer?.id) {
      ;(payload as unknown as { id?: number }).id = props.editingIndexer.id
    }
    const result = await apiTestIndexerDraft(payload)
    if (result.success) {
      toast.success('Test successful', result.message || '')
    } else {
      toast.error('Test failed', result.error || result.message || '')
    }
  } catch (error: unknown) {
    console.error('Failed to test indexer:', error)

    // Try to parse error response body for detailed message
    let errorMessage = 'Failed to test indexer connection'
    const err = error as { body?: unknown; message?: string }
    if (err?.body) {
      try {
        const errorData =
          typeof err.body === 'string'
            ? JSON.parse(err.body)
            : (err.body as Record<string, unknown>)
        errorMessage =
          (errorData as { message?: string; error?: string }).message ||
          (errorData as { message?: string; error?: string }).error ||
          errorMessage
      } catch {
        // If body isn't JSON, use it as-is if it's a string
        if (typeof err.body === 'string' && err.body.length > 0) {
          errorMessage = err.body
        }
      }
    } else if (err?.message) {
      errorMessage = err.message
    }

    toast.error('Test failed', errorMessage)
  } finally {
    testing.value = false
  }
}

const handleSubmit = async () => {
  // Enter in one of the own index's fields submits this form too, and there is no
  // listed indexer to save: its own buttons have already done what they do.
  if (isOwnIndex.value) return
  saving.value = true
  try {
    const submitData = buildIndexerPayload()

    if (props.editingIndexer) {
      // Update existing indexer
      await updateIndexer(props.editingIndexer.id, submitData)
      toast.success('Indexer saved', 'Indexer updated successfully')
    } else {
      // Create new indexer
      await createIndexer(submitData)
      toast.success('Indexer saved', 'Indexer created successfully')
    }

    emit('saved')
    closeModal()
  } catch (error) {
    console.error('Failed to save indexer:', error)
    toast.error('Save failed', 'Failed to save indexer')
  } finally {
    saving.value = false
  }
}
</script>

<style scoped>
.indexer-types {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(11rem, 1fr));
  gap: 0.5rem;
}

.indexer-type-option {
  display: flex;
  flex-direction: column;
  align-items: flex-start;
  gap: 0.2rem;
  text-align: left;
  padding: 0.6rem 0.75rem;
  background: #1f1f1f;
  border: 1px solid #444;
  border-radius: 6px;
  color: inherit;
  font: inherit;
  cursor: pointer;
}

.indexer-type-option small {
  color: #999;
  font-size: 0.75rem;
  line-height: 1.3;
}

.indexer-type-option:hover {
  border-color: #666;
}

.indexer-type-option.selected {
  border-color: #2196f3;
  background: rgba(33, 150, 243, 0.12);
}

.modal-overlay {
  position: fixed;
  top: 0;
  left: 0;
  right: 0;
  bottom: 0;
  background-color: rgba(0, 0, 0, 0.8);
  display: flex;
  align-items: center;
  justify-content: center;
  z-index: 1000;
  overflow-y: auto;
  padding: 2rem;
}

.modal-content {
  background: #2a2a2a;
  border: 1px solid #444;
  border-radius: 6px;
  max-width: 700px;
  width: 100%;
  max-height: 90vh;
  display: flex;
  flex-direction: column;
  box-shadow: 0 10px 40px rgba(0, 0, 0, 0.5);
}

.modal-header {
  display: flex;
  justify-content: space-between;
  align-items: center;
  padding: 1.5rem 2rem;
  border-bottom: 1px solid #444;
}

.modal-header h2 {
  margin: 0;
  color: #fff;
  font-size: 1.5rem;
}

.modal-body {
  padding: 2rem;
  overflow-y: auto;
  flex: 1;
}

.form-group {
  margin-bottom: 1.5rem;
  flex: 1;
}

.form-group:last-child {
  margin-bottom: 0;
}

.form-group label {
  display: block;
  margin-bottom: 0.5rem;
  color: #fff;
  font-weight: 500;
  font-size: 0.95rem;
}

.form-group input,
.form-group select {
  width: 100%;
  padding: 0.75rem;
  background-color: #1a1a1a;
  border: 1px solid #444;
  border-radius: 6px;
  color: #fff;
  font-size: 0.95rem;
  transition: all 0.2s;
}

.form-group input:focus,
.form-group select:focus {
  outline: none;
  border-color: var(--brand-focus);
  box-shadow: 0 0 0 3px rgba(var(--brand-rgb), 0.1);
}

.form-group small {
  display: block;
  margin-top: 0.5rem;
  color: #999;
  font-size: 0.85rem;
}

.form-row {
  display: flex;
  gap: 1rem;
}

/* Settings indexer-specific overrides */
.checkbox-group {
  display: flex;
  flex-direction: column;
  gap: 0.75rem;
}
.checkbox-group label:hover {
  border-color: var(--brand-500);
  background-color: #222;
}
.checkbox-group label span {
  flex: 1;
}

.checkbox-group label strong {
  color: #fff;
  font-size: 0.95rem;
}

.checkbox-group label small {
  color: #999;
  font-size: 0.85rem;
  font-weight: normal;
}

/* modal-footer styles are centralized in src/assets/modals.css */

.nzbking-keys {
  display: flex;
  flex-direction: column;
  gap: 0.5rem;
  align-items: flex-start;
}

.nzbking-key {
  display: flex;
  align-items: center;
  gap: 0.5rem;
  width: 100%;
}

.nzbking-key input {
  flex: 1;
}

.nzbking-key-remove {
  background: none;
  border: 1px solid #444;
  border-radius: 4px;
  color: #adb5bd;
  cursor: pointer;
  display: flex;
  align-items: center;
  padding: 0.35rem;
}

.nzbking-key-remove:hover {
  color: #ff6b6b;
  border-color: #ff6b6b;
}

/* Button visuals are centralized in `src/assets/buttons.css`; modal-specific color variants remain in `src/assets/modals.css`.
   Use `.btn`, `.btn-primary`, `.btn-info`, etc., instead of duplicating styles locally. */

.btn-primary:hover:not(:disabled) {
  background-color: var(--brand-700);
  transform: translateY(-1px);
}

.ph-spin {
  animation: spin 1s linear infinite;
}

/* @keyframes spin is centralized in src/assets/main.css */

@media (max-width: 768px) {
  .modal-overlay {
    padding: 1rem;
  }

  .form-row {
    flex-direction: column;
  }

  /* modal footer responsive behavior and button layout handled by src/assets/modals.css */
}
</style>
