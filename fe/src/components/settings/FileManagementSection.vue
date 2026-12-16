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
    <h3><PhFolder /> {{ heading }}</h3>
    <div class="form-body">
      <FormRow
        v-if="showNaming"
        label="Folder Naming Pattern"
        help="Pattern for organizing audiobook folders"
      >
        <div class="input-group">
          <input
            v-model="folderPattern"
            type="text"
            placeholder="{Author}/{Series}/{Title}"
            @change="
              (e) => updateField('folderNamingPattern', (e.target as HTMLInputElement).value)
            "
          />
          <button class="help-button" @click="openModal('folder')" title="View pattern help">
            <PhQuestion :size="18" />
          </button>
        </div>
        <div class="pattern-preview" v-if="folderPattern">
          <span class="preview-label">Preview:</span>
          <code>{{ applyPattern(folderPattern) }}</code>
        </div>
      </FormRow>

      <FormRow
        v-if="showNaming"
        label="Single File Naming Pattern"
        help="Pattern for naming audiobooks as single files"
      >
        <div class="input-group">
          <input
            v-model="filePatternSingleFile"
            type="text"
            placeholder="{Title}"
            @change="(e) => updateField('fileNamingPattern', (e.target as HTMLInputElement).value)"
          />
          <button class="help-button" @click="openModal('file')" title="View pattern help">
            <PhQuestion :size="18" />
          </button>
        </div>
        <div class="pattern-preview" v-if="filePatternSingleFile">
          <span class="preview-label">Preview:</span>
          <code>{{ applyPattern(filePatternSingleFile, 'file') }}.ext</code>
        </div>
      </FormRow>

      <FormRow
        v-if="showNaming"
        label="Multi-File Naming Pattern"
        help="Pattern for naming audiobooks split across multiple files"
      >
        <div class="input-group">
          <input
            v-model="filePatternMultiFile"
            type="text"
            placeholder="{Title}-{DiskNumber:00}"
            @change="
              (e) => updateField('multiFileNamingPattern', (e.target as HTMLInputElement).value)
            "
          />
          <button class="help-button" @click="openModal('file')" title="View pattern help">
            <PhQuestion :size="18" />
          </button>
        </div>
        <div class="pattern-preview" v-if="filePatternMultiFile">
          <span class="preview-label">Preview:</span>
          <code>{{ applyPattern(filePatternMultiFile, 'file', true) }}</code>
        </div>
      </FormRow>

      <FormRow
        v-if="showNaming"
        label="Series Words to Drop"
        help="Words removed from the end of a series name wherever it is written into a folder, file or tag. Audible calls most series 'X Series' or 'X Trilogy'; a library rarely wants a folder that says so. The stored series name is never changed. Comma-separated; leave empty to keep names as they are."
      >
        <div class="input-group">
          <input
            v-model="seriesDropWords"
            type="text"
            placeholder="Series, Trilogy, Saga, Cycle, Sequence"
            @change="updateSeriesDropWords"
          />
        </div>
        <div class="pattern-preview series-preview">
          <span class="preview-label">Preview:</span>
          <code
            v-for="sample in ['Space Odyssey Series', 'Sprawl Trilogy Series', 'Wizarding World']"
            :key="sample"
            >{{ sample }} → {{ renderSeriesPreview(sample) }}</code
          >
        </div>
      </FormRow>

      <FormRow
        v-if="showNaming"
        label="Series Names Kept Whole"
        help="Series written exactly as stored, even when they end in a word above. For a name that, shortened, would read as another series: 'The Dune Sequence' is the whole Dune universe, and as 'Dune' it is indistinguishable from the six novels it contains. Comma-separated."
      >
        <div class="input-group">
          <input
            v-model="seriesKeptWhole"
            type="text"
            placeholder="The Dune Sequence"
            @change="updateSeriesKeptWhole"
          />
        </div>
      </FormRow>

      <FormRow
        v-if="showNaming"
        label="Series Author"
        help="File every book of a series under the author of its first book — the earliest published one in your library — so a series that changed hands stays in one folder and on one author page, and the next book is where a reader looks for it. {Author} follows this; the book's own credit still goes wherever {Authors} is written. Off, {Author} is each book's own first author."
      >
        <label class="tags-toggle">
          <input
            type="checkbox"
            :checked="settings.fileSeriesUnderFirstAuthor ?? true"
            @change="
              (e) =>
                updateField('fileSeriesUnderFirstAuthor', (e.target as HTMLInputElement).checked)
            "
          />
          <span>File a series under its first book's author</span>
        </label>
        <div class="alias-list">
          <div v-for="(item, index) in seriesAuthorOverrides" :key="index" class="alias-row">
            <input
              v-model="item.series"
              type="text"
              placeholder="Series (e.g. Jack Daniels)"
              @change="commitSeriesAuthorOverrides"
            />
            <span class="alias-arrow">→</span>
            <input
              v-model="item.author"
              type="text"
              placeholder="Author to file under, or blank for each book's own author"
              @change="commitSeriesAuthorOverrides"
            />
            <button
              type="button"
              class="alias-remove"
              title="Remove this override"
              @click="removeSeriesAuthorOverride(index)"
            >
              <PhX :size="14" />
            </button>
          </div>
          <div class="alias-actions">
            <button type="button" class="btn btn-secondary btn-sm" @click="addSeriesAuthorOverride">
              <PhPlus :size="14" /> Add series override
            </button>
            <span class="alias-note"
              >For a series the rule gets wrong: a first book credited to a co-writer, or an
              anthology, where a blank author files each book under its own.</span
            >
          </div>
        </div>
      </FormRow>

      <FormRow
        v-if="showNaming"
        label="Narrators in Names"
        help="How many narrators a folder, file or tag names before the list is cut and ends in 'et al.'. 0 names every narrator. A full-cast production can credit fifteen readers, and a name that long cannot exist on disk — whatever this says, a name is always cut to what the filesystem allows."
      >
        <div class="input-group">
          <input
            type="number"
            min="0"
            max="50"
            :value="settings.maxNarratorsInNames ?? 0"
            @change="
              (e) =>
                updateField(
                  'maxNarratorsInNames',
                  Math.max(0, Number((e.target as HTMLInputElement).value) || 0),
                )
            "
          />
        </div>
        <div class="pattern-preview series-preview">
          <span class="preview-label">Preview:</span>
          <code>{{
            renderNarratorPreview(
              'Hugh Laurie, Matthew Macfadyen, Riz Ahmed, Michelle Gomez, Cush Jumbo',
            )
          }}</code>
        </div>
      </FormRow>

      <!-- Path length warning -->
      <div v-if="pathLengthWarning" class="path-length-warning">
        <PhWarning :size="18" />
        <div class="warning-content">
          <strong>Path may exceed Windows limit (260 characters)</strong>
          <p>{{ pathLengthWarning }}</p>
        </div>
      </div>
      <div v-else-if="estimatedPathLength > 0" class="path-length-ok">
        <span>Estimated sample path length: {{ estimatedPathLength }} / 259 characters</span>
      </div>

      <FormRow
        v-if="showNaming"
        label="Completed File Action"
        help="Choose whether completed downloads should be moved into the library output path or copied and left in the client's folder."
      >
        <select
          :value="settings.completedFileAction"
          @change="(e) => updateField('completedFileAction', (e.target as HTMLSelectElement).value)"
        >
          <option value="move">Move</option>
          <option value="copy">Copy</option>
          <option value="hardlink/copy">Hardlink/Copy</option>
        </select>
      </FormRow>

      <FormRow
        label="Check Downloads Are the Whole Book"
        help="Before any file is moved, read the audio and compare it with the book's runtime. A download with unreadable files, with parts missing, or holding far more audio than the book runs is refused and left in the download directory, where Found on Disk can sort it into the books it really holds."
      >
        <label class="completeness-toggle">
          <input
            type="checkbox"
            :checked="settings.gateImportOnCompleteness !== false"
            @change="
              (e) =>
                updateField('gateImportOnCompleteness', (e.target as HTMLInputElement).checked)
            "
          />
          <span>Refuse an import that is not the whole book</span>
        </label>
        <p class="completeness-note">
          Turning this off imports whatever the download holds, which is how a release
          containing a whole series ends up as one book.
        </p>
      </FormRow>

      <FormRow
        v-if="showConversion"
        label="Convert MP3 Audiobooks to M4B"
        help="Fold a book that arrived in pieces — MP3, MP4, M4A, FLAC — into a single M4B with one chapter per file. Conversion runs as a background job, and the originals are left alone until the result is verified."
      >
        <label class="conversion-toggle">
          <input
            type="checkbox"
            :checked="settings.convertMp3ToM4b === true"
            @change="(e) => updateField('convertMp3ToM4b', (e.target as HTMLInputElement).checked)"
          />
          <span>Convert automatically on import</span>
        </label>
        <p class="conversion-note">
          You can always convert a single book from its page, whether or not this is on.
        </p>
      </FormRow>

      <FormRow
        v-if="showConversion"
        label="After Conversion"
        help="What happens to the source MP3s once the M4B has been read back and its chapters verified. Nothing here runs if the conversion fails. Delete still archives the MP3s of a book that runs well past its listed runtime, because it may be several books in one."
      >
        <select
          :value="settings.conversionSourceDisposition ?? 'Archive'"
          @change="
            (e) => updateField('conversionSourceDisposition', (e.target as HTMLSelectElement).value)
          "
        >
          <option value="Archive">Move the MP3s to the archive path</option>
          <option value="Keep">Leave the MP3s on disk</option>
          <option value="Delete">Delete the MP3s</option>
        </select>
      </FormRow>

      <FormRow
        v-if="showConversion && (settings.conversionSourceDisposition ?? 'Archive') !== 'Keep'"
        label="Conversion Archive Path"
        help="Where source MP3s are moved after a verified conversion. Each book gets its own folder. Leave this empty and the MP3s stay where they are."
      >
        <div class="path-input-row">
          <input
            id="conversion-archive-path"
            v-model="conversionArchivePath"
            type="text"
            class="form-input"
            placeholder="Select or enter a path..."
            @change="updateField('conversionArchivePath', conversionArchivePath)"
          />
          <button
            type="button"
            class="icon-btn btn-secondary btn-inline-browse"
            @click="showArchiveBrowser = true"
            title="Browse for folder"
            aria-label="Browse for folder"
          >
            <PhFolder :size="16" />
          </button>
        </div>

        <FolderBrowserModal
          v-model:visible="showArchiveBrowser"
          v-model:modelValue="conversionArchivePath"
          :show-input="false"
          @update:modelValue="(value: string) => updateField('conversionArchivePath', value)"
        />
      </FormRow>

      <FormRow
        v-if="showNaming"
        label="Import Blacklist Extensions"
        help="Extensions to skip during library import and completed-download import. Separate values with commas or new lines, for example: .nfo, .sfv, .jpg"
      >
        <textarea
          class="blacklist-textarea"
          :value="formatExtensionList(settings.importBlacklistExtensions)"
          placeholder=".nfo&#10;.sfv&#10;.jpg"
          rows="4"
          @change="
            (e) =>
              updateField(
                'importBlacklistExtensions',
                parseExtensionList((e.target as HTMLTextAreaElement).value),
              )
          "
        />
      </FormRow>
    </div>

    <!-- Pattern Help Modal -->
    <div v-if="showModal" class="modal-overlay" @click.self="closeModal">
      <div class="modal-content">
        <div class="modal-header">
          <h2>{{ modalTitle }}</h2>
          <button class="close-btn" @click="closeModal">
            <PhX :size="24" />
          </button>
        </div>
        <div class="modal-body">
          <div v-if="activePatternType === 'folder'" class="pattern-help">
            <p><strong>Available Variables:</strong></p>
            <ul>
              <li><code>{Author}</code> - Primary (first) author</li>
              <li><code>{Authors}</code> - Every credited author</li>
              <li><code>{Narrator}</code> - Narrator name(s)</li>
              <li><code>{Series}</code> - Series name</li>
              <li><code>{Title}</code> - Book title</li>
              <li><code>{Subtitle}</code> - Book subtitle</li>
              <li><code>{Edition}</code> - User-defined edition label</li>
              <li><code>{Publisher}</code> - Publisher name</li>
              <li><code>{Language}</code> - Metadata language</li>
              <li><code>{Asin}</code> - Audible ASIN</li>
              <li>
                <code>{SeriesNumber}</code> or <code>{SeriesNumber:00}</code> - Position in series
                (00 = zero-padded; decimal positions like 4.5 are not padded)
              </li>
              <li><code>{Year}</code> - Publication year</li>
            </ul>
            <p class="example"><strong>Example:</strong> <code>{Author}/{Series}/{Title}</code></p>
            <p class="result">
              <strong>Result:</strong> <code>Stephen King/The Dark Tower/The Gunslinger</code>
            </p>
          </div>
          <div v-else-if="activePatternType === 'file'" class="pattern-help">
            <p><strong>Available Variables:</strong></p>
            <ul>
              <li><code>{Author}</code> - Primary (first) author</li>
              <li><code>{Authors}</code> - Every credited author</li>
              <li><code>{Narrator}</code> - Narrator name(s)</li>
              <li><code>{Series}</code> - Series name</li>
              <li><code>{Title}</code> - Book title</li>
              <li><code>{Subtitle}</code> - Book subtitle</li>
              <li><code>{Edition}</code> - User-defined edition label</li>
              <li><code>{Publisher}</code> - Publisher name</li>
              <li><code>{Language}</code> - Metadata language</li>
              <li><code>{Asin}</code> - Audible ASIN</li>
              <li>
                <code>{SeriesNumber}</code> or <code>{SeriesNumber:00}</code> - Position in series
                (00 = zero-padded; decimal positions like 4.5 are not padded)
              </li>
              <li>
                <code>{DiskNumber}</code> or <code>{DiskNumber:00}</code> - Disk/part number (00 =
                zero-padded)
              </li>
              <li>
                <code>{ChapterNumber}</code> or <code>{ChapterNumber:00}</code> - Chapter number (00
                = zero-padded)
              </li>
              <li><code>{Year}</code> - Publication year</li>
              <li><code>{Quality}</code> - Audio quality (bitrate or format)</li>
            </ul>
            <p class="example">
              <strong>Example:</strong> <code>{Title} - {Edition} ({Language}) [{Asin}]</code>
            </p>
            <p class="result">
              <strong>Result:</strong>
              <code>The Gunslinger - Revised Edition (English) [B000FC1R84].m4b</code>
            </p>
          </div>
        </div>
      </div>
    </div>
  </div>
