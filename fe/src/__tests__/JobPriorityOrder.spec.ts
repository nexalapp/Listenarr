/*
 * Listenarr - Audiobook Management System
 * Copyright (C) 2024-2026 Listenarr Contributors
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU Affero General Public License as published
 * by the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 */
import { describe, expect, it, vi, beforeEach } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import JobPriorityOrder from '@/components/domain/audiobook/JobPriorityOrder.vue'
import { apiService } from '@/services/api'
import type { JobPriorityEntry } from '@/types'

vi.mock('@/services/api', () => ({
  apiService: {
    getJobPriorityOrder: vi.fn(),
    setJobPriorityOrder: vi.fn(),
  },
}))

vi.mock('@/services/toastService', () => ({
  useToast: () => ({ success: vi.fn(), error: vi.fn(), info: vi.fn() }),
}))

const api = apiService as unknown as {
  getJobPriorityOrder: ReturnType<typeof vi.fn>
  setJobPriorityOrder: ReturnType<typeof vi.fn>
}

function job(name: string, lanes: string[]): JobPriorityEntry {
  return {
    name,
    label: name,
    description: '',
    lanes,
    position: 0,
    registered: true,
    running: false,
  }
}

/**
 * The order is global and contention is not, so the page groups jobs by what they
 * compete for. These cover the two things that can go wrong: a group showing a
 * comparison that does not exist, and an arrow inside a group reordering the global
 * list incorrectly.
 */
describe('JobPriorityOrder', () => {
  beforeEach(() => {
    vi.clearAllMocks()
  })

  async function mountWith(jobs: JobPriorityEntry[]) {
    api.getJobPriorityOrder.mockResolvedValue({ customised: false, jobs })
    api.setJobPriorityOrder.mockResolvedValue({ saved: true, jobs: [] })
    const wrapper = mount(JobPriorityOrder)
    await flushPromises()
    return wrapper
  }

  it('groups jobs by the thing they compete for', async () => {
    const wrapper = await mountWith([
      job('grab', ['prowlarr', 'abook:read']),
      job('sweep', ['prowlarr', 'abook:read']),
      job('charts', ['audible']),
    ])

    const headings = wrapper.findAll('.joborder-group h3').map((h) => h.text())
    expect(headings.some((h) => h.includes('Reading abook.link'))).toBe(true)
    expect(headings.some((h) => h.includes('Asking your indexers'))).toBe(true)
  })

  it('does not invent a group for a lane only one job wants', async () => {
    // A lane with a single job in it is not a competition, and showing it as one
    // implies an ordering decision that has no effect.
    const wrapper = await mountWith([
      job('grab', ['prowlarr']),
      job('sweep', ['prowlarr']),
      job('charts', ['audible']),
    ])

    const headings = wrapper.findAll('.joborder-group h3').map((h) => h.text())
    expect(headings.some((h) => h.includes('Asking your indexers'))).toBe(true)
    expect(headings.some((h) => h.includes('Asking Audible'))).toBe(false)
  })

  it('says plainly when a job competes for nothing', async () => {
    const wrapper = await mountWith([job('tidy', []), job('grab', ['prowlarr']), job('sweep', ['prowlarr'])])

    expect(wrapper.text()).toContain('Competes for nothing')
    expect(wrapper.find('.joborder-idle').text()).toContain('tidy')
  })

  it('an arrow in a group reorders the global list against that neighbour', async () => {
    const wrapper = await mountWith([
      job('grab', ['prowlarr']),
      job('unrelated', ['cpu', 'book']),
      job('other', ['cpu', 'book']),
      job('sweep', ['prowlarr']),
    ])

    // Move "sweep" above "grab" using its up arrow inside the indexer group. The two
    // jobs between them compete for something else and must keep their own order.
    const indexerGroup = wrapper
      .findAll('.joborder-group')
      .find((group) => group.text().includes('Asking your indexers'))!
    const upArrows = indexerGroup.findAll('.reorder-move').filter((b) => b.text() === '↑')
    await upArrows[1]!.trigger('click')
    await flushPromises()

    await wrapper.find('.joborder-actions button')!.trigger('click')
    await flushPromises()

    expect(api.setJobPriorityOrder).toHaveBeenCalledWith([
      'sweep',
      'grab',
      'unrelated',
      'other',
    ])
  })

  it('moving down puts the job after its neighbour, not before it', async () => {
    const wrapper = await mountWith([
      job('grab', ['prowlarr']),
      job('sweep', ['prowlarr']),
      job('third', ['prowlarr']),
    ])

    const downArrows = wrapper.findAll('.reorder-move').filter((b) => b.text() === '↓')
    await downArrows[0]!.trigger('click')
    await flushPromises()

    await wrapper.find('.joborder-actions button')!.trigger('click')
    await flushPromises()

    expect(api.setJobPriorityOrder).toHaveBeenCalledWith(['sweep', 'grab', 'third'])
  })
})
