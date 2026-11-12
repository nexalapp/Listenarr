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
import type { AcquisitionQueue } from '@/types'

const api = vi.hoisted(() => ({
  getAcquisitionQueue: vi.fn(),
  getAcquisitionQueueBooks: vi.fn(),
  getAutoGrabSettings: vi.fn(),
  saveAutoGrabSettings: vi.fn(),
  getDiscoverSections: vi.fn(),
}))

vi.mock('@/services/api', () => ({ apiService: api }))
vi.mock('@/services/toastService', () => ({
  useToast: () => ({ success: vi.fn(), error: vi.fn(), info: vi.fn(), warning: vi.fn() }),
}))

import AcquisitionQueueTab from '@/components/domain/audiobook/AcquisitionQueueTab.vue'

const NEXT_RUN = '2026-11-12T18:00:00.000Z'

function queue(overrides: Partial<AcquisitionQueue> = {}): AcquisitionQueue {
  return {
    enabled: true,
    available: 2,
    unavailable: null,
    nextRunAt: NEXT_RUN,
    checking: true,
    concurrency: 4,
    inFlight: [
      {
        asin: 'B1',
        title: 'Dealing in Futures and Other Stories of the Near Tomorrow',
        sourceKey: 'authors',
        step: 'searching',
        detail: 'NzbPlanet (Prowlarr)',
        startedAt: '2026-11-12T17:45:30.000Z',
        stepAt: '2026-11-12T17:45:40.000Z',
        indexersAsked: 3,
        indexersTotal: 3,
      },
      {
        asin: 'B2',
        title: 'Whitstable Pearl Mysteries: The Whole Collection',
        sourceKey: 'series',
        step: 'starting',
        detail: null,
        startedAt: '2026-11-12T17:46:00.000Z',
        stepAt: '2026-11-12T17:46:00.000Z',
        indexersAsked: 0,
        indexersTotal: 3,
      },
    ],
    budgets: {
      abookThanks: {
        usedThisHour: 0,
        usedToday: 0,
        perHour: 120,
        allowed: true,
        reason: null,
        nextAllowedAt: null,
      },
      nzbKing: { keys: 26, tokens: 1500, perHour: 26, nextRefillAt: null },
      lanes: [],
    },
    rates: { checkedLastHour: 69, foundLastHour: 1 },
    sections: [],
    ...overrides,
  }
}

async function mountTab() {
  const wrapper = mount(AcquisitionQueueTab)
  await flushPromises()
  return wrapper
}

/** The rows of the first table on the page, which is "checking now". */
const checkingRows = (wrapper: Awaited<ReturnType<typeof mountTab>>) =>
  wrapper.findAll('table.aq-table')[0].findAll('tbody tr')

describe('AcquisitionQueueTab: checking now', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
    api.getAcquisitionQueue.mockImplementation(async () => queue())
    api.getAcquisitionQueueBooks.mockImplementation(async () => ({
      section: '',
      total: 0,
      skip: 0,
      books: [],
    }))
    api.getAutoGrabSettings.mockImplementation(async () => ({
      enabled: true,
      intervalMinutes: 60,
      sources: [],
    }))
    api.getDiscoverSections.mockImplementation(async () => ({
      source: '',
      options: [],
      selected: [],
      pagesPerSection: 1,
    }))
  })

  it('gives every slot a row of its own, so a title is not cut to fit beside three others', async () => {
    const rows = checkingRows(await mountTab())

    // Four slots, four rows. Laid out side by side they shared one line between them
    // and every title was crushed to "De…", "Whit…" or a single letter.
    expect(rows).toHaveLength(4)
    expect(rows[0].find('.aq-c-name').text()).toContain(
      'Dealing in Futures and Other Stories of the Near Tomorrow',
    )
    expect(rows[1].find('.aq-c-name').text()).toContain(
      'Whitstable Pearl Mysteries: The Whole Collection',
    )
  })

  it('keeps the step and the list in columns of their own', async () => {
    const rows = checkingRows(await mountTab())

    expect(rows[0].find('.aq-c-step').text()).toBe('asking NzbPlanet (Prowlarr) (3 of 3)')
    expect(rows[0].find('.aq-c-from').text()).toBe('From your authors')
    expect(rows[1].find('.aq-c-step').text()).toBe('starting')
    expect(rows[1].find('.aq-c-from').text()).toBe('From your series')
  })

  it('still lists the idle slots, because a full one and a spare one are different facts', async () => {
    const rows = checkingRows(await mountTab())

    expect(rows[2].classes()).toContain('idle')
    expect(rows[2].find('.aq-c-name').text()).toBe('idle')
    expect(rows[3].find('.aq-c-step').text()).toBe('')
  })

  it('shows every slot as idle when nothing is being checked', async () => {
    api.getAcquisitionQueue.mockImplementation(async () => queue({ inFlight: [] }))

    const rows = checkingRows(await mountTab())

    expect(rows).toHaveLength(4)
    expect(rows.every((row) => row.classes().includes('idle'))).toBe(true)
  })
})
