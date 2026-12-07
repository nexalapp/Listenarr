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
import { beforeEach, describe, it, expect, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia } from 'pinia'

const api = vi.hoisted(() => ({ createIndexer: vi.fn() }))
vi.mock('@/services/api', async (importOriginal) => ({
  ...(await importOriginal<object>()),
  createIndexer: api.createIndexer,
}))
vi.mock('@/services/toastService', () => ({
  useToast: () => ({ success: vi.fn(), error: vi.fn(), info: vi.fn(), warning: vi.fn() }),
}))

import IndexerFormModal from '@/components/settings/IndexerFormModal.vue'

// The modal draws itself into the page body; stubbing the teleport keeps it where a test can read it.
const ownIndexStub = {
  teleport: true,
  OwnIndexPanel: { template: '<div class="own-index-stub" />' },
}

function types(wrapper: ReturnType<typeof mount>) {
  return wrapper.findAll('.indexer-type-option').map((option) => option.attributes('data-type'))
}

describe('IndexerFormModal', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    api.createIndexer.mockResolvedValue({})
  })

  it('asks what kind of source this is before anything else, and the own index is one kind', () => {
    const wrapper = mount(IndexerFormModal, {
      global: { plugins: [createPinia()], stubs: ownIndexStub },
      props: { visible: true, editingIndexer: null },
    })

    expect(types(wrapper)).toEqual([
      'Newznab',
      'Torznab',
      'MyAnonamouse',
      'InternetArchive',
      'AbookLink',
      'OwnIndex',
      'Custom',
    ])
    const html = wrapper.html()
    expect(html.indexOf('indexer-types')).toBeGreaterThan(-1)
    expect(html.indexOf('indexer-types')).toBeLessThan(html.indexOf('id="name"'))
    expect(wrapper.get('.indexer-type-option.selected').attributes('data-type')).toBe('Torznab')
    expect(wrapper.find('#implementation').exists()).toBe(false)
  })

  it('shows the fields of the kind that is picked', async () => {
    const wrapper = mount(IndexerFormModal, {
      global: { plugins: [createPinia()], stubs: ownIndexStub },
      props: { visible: true, editingIndexer: null },
    })
    expect(wrapper.find('#abook-username').exists()).toBe(false)

    await wrapper.get('[data-type="AbookLink"]').trigger('click')

    expect(wrapper.get('.indexer-type-option.selected').attributes('data-type')).toBe('AbookLink')
    expect(wrapper.find('#abook-username').exists()).toBe(true)
  })

  it('gives the own index a form of its own: no address, no key, nothing to save as a listed indexer', async () => {
    const wrapper = mount(IndexerFormModal, {
      global: { plugins: [createPinia()], stubs: ownIndexStub },
      props: { visible: true, editingIndexer: null },
    })

    await wrapper.get('[data-type="OwnIndex"]').trigger('click')

    expect(wrapper.find('.own-index-stub').exists()).toBe(true)
    expect(wrapper.find('#name').exists()).toBe(false)
    expect(wrapper.find('#url').exists()).toBe(false)

    // Enter in one of its fields submits the form around it, which must save nothing.
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(api.createIndexer).not.toHaveBeenCalled()

    // Back to a listed kind, and its form is back with it - and saves as it always did.
    await wrapper.get('[data-type="Newznab"]').trigger('click')
    expect(wrapper.find('.own-index-stub').exists()).toBe(false)
    expect(wrapper.find('#name').exists()).toBe(true)

    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(api.createIndexer).toHaveBeenCalledTimes(1)
    expect(api.createIndexer.mock.calls[0][0].implementation).toBe('Newznab')
  })

  it('does not offer to turn a listed indexer into the own index', () => {
    const wrapper = mount(IndexerFormModal, {
      global: { plugins: [createPinia()], stubs: ownIndexStub },
      props: {
        visible: true,
        editingIndexer: {
          id: 1,
          name: 'Test Indexer',
          implementation: 'Newznab',
          url: 'https://example.test',
        } as never,
      },
    })

    expect(types(wrapper)).not.toContain('OwnIndex')
    expect(wrapper.get('.indexer-type-option.selected').attributes('data-type')).toBe('Newznab')
  })

  it('opened on the own index, it is the own index and nothing else', () => {
    const wrapper = mount(IndexerFormModal, {
      global: { plugins: [createPinia()], stubs: ownIndexStub },
      props: { visible: true, editingIndexer: null, editingOwnIndex: true },
    })

    expect(types(wrapper)).toEqual(['OwnIndex'])
    expect(wrapper.find('.own-index-stub').exists()).toBe(true)
    expect(wrapper.text()).toContain('Edit Indexer')
  })

  it('renders API key input as PasswordInput for Newznab/Torznab', async () => {
    const wrapper = mount(IndexerFormModal, {
      global: { plugins: [createPinia()] },
      props: { visible: true, editingIndexer: null },
    })

    await wrapper.setProps({
      editingIndexer: {
        id: 1,
        name: 'Test Indexer',
        implementation: 'Newznab',
        url: 'https://example.test',
        apiKey: 'secret',
      } as unknown,
    })
    await wrapper.vm.$nextTick()

    // PasswordInput is a child component; assert it exists and its `modelValue` is populated
    const pwdComp = wrapper.findComponent({ name: 'PasswordInput' })
    expect(pwdComp.exists()).toBe(true)
    expect(pwdComp.props('modelValue')).toBe('secret')
  })
})