</template>

<script setup lang="ts">
import type { ApplicationSettings } from '@/types'
import { ref, computed, watch } from 'vue'
import { PhFolder, PhQuestion, PhX, PhWarning, PhPlus } from '@phosphor-icons/vue'
import FormRow from '@/components/settings/FormRow.vue'
import FolderBrowserModal from '@/components/feedback/FolderBrowserModal.vue'

const props = withDefaults(
  defineProps<{
    settings: Partial<ApplicationSettings>
    /** Which rows to show: naming and import, conversion, or everything. */
    part?: 'naming' | 'conversion' | 'all'
  }>(),
  { part: 'all' },
)
const showNaming = computed(() => props.part !== 'conversion')
const showConversion = computed(() => props.part !== 'naming')
const heading = computed(() =>
  props.part === 'naming'
    ? 'Naming & Import'
    : props.part === 'conversion'
      ? 'Conversion'
      : 'File Management',
)
const emit = defineEmits<{
  'update:settings': [value: Partial<ApplicationSettings>]
}>()

const showModal = ref(false)
const activePatternType = ref<'folder' | 'file'>('folder')
// The browser writes through v-model, and the section's other fields are one-way
// bound, so the path needs a local ref. Kept in step with the prop so a save
// elsewhere, or a discard, is reflected here.
const conversionArchivePath = ref(props.settings.conversionArchivePath ?? '')
const showArchiveBrowser = ref(false)

