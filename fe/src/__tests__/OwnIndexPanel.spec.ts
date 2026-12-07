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
import type { UsenetIndexView } from '@/types'

const api = vi.hoisted(() => ({
  getUsenetIndex: vi.fn(),
  probeUsenetIndex: vi.fn(),
  setUsenetIndexing: vi.fn(),
}))

vi.mock('@/services/api', () => ({ apiService: api }))

import OwnIndexPanel from '@/components/domain/audiobook/OwnIndexPanel.vue'

function view(overrides: Partial<UsenetIndexView['server']> = {}, status = {}): UsenetIndexView {
  return {
    server: {
      host: 'news.example.test',
      port: 563,
      useTls: true,
      username: 'reader',
      hasPassword: true,
      group: 'alt.binaries.mp3.abooks',
      indexing: false,
      ...overrides,
    },
    status: {
      state: 'off',
      articlesRead: 0,
      bytesRead: 0,
      files: 0,
      storeBytes: 0,
      readToTheStart: false,
      ...status,
    },
  }
}

async function opened() {
  const wrapper = mount(OwnIndexPanel)
  await flushPromises()
  return wrapper
}

function button(wrapper: Awaited<ReturnType<typeof opened>>, label: string) {
  const found = wrapper.findAll('.own-index-actions button').find((b) => b.text() === label)
  if (!found) throw new Error(`No button says "${label}"`)
  return found
}

describe('OwnIndexPanel', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    api.getUsenetIndex.mockResolvedValue(view())
  })

  it('says what reading the group would take before it is started', async () => {
    api.probeUsenetIndex.mockResolvedValue({
      reached: true,
      group: 'alt.binaries.mp3.abooks',
      articles: 300_000_000,
      low: 1,
      high: 300_000_000,
      oldestPostedUtc: '2012-03-04T00:00:00Z',
      newestPostedUtc: '2026-12-06T00:00:00Z',
      sampleArticles: 20_000,
      sampleFiles: 500,
      sampleBytes: 5_000_000,
      sampleSeconds: 1,
      estimatedDownloadBytes: 75 * 1024 ** 3,
      estimatedHours: 4.2,
      estimatedFiles: 7_500_000,
      estimatedStoreBytes: 3.1 * 1024 ** 3,
    })
    const wrapper = await opened()

    await button(wrapper, 'Measure the group').trigger('click')
    await flushPromises()

    const text = wrapper.text()
    expect(text).toContain('300,000,000 articles')
    expect(text).toContain('2012-03-04')
    expect(text).toContain('75.0 GB of headers')
    expect(text).toContain('4.2 hours')
    expect(api.setUsenetIndexing).not.toHaveBeenCalled()
  })

  it('shows why the server could not be read, in its own words', async () => {
    api.probeUsenetIndex.mockResolvedValue({
      reached: false,
      problem: 'The server refused the sign-in (481): Authentication failed',
      group: 'alt.binaries.mp3.abooks',
    })
    const wrapper = await opened()

    await button(wrapper, 'Measure the group').trigger('click')
    await flushPromises()

    expect(wrapper.get('.own-index-error').text()).toContain('481')
  })

  it('reads only when asked to, and says how far it has got', async () => {
    api.setUsenetIndexing.mockResolvedValue(
      view(
        { indexing: true },
        {
          state: 'reading',
          fraction: 0.42,
          files: 1_250_000,
          storeBytes: 600 * 1024 ** 2,
          readBackTo: '2021-07-09T10:00:00Z',
          articlesPerSecond: 41_234.4,
        },
      ),
    )
    const wrapper = await opened()
    expect(wrapper.text()).toContain('Not reading')

    await button(wrapper, 'Start reading').trigger('click')
    await flushPromises()

    expect(api.setUsenetIndexing).toHaveBeenCalledWith(true)
    expect(wrapper.text()).toContain('42% of the group')
    expect(wrapper.text()).toContain('1,250,000 files')
    expect(wrapper.text()).toContain('2021-07-09')
    expect(wrapper.text()).toContain('Stop reading')
  })

  it('beside the other index switches it is one line that points at Settings', async () => {
    const wrapper = mount(OwnIndexPanel, {
      props: { mode: 'pointer' },
      global: { stubs: { RouterLink: { template: '<a class="to-settings"><slot /></a>' } } },
    })
    await flushPromises()

    expect(wrapper.get('.own-index-head').text()).toContain('not reading')
    expect(wrapper.get('.to-settings').text()).toBe('Set it up under Settings, Indexers')
    expect(wrapper.find('.own-index-actions').exists()).toBe(false)
  })

  it('has nowhere to type a login: that is the indexer form, and this is only the reading', async () => {
    const wrapper = await opened()

    expect(wrapper.findAll('input')).toHaveLength(0)
    expect(wrapper.findAll('.own-index-actions button').map((b) => b.text())).toEqual([
      'Measure the group',
      'Start reading',
    ])
  })

  it('cannot be started before a server is entered', async () => {
    api.getUsenetIndex.mockResolvedValue(view({ host: '', hasPassword: false }))
    const wrapper = await opened()

    expect(button(wrapper, 'Measure the group').attributes('disabled')).toBeDefined()
    expect(button(wrapper, 'Start reading').attributes('disabled')).toBeDefined()
  })
})
