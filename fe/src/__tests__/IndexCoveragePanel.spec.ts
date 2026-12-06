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
import type { IndexCoverage } from '@/types'

const api = vi.hoisted(() => ({
  getIndexCoverage: vi.fn(),
}))

vi.mock('@/services/api', () => ({ apiService: api }))

import IndexCoveragePanel from '@/components/domain/audiobook/IndexCoveragePanel.vue'

function index(overrides: Partial<IndexCoverage> = {}): IndexCoverage {
  return {
    kind: 'Resolve',
    indexName: 'NZBIndex',
    inUse: true,
    held: 0,
    notHeld: 0,
    incomplete: 0,
    pastRetention: 0,
    unreachable: 0,
    notAsked: 0,
    neverAsked: 0,
    latest: null,
    ...overrides,
  }
}

describe('IndexCoveragePanel', () => {
  beforeEach(() => {
    api.getIndexCoverage.mockReset()
  })

  it('groups the indexes by the question they were asked', async () => {
    api.getIndexCoverage.mockResolvedValue([
      index({ kind: 'Search', indexName: 'Abook.link', held: 1200 }),
      index({ kind: 'Resolve', indexName: 'NZBIndex', held: 310, notHeld: 42 }),
      index({ kind: 'Resolve', indexName: 'Binsearch', notHeld: 7 }),
    ])

    const wrapper = mount(IndexCoveragePanel)
    await flushPromises()

    const groups = wrapper.findAll('tbody')
    expect(groups).toHaveLength(2)
    expect(groups[0].text()).toContain('Finding the book')
    expect(groups[0].text()).toContain('Abook.link')
    expect(groups[1].text()).toContain('Fetching a forum post')
    expect(groups[1].findAll('tr.ic-row')).toHaveLength(2)
    expect(groups[0].text()).toContain((1200).toLocaleString())
  })

  it('marks what an index in use has never been asked about, and not one that is out of use', async () => {
    api.getIndexCoverage.mockResolvedValue([
      index({ indexName: 'Newcomer', neverAsked: 3400 }),
      index({ indexName: 'Retired', inUse: false, neverAsked: 3400 }),
    ])

    const wrapper = mount(IndexCoveragePanel)
    await flushPromises()

    const rows = wrapper.findAll('tr.ic-row')
    expect(rows[0].find('td.flag').text()).toBe((3400).toLocaleString())
    expect(rows[1].find('td.flag').exists()).toBe(false)
    expect(rows[1].classes()).toContain('off')
    expect(rows[1].text()).toContain('not in use')
    expect(rows[0].text()).toContain('never')
  })

  it('says so when nothing has been recorded, and when the record cannot be read', async () => {
    api.getIndexCoverage.mockResolvedValue([])
    const empty = mount(IndexCoveragePanel)
    await flushPromises()
    expect(empty.text()).toContain('Nothing has been recorded yet.')

    api.getIndexCoverage.mockRejectedValue(new Error('offline'))
    const broken = mount(IndexCoveragePanel)
    await flushPromises()
    expect(broken.find('table').exists()).toBe(false)
    expect(broken.find('.ic-empty').exists()).toBe(true)
  })
})