watch(
  () => props.settings.conversionArchivePath,
  (value) => {
    conversionArchivePath.value = value ?? ''
  },
)

const folderPattern = ref(props.settings.folderNamingPattern || '')
const filePatternSingleFile = ref(props.settings.fileNamingPattern || '')
const filePatternMultiFile = ref(props.settings.multiFileNamingPattern || '{Title}-{DiskNumber:00}')

// The drop-word list is stored as JSON but edited as a comma-separated line.
function parseDropWords(json: string | undefined): string[] {
  try {
    const parsed = JSON.parse(json || '[]')
    return Array.isArray(parsed) ? parsed.filter((w): w is string => typeof w === 'string') : []
  } catch {
    return []
  }
}
const seriesDropWords = ref(parseDropWords(props.settings.seriesNameDropWordsJson).join(', '))
watch(
  () => props.settings.seriesNameDropWordsJson,
  (value) => {
    seriesDropWords.value = parseDropWords(value).join(', ')
  },
)

const seriesKeptWhole = ref(parseDropWords(props.settings.seriesNamesKeptWholeJson).join(', '))
watch(
  () => props.settings.seriesNamesKeptWholeJson,
  (value) => {
    seriesKeptWhole.value = parseDropWords(value).join(', ')
  },
)

function updateSeriesKeptWhole() {
  const names = seriesKeptWhole.value
    .split(',')
    .map((n) => n.trim())
    .filter(Boolean)
  updateField('seriesNamesKeptWholeJson', JSON.stringify(names))
}

