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

const api = vi.hoisted(() => ({
  createIndexer: vi.fn(),
  updateIndexer: vi.fn(),
  copyNewsServerFromDownloadClient: vi.fn(),
}))
const toast = vi.hoisted(() => ({
  success: vi.fn(),
  error: vi.fn(),
  info: vi.fn(),
  warning: vi.fn(),
}))
vi.mock('@/services/api', async (importOriginal) => ({
  ...(await importOriginal<object>()),
  createIndexer: api.createIndexer,
  updateIndexer: api.updateIndexer,
  apiService: { copyNewsServerFromDownloadClient: api.copyNewsServerFromDownloadClient },
}))
vi.mock('@/services/toastService', () => ({ useToast: () => toast }))

import IndexerFormModal from '@/components/settings/IndexerFormModal.vue'

// The modal draws itself into the page body; stubbing the teleport keeps it where a test can read it.
const global = () => ({ plugins: [createPinia()], stubs: { teleport: true } })

function types(wrapper: ReturnType<typeof mount>) {
  return wrapper.findAll('.indexer-type-option').map((option) => option.attributes('data-type'))
}

/** The own index as the list hands it to the form: its password a placeholder, never the password. */
const ownIndex = {
  id: 9,
  name: 'My provider',
  type: 'Usenet',
  implementation: 'UsenetIndex',
  url: 'nntps://news.example.test:563',
  enableRss: false,
  enableAutomaticSearch: false,
  enableInteractiveSearch: true,
  enableAnimeStandardSearch: false,
  isEnabled: true,
  priority: 25,
  minimumAge: 0,
  retention: 0,
  maximumSize: 0,
  additionalSettings: JSON.stringify({
    news_host: 'news.example.test',
    news_port: 563,
    news_tls: true,
    news_username: 'reader',
    news_password: 'REDACTED',
    news_group: 'alt.binaries.mp3.abooks',
    news_reading: true,
  }),
}

