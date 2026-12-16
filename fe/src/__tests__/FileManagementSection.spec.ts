/*
 * Listenarr - Audiobook Management System
 * Copyright (C) 2024-2026 Listenarr Contributors
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU Affero General Public License as published
 * by the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
 * GNU Affero General Public License for more details.
 *
 * You should have received a copy of the GNU Affero General Public License
 * along with this program. If not, see <https://www.gnu.org/licenses/>.
 */
import { describe, it, expect, vi, beforeEach } from 'vitest'
import { mount } from '@vue/test-utils'

describe('FileManagementSection', () => {
  beforeEach(() => {
    vi.restoreAllMocks()
  })

  it('emits update:settings on pattern and select changes', async () => {
    const { default: FileManagementSection } =
      await import('@/components/settings/FileManagementSection.vue')
    const wrapper = mount(FileManagementSection, {
      props: {
        settings: {
          folderNamingPattern: '{Author}/{Series}/{Title}',
          fileNamingPattern: '{Title}',
          completedFileAction: 'move',
          importBlacklistExtensions: ['.nfo'],
        },
      },
    })

    const folderInput = wrapper.find('input[placeholder="{Author}/{Series}/{Title}"]')
    await folderInput.setValue('{Author}/{Title}')
    let last =
      wrapper.emitted()['update:settings']![wrapper.emitted()['update:settings']!.length - 1][0]
    expect(last.folderNamingPattern).toBe('{Author}/{Title}')

    const fileInput = wrapper.find('input[placeholder="{Title}"]')
    await fileInput.setValue('{Title}-{DiskNumber}')
    last =
      wrapper.emitted()['update:settings']![wrapper.emitted()['update:settings']!.length - 1][0]
    expect(last.fileNamingPattern).toBe('{Title}-{DiskNumber}')

    const sel = wrapper.find('select')
    await sel.setValue('hardlink/copy')
    last =
      wrapper.emitted()['update:settings']![wrapper.emitted()['update:settings']!.length - 1][0]
    expect(last.completedFileAction).toBe('hardlink/copy')

    const textarea = wrapper.find('textarea')
    await textarea.setValue('.nfo\njpg')
    await textarea.trigger('change')
    last =
      wrapper.emitted()['update:settings']![wrapper.emitted()['update:settings']!.length - 1][0]
    expect(last.importBlacklistExtensions).toEqual(['.nfo', '.jpg'])
  })

  it('saves series names kept whole as a JSON list', async () => {
    const { default: FileManagementSection } =
      await import('@/components/settings/FileManagementSection.vue')
    const wrapper = mount(FileManagementSection, {
      props: { settings: { seriesNamesKeptWholeJson: '[]' } },
    })

    const input = wrapper.find('input[placeholder="The Dune Sequence"]')
    await input.setValue(' The Dune Sequence ,, Foo Cycle ')
    await input.trigger('change')
    const emitted = wrapper.emitted()['update:settings']!
    const last = emitted[emitted.length - 1]![0] as { seriesNamesKeptWholeJson?: string }
    expect(JSON.parse(last.seriesNamesKeptWholeJson!)).toEqual(['The Dune Sequence', 'Foo Cycle'])
  })

  it('shows preview for multi-file pattern with chapter numbers', async () => {
    const { default: FileManagementSection } =
      await import('@/components/settings/FileManagementSection.vue')
    const wrapper = mount(FileManagementSection, {
      props: {
        settings: {
          multiFileNamingPattern: '{Title}-Ch{ChapterNumber:00}',
        },
      },
    })

    // Preview should show simulated chapter numbers 01/02/03
    const preview = wrapper.find('.pattern-preview code')
    expect(preview.exists()).toBe(true)
    expect(preview.text()).toContain('Ch01')
    expect(preview.text()).toContain('Ch02')
    expect(preview.text()).toContain('Ch03')
  })

  it('shows path length warning when combined pattern exceeds 259 characters', async () => {
    const { default: FileManagementSection } =
      await import('@/components/settings/FileManagementSection.vue')
    // Use highly nested folder pattern that definitely exceeds 259 chars with sample values
    // Each {Author}/{Series}/{Title} expands to ~48 chars; six repetitions + output path + file will exceed 259
    const longPattern =
      '{Author}/{Series}/{Title}/{Author}/{Series}/{Title}/{Author}/{Series}/{Title}/{Author}/{Series}/{Title}/{Author}/{Series}/{Title}/{Author}/{Series}/{Title}'
    const wrapper = mount(FileManagementSection, {
      props: {
        settings: {
          outputPath: 'D:\\VeryLongAudiobookLibraryBasePath\\Collection',
          folderNamingPattern: longPattern,
          fileNamingPattern: '{Title}',
        },
      },
    })

    const warning = wrapper.find('.path-length-warning')
    expect(warning.exists()).toBe(true)
    expect(warning.text()).toContain('260 characters')
  })

  it('does not show path length warning when combined pattern is short', async () => {
    const { default: FileManagementSection } =
      await import('@/components/settings/FileManagementSection.vue')
    const wrapper = mount(FileManagementSection, {
      props: {
        settings: {
          outputPath: 'D:\\Books',
          folderNamingPattern: '{Author}/{Title}',
          fileNamingPattern: '{Title}',
        },
      },
    })

    const warning = wrapper.find('.path-length-warning')
    expect(warning.exists()).toBe(false)

    // Should show the "ok" indicator instead
    const ok = wrapper.find('.path-length-ok')
    expect(ok.exists()).toBe(true)
    expect(ok.text()).toContain('/ 259 characters')
  })
})