function updateSeriesDropWords() {
  const words = seriesDropWords.value
    .split(',')
    .map((w) => w.trim())
    .filter(Boolean)
  updateField('seriesNameDropWordsJson', JSON.stringify(words))
}

// Mirrors SeriesNameStyle.Render on the server: trailing drop words, repeatedly,
// case-insensitively, never leaving the name empty.
function renderSeriesPreview(name: string): string {
  const kept = seriesKeptWhole.value
    .split(',')
    .map((n) => n.trim().toLowerCase())
    .filter(Boolean)
  if (kept.includes(name.trim().toLowerCase())) return name.trim()
  const words = seriesDropWords.value
    .split(',')
    .map((w) => w.trim().toLowerCase())
    .filter(Boolean)
  let current = name.trim()
  for (;;) {
    const at = current.lastIndexOf(' ')
    if (at <= 0) break
    if (!words.includes(current.slice(at + 1).toLowerCase())) break
    current = current.slice(0, at).trimEnd()
  }
  return current || name
}

interface SeriesAuthorOverrideRow {
  series: string
  author: string
}

function parseSeriesAuthorOverrides(json: string | undefined): SeriesAuthorOverrideRow[] {
  if (!json) return []
  try {
    const parsed = JSON.parse(json)
    return Array.isArray(parsed)
      ? parsed
          .filter((entry) => entry && typeof entry.series === 'string')
          .map((entry) => ({ series: entry.series ?? '', author: entry.author ?? '' }))
      : []
  } catch {
    return []
  }
}

