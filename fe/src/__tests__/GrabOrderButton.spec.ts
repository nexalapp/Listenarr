/*
 * Listenarr - Audiobook Management System
 * Copyright (C) 2024-2026 Listenarr Contributors
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU Affero General Public License as published
 * by the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 */
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import type { AutoGrabSettings } from '@/types'

const api = vi.hoisted(() => ({
  getAutoGrabSettings: vi.fn(),
  saveAutoGrabSettings: vi.fn(),
  getAutoGrabPreview: vi.fn(),
  runAutoGrab: vi.fn(),
  getApplicationSettings: vi.fn(),
  saveApplicationSettings: vi.fn(),
  getDiscoverSections: vi.fn(),
}))

vi.mock('@/services/api', () => ({ apiService: api }))
vi.mock('@/services/toastService', () => ({
  useToast: () => ({ success: vi.fn(), error: vi.fn(), info: vi.fn(), warning: vi.fn() }),
}))

import GrabOrderButton from '@/components/domain/audiobook/GrabOrderButton.vue'

const settings: AutoGrabSettings = {
  enabled: true,
  intervalMinutes: 60,
  sources: [
    { kind: 'series', sectionId: null, enabled: true },
    { kind: 'discover', sectionId: '18580606011', enabled: true },
    { kind: 'authors', sectionId: null, enabled: false },
  ],
}

/**
 * The grab order and, crucially, how a Discover category or an abook.link board is
 * added to it. That second half had no home for a long time: the order showed only
 * what was already ticked, and the ticking lived inside each tab's section picker, so
 * "set up auto-grab for Discover" was unanswerable from here.
 */
