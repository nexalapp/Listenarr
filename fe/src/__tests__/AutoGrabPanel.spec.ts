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
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import type { AutoGrabSettings } from '@/types'

const api = vi.hoisted(() => ({
  getAutoGrabSettings: vi.fn(),
  saveAutoGrabSettings: vi.fn(),
  getAutoGrabPreview: vi.fn(),
  wakeQueue: vi.fn(),
  getApplicationSettings: vi.fn(),
  saveApplicationSettings: vi.fn(),
}))

vi.mock('@/services/api', () => ({ apiService: api }))
vi.mock('@/services/toastService', () => ({
  useToast: () => ({ success: vi.fn(), error: vi.fn(), info: vi.fn(), warning: vi.fn() }),
}))

import AutoGrabPanel from '@/components/domain/audiobook/AutoGrabPanel.vue'

const settings: AutoGrabSettings = {
  enabled: true,
  intervalMinutes: 60,
  sources: [
    { kind: 'series', sectionId: null, enabled: true },
    { kind: 'discover', sectionId: '18580606011', enabled: true },
    { kind: 'authors', sectionId: null, enabled: false },
  ],
}

async function openPanel() {
  const wrapper = mount(AutoGrabPanel, {
    props: { labels: { authors: 'From your authors', series: 'From your series' } },
    global: { stubs: { LoadingState: true, RouterLink: true } },
  })
  await wrapper.find('.autograb-trigger').trigger('click')
  await flushPromises()
  return wrapper
}

describe('AutoGrabPanel', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
    api.getAutoGrabSettings.mockImplementation(async () => structuredClone(settings))
    api.saveAutoGrabSettings.mockImplementation(async (next: AutoGrabSettings) => next)
    api.getAutoGrabPreview.mockImplementation(async () => ({
      enabled: true,
      available: 38,
      candidates: [
        {
          asin: 'B1',
          title: 'Drive',
          author: 'James S. A. Corey',
          indexerName: 'Abook.link',
          sourceKind: 'series',
          sourceLabel: 'From your series',
          book: { title: 'Drive', authors: ['James S. A. Corey'] },
        },
      ],
      bySource: [
        { kind: 'series', label: 'From your series', available: 12 },
        {
          kind: 'discover',
          sectionId: '18580606011',
          label: 'Science Fiction & Fantasy',
          available: 26,
        },
      ],
    }))
    api.getApplicationSettings.mockImplementation(async () => ({
      prepareReleasesEnabled: true,
      prepareReleasesMayUseMeteredIndexes: false,
    }))
    api.saveApplicationSettings.mockImplementation(async (next: unknown) => next)
    api.wakeQueue.mockImplementation(async () => ({
      woken: true,
      message:
        'The queue is working through its list; it will pick up anything new on its next pass.',
    }))
  })

  it('names a chart category from the preview, which is where its name is known', async () => {
    const wrapper = await openPanel()

    // The page header cannot know what a followed section is called; the preview does.
    expect(wrapper.text()).toContain('Science Fiction & Fantasy')
  })

  it('says what a run would grab before anything is grabbed', async () => {
    const wrapper = await openPanel()

    expect(wrapper.text()).toContain('Would grab 1 of 38 waiting')
    expect(wrapper.text()).toContain('12 from From your series')
    expect(wrapper.text()).toContain('26 from Science Fiction & Fantasy')
    expect(api.wakeQueue).not.toHaveBeenCalled()
  })

  it('lets the metered index be allowed for the automatic preparation', async () => {
    const wrapper = await openPanel()

    const metered = wrapper.findAll('.autograb-prepare input')[1]!
    expect((metered.element as HTMLInputElement).checked).toBe(false)

    await metered.setValue(true)
    await flushPromises()

    const saved = api.saveApplicationSettings.mock.calls.at(-1)![0] as {
      prepareReleasesMayUseMeteredIndexes: boolean
      prepareReleasesEnabled: boolean
    }
    expect(saved.prepareReleasesMayUseMeteredIndexes).toBe(true)
    // Turning the spending on must not turn anything else on or off.
    expect(saved.prepareReleasesEnabled).toBe(true)
  })

  it('switches NZBKing off altogether, and changes nothing else in doing so', async () => {
    const wrapper = await openPanel()

    const nzbKing = wrapper.findAll('.autograb-prepare input')[2]!
    // On unless someone turned it off: a server that has never heard of the setting says nothing.
    expect((nzbKing.element as HTMLInputElement).checked).toBe(true)

    await nzbKing.setValue(false)
    await flushPromises()

    const saved = api.saveApplicationSettings.mock.calls.at(-1)![0] as {
      nzbKingEnabled: boolean
      prepareReleasesEnabled: boolean
    }
    expect(saved.nzbKingEnabled).toBe(false)
    expect(saved.prepareReleasesEnabled).toBe(true)
  })

  it('greys out the token question while preparation itself is off', async () => {
    api.getApplicationSettings.mockImplementation(async () => ({
      prepareReleasesEnabled: false,
      prepareReleasesMayUseMeteredIndexes: false,
    }))
    const wrapper = await openPanel()

    expect(wrapper.findAll('.autograb-prepare input')[1]!.attributes('disabled')).toBeDefined()
  })

  it('says the queue has been pointed at the list, there being no run to report', async () => {
    const wrapper = await openPanel()

    await wrapper
      .findAll('button')
      .find((button) => button.text().includes('Look now'))!
      .trigger('click')
    await flushPromises()

    expect(api.wakeQueue).toHaveBeenCalled()
    expect(wrapper.text()).toContain('working through its list')
  })

  it('turns the schedule off without forgetting the lists', async () => {
    const wrapper = await openPanel()

    // setValue, not trigger: the box is bound with :checked, so a bare change event
    // would report the state it already had.
    await wrapper.find('.autograb-switch input').setValue(false)
    await flushPromises()

    const saved = api.saveAutoGrabSettings.mock.calls.at(-1)![0] as AutoGrabSettings
    expect(saved.enabled).toBe(false)
    expect(saved.sources).toHaveLength(3)
  })
})