function serializeSeriesAuthorOverrides(rows: SeriesAuthorOverrideRow[]): string {
  return JSON.stringify(
    rows
      .map((row) => ({ series: row.series.trim(), author: row.author.trim() }))
      .filter((row) => row.series),
  )
}

const seriesAuthorOverrides = ref<SeriesAuthorOverrideRow[]>(
  parseSeriesAuthorOverrides(props.settings.seriesAuthorOverridesJson),
)
watch(
  () => props.settings.seriesAuthorOverridesJson,
  (value) => {
    if (value !== serializeSeriesAuthorOverrides(seriesAuthorOverrides.value)) {
      seriesAuthorOverrides.value = parseSeriesAuthorOverrides(value)
    }
  },
)

function commitSeriesAuthorOverrides() {
  updateField(
    'seriesAuthorOverridesJson',
    serializeSeriesAuthorOverrides(seriesAuthorOverrides.value),
  )
}

function addSeriesAuthorOverride() {
  seriesAuthorOverrides.value.push({ series: '', author: '' })
}

function removeSeriesAuthorOverride(index: number) {
  seriesAuthorOverrides.value.splice(index, 1)
  commitSeriesAuthorOverrides()
}

// Mirrors NarratorNameStyle.Render on the server.
function renderNarratorPreview(names: string): string {
  const max = props.settings.maxNarratorsInNames ?? 0
  const list = names.split(',').map((n) => n.trim())
  if (max <= 0 || list.length <= max) return list.join(', ')
  return list.slice(0, max).join(', ') + ' et al.'
}

// Sample values for testing patterns
const sampleVariables = {
  Author: 'Stephen King',
  Narrator: 'George Guidall',
  Series: 'The Dark Tower',
  Title: 'The Gunslinger',
  Subtitle: 'The Dark Tower Begins',
  Edition: 'Revised Edition',
  Publisher: 'Penguin Audio',
  Language: 'English',
  Asin: 'B000FC1R84',
  SeriesNumber: '1',
  Year: '1982',
  DiskNumber: '3',
  ChapterNumber: '3',
  Quality: '128kbps',
}

const modalTitle = computed(() =>
  activePatternType.value === 'folder' ? 'Folder Naming Pattern Help' : 'File Naming Pattern Help',
)