describe('GrabOrderButton', () => {
  beforeEach(() => {
    setActivePinia(createPinia())
    vi.clearAllMocks()
    // The names are cached in localStorage, so a spec that did not clear it would see
    // the previous spec's categories and never call the API.
    localStorage.clear()
    api.getAutoGrabSettings.mockResolvedValue(structuredClone(settings))
    api.saveAutoGrabSettings.mockImplementation((next: AutoGrabSettings) => Promise.resolve(next))
    api.getAutoGrabPreview.mockResolvedValue({
      wouldGrab: 1,
      totalAvailable: 38,
      bySource: [
        { kind: 'series', sectionId: null, label: 'From your series', available: 12 },
        {
          kind: 'discover',
          sectionId: '18580606011',
          label: 'Science Fiction & Fantasy',
          available: 26,
        },
        { kind: 'authors', sectionId: null, label: 'From your authors', available: 0 },
      ],
    })
    api.getApplicationSettings.mockResolvedValue({})
    api.getDiscoverSections.mockImplementation((source: string) =>
      Promise.resolve(
        source === 'charts'
          ? {
              options: [
                { id: '18580606011', name: 'Science Fiction & Fantasy' },
                { id: '999', name: 'Mystery' },
              ],
            }
          : source === 'usenet'
            ? { options: [{ id: '424242', name: 'Horror' }] }
            : { options: [{ id: '43', name: 'Action & Adventure' }] },
      ),
    )
  })

  async function openModal() {
    const wrapper = mount(GrabOrderButton, {
      props: { labels: { authors: 'From your authors', series: 'From your series' } },
    })
    await flushPromises()
    await wrapper.find('button').trigger('click')
    await flushPromises()
    return wrapper
  }

  it('lists the followed lists in the order a run draws from them', async () => {
    const wrapper = await openModal()

    // Each row carries its name and, under it, which tab it came from.
    const labels = wrapper.findAll('.reorder-label').map((row) => row.text())
    expect(labels).toHaveLength(3)
    expect(labels[0]).toContain('From your series')
    expect(labels[1]).toContain('Science Fiction & Fantasy')
    expect(labels[2]).toContain('From your authors')
  })

  it('moves a list up and saves the new order', async () => {
    const wrapper = await openModal()

    // Second row's "up" arrow: each row has up then down.
    await wrapper.findAll('.reorder-move')[2]!.trigger('click')
    await flushPromises()

    const saved = api.saveAutoGrabSettings.mock.calls.at(-1)![0] as AutoGrabSettings
    expect(saved.sources.map((source) => source.kind)).toEqual(['discover', 'series', 'authors'])
  })

  it('unticks a list without disturbing the others', async () => {
    const wrapper = await openModal()

    await wrapper.findAll('.reorder input[type="checkbox"]')[0]!.trigger('change')
    await flushPromises()

    const saved = api.saveAutoGrabSettings.mock.calls.at(-1)![0] as AutoGrabSettings
    expect(saved.sources[0]!.enabled).toBe(false)
    expect(saved.sources[1]!.enabled).toBe(true)
  })

  it('says which tab each row in the order came from', async () => {
    // Sixteen category names say nothing about whether "Horror" is an Audible chart or
    // an abook.link board, and the two read alike.
    const wrapper = await openModal()

    const rows = wrapper.findAll('.reorder-label').map((row) => row.text())
    expect(rows.find((r) => r.includes('From your series'))).toContain('Your library')
    expect(rows.find((r) => r.includes('Science Fiction & Fantasy'))).toContain('Discover')
  })

  it('offers the Discover categories and abook boards that are not followed yet', async () => {
    const wrapper = await openModal()

    const text = wrapper.find('.graborder-add').text()
    // Not yet followed, so offered.
    expect(text).toContain('Mystery')
    expect(text).toContain('Action & Adventure')
    expect(text).toContain('From your authors')
    // Already in the order above, so not offered again.
    expect(text).not.toContain('Science Fiction & Fantasy')
  })

  it('names which tab each group of sections belongs to', async () => {
    const wrapper = await openModal()
    const text = wrapper.find('.graborder-add').text()

    expect(text).toContain('Discover')
    expect(text).toContain('Newly posted')
    // The own index's genres are a third group, offered the same way.
    expect(text).toContain('Own index')
    expect(text).toContain('Horror')
  })

  it('adding a Discover category puts it in the order', async () => {
    const wrapper = await openModal()

    const mystery = wrapper
      .findAll('.graborder-option')
      .find((row) => row.text().includes('Mystery'))!
    await mystery.find('input[type="checkbox"]').trigger('change')
    await flushPromises()

    const saved = api.saveAutoGrabSettings.mock.calls.at(-1)![0] as AutoGrabSettings
    expect(saved.sources).toEqual(
      expect.arrayContaining([{ kind: 'discover', sectionId: '999', enabled: true }]),
    )
  })

  it('keeps a row named after the order is saved', async () => {
    // Saving throws the preview away, and the names used to come only from the preview -
    // so every arrow press turned the rows into "abook:43" and "discover:18574597011".
    const wrapper = await openModal()

    await wrapper.findAll('.reorder-move')[2]!.trigger('click')
    await flushPromises()

    const labels = wrapper.findAll('.reorder-label').map((row) => row.text())
    expect(labels.join(' ')).toContain('Science Fiction & Fantasy')
    expect(labels.join(' ')).not.toContain('discover:18580606011')
  })

  it('rechecking the categories asks again', async () => {
    const wrapper = await openModal()
    const before = api.getDiscoverSections.mock.calls.length

    const recheck = wrapper.findAll('button').find((b) => b.text().includes('Recheck categories'))!
    await recheck.trigger('click')
    await flushPromises()

    expect(api.getDiscoverSections.mock.calls.length).toBeGreaterThan(before)
  })

  it('reads the catalogues only when opened', async () => {
    const wrapper = mount(GrabOrderButton)
    await flushPromises()

    expect(api.getDiscoverSections).not.toHaveBeenCalled()

    await wrapper.find('button').trigger('click')
    await flushPromises()

    expect(api.getDiscoverSections).toHaveBeenCalledWith('charts')
    expect(api.getDiscoverSections).toHaveBeenCalledWith('abook')
  })
})