describe('IndexerFormModal', () => {
  beforeEach(() => {
    vi.clearAllMocks()
    api.createIndexer.mockResolvedValue({})
  })

  it('asks what kind of source this is before anything else, and the own index is one kind', () => {
    const wrapper = mount(IndexerFormModal, {
      global: global(),
      props: { visible: true, editingIndexer: null },
    })

    expect(types(wrapper)).toEqual([
      'Newznab',
      'Torznab',
      'MyAnonamouse',
      'InternetArchive',
      'AbookLink',
      'UsenetIndex',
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
      global: global(),
      props: { visible: true, editingIndexer: null },
    })
    expect(wrapper.find('#abook-username').exists()).toBe(false)

    await wrapper.get('[data-type="AbookLink"]').trigger('click')

    expect(wrapper.get('.indexer-type-option.selected').attributes('data-type')).toBe('AbookLink')
    expect(wrapper.find('#abook-username').exists()).toBe(true)
  })

  it('saves the own index as an indexer like the rest: a news server where the others have a URL and a key', async () => {
    const wrapper = mount(IndexerFormModal, {
      global: global(),
      props: { visible: true, editingIndexer: null },
    })

    await wrapper.get('[data-type="UsenetIndex"]').trigger('click')

    expect(wrapper.find('#url').exists()).toBe(false)
    expect(wrapper.find('#apiKey').exists()).toBe(false)
    expect((wrapper.get('#name').element as HTMLInputElement).value).toBe('Own index')

    await wrapper.get('#news-host').setValue('news.example.test')
    await wrapper.get('#news-username').setValue('reader')
    await wrapper.get('#news-password').setValue('hunter2')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    expect(api.createIndexer).toHaveBeenCalledTimes(1)
    const sent = api.createIndexer.mock.calls[0][0]
    expect(sent.implementation).toBe('UsenetIndex')
    expect(sent.type).toBe('Usenet')
    expect(sent.name).toBe('Own index')
    // Searched when a person searches; by the application unasked only once they tick it.
    expect(sent.enableAutomaticSearch).toBe(false)
    expect(sent.enableInteractiveSearch).toBe(true)
    expect(JSON.parse(sent.additionalSettings)).toEqual({
      news_host: 'news.example.test',
      news_port: 563,
      news_tls: true,
      news_username: 'reader',
      news_password: 'hunter2',
    })
  })

  it('never shows the saved password, sends none when none is typed, and leaves the reading alone', async () => {
    const wrapper = mount(IndexerFormModal, {
      global: global(),
      props: { visible: true, editingIndexer: ownIndex as never },
    })

    // It stays what it is: no other kind is offered for it.
    expect(types(wrapper)).toEqual(['UsenetIndex'])
    expect((wrapper.get('#news-host').element as HTMLInputElement).value).toBe('news.example.test')
    const password = wrapper.get('#news-password')
    expect((password.element as HTMLInputElement).value).toBe('')
    expect(password.attributes('placeholder')).toContain('leave empty to keep')

    await wrapper.get('#name').setValue('Renamed')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    expect(api.updateIndexer).toHaveBeenCalledTimes(1)
    const [id, sent] = api.updateIndexer.mock.calls[0]
    expect(id).toBe(9)
    expect(sent.name).toBe('Renamed')
    const settings = JSON.parse(sent.additionalSettings)
    expect(settings.news_password).toBe('')
    // Whether the group is read is the card's switch. A form loaded while it was reading
    // must not be what turns it back on, so the form does not say.
    expect(settings).not.toHaveProperty('news_reading')
  })

  it('has the login copied from NZBGet by the server, since a password cannot pass through the page', async () => {
    api.copyNewsServerFromDownloadClient.mockResolvedValue({
      view: {},
      note: 'Copied from NZBGet: its news server.',
    })
    const wrapper = mount(IndexerFormModal, {
      global: global(),
      props: { visible: true, editingIndexer: null },
    })
    await wrapper.get('[data-type="UsenetIndex"]').trigger('click')

    await wrapper.get('.own-index-copy button').trigger('click')
    await flushPromises()

    expect(api.copyNewsServerFromDownloadClient).toHaveBeenCalledTimes(1)
    expect(toast.success).toHaveBeenCalledWith(
      'Login copied',
      'Copied from NZBGet: its news server.',
    )
    // The server saved it to the row, so there is nothing left for this form to save.
    expect(api.createIndexer).not.toHaveBeenCalled()
    expect(wrapper.emitted('saved')).toHaveLength(1)
    expect(wrapper.emitted('close')).toHaveLength(1)
  })

  it('says why when the server will not save it', async () => {
    api.createIndexer.mockRejectedValue({
      status: 400,
      body: JSON.stringify({ message: 'That is not a server name: give the host alone.' }),
    })
    const wrapper = mount(IndexerFormModal, {
      global: global(),
      props: { visible: true, editingIndexer: null },
    })
    await wrapper.get('[data-type="UsenetIndex"]').trigger('click')
    await wrapper.get('#news-host').setValue('https://news.example.test')

    await wrapper.get('form').trigger('submit')
    await flushPromises()

    expect(toast.error).toHaveBeenCalledWith(
      'Save failed',
      'That is not a server name: give the host alone.',
    )
    expect(wrapper.emitted('saved')).toBeUndefined()
  })

  it('offers one own index: with one in the list it cannot be picked again', async () => {
    const wrapper = mount(IndexerFormModal, {
      global: global(),
      props: { visible: true, editingIndexer: null, hasOwnIndex: true },
    })

    const option = wrapper.get('[data-type="UsenetIndex"]')
    expect(option.attributes('disabled')).toBeDefined()
    expect(option.text()).toContain('Already in the list')

    await option.trigger('click')
    expect(wrapper.get('.indexer-type-option.selected').attributes('data-type')).toBe('Torznab')
  })

  it('does not offer to turn a listed indexer into the own index', () => {
    const wrapper = mount(IndexerFormModal, {
      global: global(),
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

    expect(types(wrapper)).not.toContain('UsenetIndex')
    expect(wrapper.get('.indexer-type-option.selected').attributes('data-type')).toBe('Newznab')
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