function applyPattern(
  pattern: string,
  type: 'folder' | 'file' = 'folder',
  multiFile: boolean = false,
): string {
  if (!pattern) return ''

  let result = pattern

  // Replace all variables with sample values
  for (const [key, value] of Object.entries(sampleVariables)) {
    if (key === 'DiskNumber' || key === 'ChapterNumber' || key === 'SeriesNumber') {
      // Handle zero-padding for disk, chapter, and series numbers using the sample value
      const paddedRegex = new RegExp(`\\{${key}:00\\}`, 'g')
      const paddedSample = value.toString().padStart(2, '0')
      result = result.replace(paddedRegex, paddedSample)
      result = result.replace(new RegExp(`\\{${key}\\}`, 'g'), value)
    } else {
      const regex = new RegExp(`\\{${key}\\}`, 'g')
      result = result.replace(regex, value)
    }
  }

  // For multi-file preview, show how files would be named
  if (type === 'file' && multiFile) {
    // Check if pattern includes DiskNumber or ChapterNumber for uniqueness
    const hasDiskNumber = pattern.includes('{DiskNumber')
    const hasChapterNumber = pattern.includes('{ChapterNumber')

    if (!hasDiskNumber && !hasChapterNumber) {
      // Pattern doesn't differentiate files - show warning
      return `⚠️ ${result}.ext (all files would have the same name!)`
    }

    // Generate unique filenames by simulating different disk/chapter numbers
    let file1 = result
    let file2 = result
    const file3 = result

    // Replace DiskNumber variants
    if (hasDiskNumber) {
      const diskSample = sampleVariables.DiskNumber.toString().padStart(2, '0')
      const diskRegex = new RegExp(diskSample, 'g')
      file1 = file1.replace(diskRegex, '01')
      file2 = file2.replace(diskRegex, '02')
      // file3 already contains the sample value for the third file — no-op replacement removed
    }

    // Replace ChapterNumber variants
    if (hasChapterNumber) {
      const chapterSample = sampleVariables.ChapterNumber.toString().padStart(2, '0')
      const chapterRegex = new RegExp(chapterSample, 'g')
      file1 = file1.replace(chapterRegex, '01')
      file2 = file2.replace(chapterRegex, '02')
      // file3 already contains the sample value for the third file — no-op replacement removed
    }

    return `${file1}.ext, ${file2}.ext, ${file3}.ext...`
  }

  return result
}

function updateField(field: keyof ApplicationSettings, value: unknown) {
  const payload = { ...(props.settings || {}), [field]: value } as Partial<ApplicationSettings>
  emit('update:settings', payload)
}

function parseExtensionList(value: string): string[] {
  return value
    .split(/[\r\n,;]+/)
    .map((entry) => entry.trim())
    .filter(Boolean)
    .map((entry) => (entry.startsWith('.') ? entry : `.${entry}`))
}

function formatExtensionList(value: string[] | undefined): string {
  return Array.isArray(value) ? value.join('\n') : ''
}

// --- Path length estimation ---
const WINDOWS_MAX_PATH = 259

/** Build a sample full path from the current patterns and output path to estimate length. */
const estimatedPathLength = computed(() => {
  const outputPath = (props.settings.outputPath || 'D:\\Audiobooks').replace(/[\/\\]+$/, '')
  const folder = folderPattern.value ? applyPattern(folderPattern.value) : ''
  const file = filePatternSingleFile.value
    ? applyPattern(filePatternSingleFile.value, 'file') + '.m4b'
    : 'Unknown Title.m4b'

  const parts = [outputPath, folder, file].filter(Boolean)
  const fullPath = parts.join('\\')
  return fullPath.length
})

const pathLengthWarning = computed<string | null>(() => {
  const len = estimatedPathLength.value
  if (len <= WINDOWS_MAX_PATH) return null

  const excess = len - WINDOWS_MAX_PATH
  return (
    `With the sample values, the generated path is ${len} characters — ${excess} over the Windows MAX_PATH limit. ` +
    'Long author names, series, or titles will be automatically truncated by the server, but shorter patterns are recommended to avoid surprises.'
  )
})

function openModal(type: 'folder' | 'file') {
  activePatternType.value = type
  showModal.value = true
}

function closeModal() {
  showModal.value = false
}
</script>

<style scoped>
.alias-list {
  display: flex;
  flex-direction: column;
  gap: 0.5rem;
  margin-top: 0.75rem;
}