describe('FileManagementSection - conversion settings', () => {
  const mountWith = async (settings: Record<string, unknown>) => {
    const { default: FileManagementSection } =
      await import('@/components/settings/FileManagementSection.vue')
    return mount(FileManagementSection, { props: { settings } })
  }

  const lastEmitted = (wrapper: ReturnType<typeof mount>) => {
    const events = wrapper.emitted()['update:settings']!
    return events[events.length - 1][0] as Record<string, unknown>
  }

  it('shows the archive path when the disposition is Archive', async () => {
    // The API serialises the enum by name, so the option values must match its
    // casing exactly. Comparing against "archive" hid this input entirely.
    const wrapper = await mountWith({ conversionSourceDisposition: 'Archive' })

    expect(wrapper.find('#conversion-archive-path').exists()).toBe(true)
  })

  it('shows the archive path by default, since Archive is the default', async () => {
    const wrapper = await mountWith({})

    expect(wrapper.find('#conversion-archive-path').exists()).toBe(true)
  })

  it('keeps the archive path when deleting, since a doubtful book is still archived', async () => {
    const wrapper = await mountWith({ conversionSourceDisposition: 'Delete' })

    expect(wrapper.find('#conversion-archive-path').exists()).toBe(true)
  })

  it('hides the archive path when the MP3s are left on disk', async () => {
    const wrapper = await mountWith({ conversionSourceDisposition: 'Keep' })

    expect(wrapper.find('#conversion-archive-path').exists()).toBe(false)
  })

  it('offers exactly the values the API accepts', async () => {
    const wrapper = await mountWith({ conversionSourceDisposition: 'Archive' })
    const options = wrapper
      .findAll('option')
      .map((o) => o.attributes('value'))
      .filter((v) => v === 'Archive' || v === 'Keep' || v === 'Delete')

    expect(options).toEqual(['Archive', 'Keep', 'Delete'])
  })

  it('emits the archive path as typed', async () => {
    const wrapper = await mountWith({ conversionSourceDisposition: 'Archive' })
    const input = wrapper.find('#conversion-archive-path')

    await input.setValue('/mnt/user/archive')
    await input.trigger('change')

    expect(lastEmitted(wrapper).conversionArchivePath).toBe('/mnt/user/archive')
  })

  it('offers a folder browser beside the archive path, like other path fields', async () => {
    const wrapper = await mountWith({ conversionSourceDisposition: 'Archive' })

    // Same shape as the root folder form: an input with a browse button next to it,
    // so a path is picked rather than typed from memory.
    expect(wrapper.find('.path-input-row #conversion-archive-path').exists()).toBe(true)
    expect(wrapper.find('.path-input-row button[aria-label="Browse for folder"]').exists()).toBe(
      true,
    )
  })

  it('opens the browser when the browse button is used', async () => {
    const wrapper = await mountWith({ conversionSourceDisposition: 'Archive' })
    const browser = wrapper.findComponent({ name: 'FolderBrowserModal' })

    expect(browser.props('visible')).toBe(false)
    await wrapper.find('button[aria-label="Browse for folder"]').trigger('click')
    expect(browser.props('visible')).toBe(true)
  })

  it('saves the path the browser returns', async () => {
    const wrapper = await mountWith({ conversionSourceDisposition: 'Archive' })
    const browser = wrapper.findComponent({ name: 'FolderBrowserModal' })

    browser.vm.$emit('update:modelValue', '/mnt/user/audiobooks-archive')
    await wrapper.vm.$nextTick()

    expect(lastEmitted(wrapper).conversionArchivePath).toBe('/mnt/user/audiobooks-archive')
  })

  it('reflects a path changed elsewhere', async () => {
    // The input holds local state so the browser can write to it, which would
    // otherwise go stale when the settings prop changes underneath.
    const wrapper = await mountWith({
      conversionSourceDisposition: 'Archive',
      conversionArchivePath: '/old',
    })

    await wrapper.setProps({
      settings: { conversionSourceDisposition: 'Archive', conversionArchivePath: '/new' },
    })

    expect((wrapper.find('#conversion-archive-path').element as HTMLInputElement).value).toBe(
      '/new',
    )
  })

  it('emits the conversion toggle', async () => {
    const wrapper = await mountWith({ convertMp3ToM4b: false })
    const checkbox = wrapper.find('.conversion-toggle input[type="checkbox"]')

    await checkbox.setValue(true)

    expect(lastEmitted(wrapper).convertMp3ToM4b).toBe(true)
  })

  it('shows the completeness gate as on when the setting is absent', async () => {
    // Defaults on, so an older settings payload that predates the column must not
    // render as though the gate were off.
    const wrapper = await mountWith({})
    const checkbox = wrapper.find(
      '.completeness-toggle input[type="checkbox"]',
    ).element as HTMLInputElement

    expect(checkbox.checked).toBe(true)
  })

  it('emits the completeness gate toggle', async () => {
    const wrapper = await mountWith({ gateImportOnCompleteness: true })
    const checkbox = wrapper.find('.completeness-toggle input[type="checkbox"]')

    await checkbox.setValue(false)

    expect(lastEmitted(wrapper).gateImportOnCompleteness).toBe(false)
  })
})