.alias-row {
  display: flex;
  align-items: center;
  gap: 0.5rem;
}

.alias-row input {
  flex: 1;
  min-width: 0;
  padding: 0.6rem 0.85rem;
  border: 1px solid #444;
  border-radius: 6px;
  background-color: #1a1a1a;
  color: #fff;
  font-size: 0.95rem;
}

.alias-arrow {
  color: var(--text-secondary, #adb5bd);
}

.alias-remove {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: 1.75rem;
  height: 1.75rem;
  border: 1px solid var(--border-color, #343a40);
  border-radius: 4px;
  background: transparent;
  color: var(--text-secondary, #adb5bd);
  cursor: pointer;
}

.alias-actions {
  display: flex;
  align-items: center;
  gap: 0.75rem;
  flex-wrap: wrap;
}

.alias-note {
  font-size: 0.8125rem;
  color: var(--text-secondary, #adb5bd);
}

.tags-toggle {
  display: flex;
  align-items: center;
  gap: 0.5rem;
  cursor: pointer;
}

.tags-toggle input {
  width: 1rem;
  height: 1rem;
}

.series-preview code {
  display: block;
}

h3 {
  margin: 0 0 1.5rem 0;
  padding: 0.5rem 0;
  font-size: 1.2rem;
  font-weight: 600;
  display: flex;
  align-items: center;
  gap: 0.625rem;
  color: #fff;
  letter-spacing: 0.01em;
}

h3 svg {
  color: var(--brand-500);
  filter: drop-shadow(0 0 8px rgba(33, 150, 243, 0.3));
}

.form-body {
  padding: 1.25rem;
  border-radius: 6px;
  border: 1px solid #333;
  box-shadow: 0 4px 14px rgba(0, 0, 0, 0.6);
  background-color: #232323;
}

.blacklist-textarea {
  width: 100%;
  min-height: 7rem;
  padding: 0.9rem 0.85rem;
  border: 1px solid #444;
  border-radius: 6px;
  background-color: #1a1a1a;
  color: #fff;
  font-size: 0.95rem;
  font-family: inherit;
  resize: vertical;
}

.blacklist-textarea:focus {
  outline: none;
  border-color: var(--brand-500);
  box-shadow: 0 0 0 3px rgba(77, 171, 247, 0.08);
}

.form-group {
  margin-bottom: 1.25rem;
}
.form-group:last-child {
  margin-bottom: 0;
}

.form-group label {
  margin-bottom: 0.5rem;
  font-weight: 500;
  color: #fff;
}

.input-group {
  display: flex;
  gap: 0.5rem;
  align-items: center;
}

.input-group input[type='text'],
.input-group input[type='number'] {
  flex: 1;
  padding: 0.9rem 0.85rem;
  border: 1px solid #444;
  border-radius: 6px;
  background-color: #1a1a1a;
  color: #fff;
  font-size: 0.95rem;
  transition: all 0.12s;
}

.input-group input[type='text']::placeholder {
  color: #6c757d;
}

.input-group input[type='text']:focus {
  outline: none;
  border-color: var(--brand-500);
  box-shadow: 0 0 0 3px rgba(77, 171, 247, 0.1);
}

.help-button {
  padding: 0.6rem 0.75rem;
  background-color: #1a1a1a;
  border: 1px solid #444;
  border-radius: 6px;
  color: #adb5bd;
  cursor: pointer;
  display: flex;
  align-items: center;
  justify-content: center;
  transition: all 0.2s;
  flex-shrink: 0;
}

.help-button:hover {
  border-color: #666;
  color: #e0e0e0;
  background-color: rgba(255, 255, 255, 0.05);
}

.help-button:focus {
  outline: none;
  border-color: var(--brand-500);
  box-shadow: 0 0 0 3px rgba(77, 171, 247, 0.1);
}

.form-group select {
  width: 100%;
  padding: 0.9rem 0.85rem;
  border: 1px solid #444;
  border-radius: 6px;
  background-color: #1a1a1a;
  color: #fff;
  font-size: 0.95rem;
  transition: all 0.12s;
}

.form-group select:focus {
  outline: none;
  border-color: var(--brand-500);
  box-shadow: 0 0 0 3px rgba(77, 171, 247, 0.1);
}

/* Modal Styles */
.modal-overlay {
  position: fixed;
  top: 0;
  left: 0;
  right: 0;
  bottom: 0;
  background-color: rgba(0, 0, 0, 0.7);
  display: flex;
  align-items: center;
  justify-content: center;
  z-index: 1000;
  padding: 1rem;
}

.modal-content {
  background-color: #2a2a2a;
  border-radius: 8px;
  max-width: 600px;
  width: 100%;
  max-height: 85vh;
  display: flex;
  flex-direction: column;
  box-shadow: 0 4px 20px rgba(0, 0, 0, 0.5);
}

.modal-header {
  display: flex;
  justify-content: space-between;
  align-items: center;
  padding: 1.5rem;
  border-bottom: 1px solid #444;
}

.modal-header h2 {
  margin: 0;
  color: #fff;
  font-size: 1.3rem;
}

.close-btn {
  background: none;
  border: none;
  color: #adb5bd;
  cursor: pointer;
  padding: 0.25rem;
  display: flex;
  align-items: center;
  justify-content: center;
  transition: color 0.2s;
}

.close-btn:hover {
  color: #fff;
}

.modal-body {
  padding: 1.5rem;
  overflow-y: auto;
  flex: 1;
}

.pattern-help ul {
  list-style: none;
  padding: 0;
  margin: 0.75rem 0;
}

.pattern-help li {
  padding: 0.5rem 0;
  color: #ddd;
  line-height: 1.6;
}

.pattern-help li code {
  background-color: #1a1a1a;
  padding: 0.2rem 0.4rem;
  border-radius: 3px;
  color: #4dd0e1;
  font-size: 0.9em;
}

.pattern-help p {
  margin: 1rem 0 0.5rem 0;
  color: #ddd;
  line-height: 1.6;
}

.pattern-help p code {
  background-color: #1a1a1a;
  padding: 0.2rem 0.4rem;
  border-radius: 3px;
  color: #4dd0e1;
}

.pattern-help .example {
  margin-top: 1.5rem;
  padding: 0.75rem;
  background-color: #1a1a1a;
  border-left: 3px solid var(--brand-500);
  border-radius: 4px;
}

.pattern-help .result {
  margin: 0.75rem 0 0 0;
  padding: 0;
  background-color: transparent;
  border-left: none;
  color: #90caf9;
}

.pattern-preview {
  margin-top: 0.75rem;
  padding: 0.75rem;
  background-color: #1a1a1a;
  border-left: 3px solid var(--brand-500);
  border-radius: 4px;
  font-size: 0.9rem;
  display: flex;
  align-items: center;
  gap: 0.75rem;
}

.pattern-preview .preview-label {
  color: #adb5bd;
  font-weight: 500;
  white-space: nowrap;
}

.pattern-preview code {
  color: #4dd0e1;
  font-family: 'Courier New', monospace;
  flex: 1;
  word-break: break-all;
}

/* Path length feedback */
.path-length-warning {
  display: flex;
  align-items: flex-start;
  gap: 0.625rem;
  margin-top: 1rem;
  padding: 0.875rem 1rem;
  background-color: rgba(255, 152, 0, 0.08);
  border: 1px solid rgba(255, 152, 0, 0.35);
  border-radius: 6px;
  color: #ffb74d;
  font-size: 0.875rem;
  line-height: 1.5;
}

.path-length-warning svg {
  flex-shrink: 0;
  margin-top: 0.125rem;
}

.path-length-warning .warning-content {
  flex: 1;
}

.path-length-warning .warning-content strong {
  display: block;
  margin-bottom: 0.25rem;
  color: #ffa726;
}

.path-length-warning .warning-content p {
  margin: 0;
  color: #ffcc80;
}

.path-length-ok {
  margin-top: 0.75rem;
  font-size: 0.8rem;
  color: #6c757d;
}

.conversion-toggle,
.completeness-toggle {
  display: flex;
  align-items: center;
  gap: 0.5rem;
  cursor: pointer;
}

.conversion-toggle input,
.completeness-toggle input {
  width: auto;
  margin: 0;
  cursor: pointer;
}

.conversion-note,
.completeness-note {
  margin: 0.5rem 0 0;
  font-size: 0.8rem;
  color: #6c757d;
}

.path-input-row {
  display: flex;
  gap: 0.5rem;
  align-items: center;
}

.path-input-row .form-input {
  flex: 1;
}
</style>
