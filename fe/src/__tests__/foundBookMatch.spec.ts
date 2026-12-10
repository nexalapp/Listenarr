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
import { describe, expect, it } from 'vitest'
import {
  confidenceLabel,
  describeRuntimeDelta,
  editionAuthors,
  editionNarrators,
  editionSeconds,
  matchConfidence,
} from '@/utils/foundBookMatch'
import { pickBestMatch } from '@/stores/foundBooks'
import type { FoundBook, SearchResult } from '@/types'

function book(overrides: Partial<FoundBook> = {}): FoundBook {
  return {
    id: 1,
    watchFolder: '/downloads',
    bookFolder: '/downloads/Fearless',
    files: [],
    audioFileCount: 2,
    totalBytes: 1,
    totalDurationSeconds: 9 * 3600 + 49 * 60,
    title: 'Fearless',
    author: 'Jack Campbell',
    completeness: 'Complete',
    libraryStatus: 'New',
    state: 'Pending',
    blockedKind: 'None',
    firstSeenAt: '',
    lastSeenAt: '',
    autoAdded: false,
    sharesFolder: false,
    ...overrides,
  }
}

function result(overrides: Partial<SearchResult> = {}): SearchResult {
  return {
    id: 'x',
    title: 'Fearless',
    authors: [{ name: 'Jack Campbell' }],
    // Minutes, as the server sends it.
    runtime: 9 * 60 + 50,
    ...overrides,
  } as SearchResult
}

describe('found book match confidence', () => {
  it('is high for the same title, author and running time', () => {
    const c = matchConfidence(result(), book())
    expect(c).toBeGreaterThanOrEqual(0.95)
    expect(confidenceLabel(c)).toBe('matched')
  })

  it('drops to low when the author disagrees and the runtime is off', () => {
    const c = matchConfidence(
      result({ authors: [{ name: 'Someone Else' }], runtime: 11 * 60 }),
      book(),
    )
    expect(c).toBeLessThan(0.75)
    expect(confidenceLabel(c)).toBe('low')
  })

  it('is certain for a matching ASIN whatever the title says', () => {
    const c = matchConfidence(
      result({ asin: 'B001EPWNEO', title: 'Something Else', authors: [] }),
      book({ asin: 'b001epwneo' }),
    )
    expect(c).toBeGreaterThanOrEqual(0.95)
  })

  it('reads "Heinlein, Robert A" and "Robert A. Heinlein" as one author', () => {
    const c = matchConfidence(
      result({ title: 'Friday', authors: [{ name: 'Robert A. Heinlein' }], runtime: undefined }),
      book({ title: 'Friday', author: 'Heinlein, Robert A' }),
    )
    expect(c).toBeGreaterThanOrEqual(0.85)
  })

  it('describes the runtime difference against the files', () => {
    expect(describeRuntimeDelta(result(), book())).toBe('Runtime within 1m of your files')
    expect(describeRuntimeDelta(result({ runtime: 11 * 60 + 4 }), book())).toBe(
      'Runtime differs by 1h 15m',
    )
    expect(describeRuntimeDelta(result({ runtime: undefined }), book())).toBeNull()
  })
})

describe('a result looked up by ASIN', () => {
  // B0CNTVK5C9 as the server returned it on 2026-12-09: Audible says 8 hrs and 58 mins.
  const byAsin = {
    id: 'B0CNTVK5C9',
    title: 'The Salmon of Doubt',
    asin: 'B0CNTVK5C9',
    artist: 'Douglas Adams',
    narrator: 'Richard Dawkins, Stephen Fry, Stephen Mangan',
    runtime: 538,
  } as SearchResult

  it('runs for hours, not minutes', () => {
    expect(editionSeconds(byAsin)).toBe(8 * 3600 + 58 * 60)
    expect(
      editionSeconds({ ...byAsin, runtime: undefined, lengthMinutes: 484 } as SearchResult),
    ).toBe(484 * 60)
    expect(editionSeconds({ ...byAsin, runtime: undefined } as SearchResult)).toBeNull()
  })

  it('has an author and narrators although it lists neither', () => {
    expect(editionAuthors(byAsin)).toEqual(['Douglas Adams'])
    expect(editionNarrators(byAsin)).toEqual(['Richard Dawkins', 'Stephen Fry', 'Stephen Mangan'])
  })

  it('is scored on its author and its length like any other', () => {
    const files = book({
      title: 'The Salmon of Doubt',
      author: 'Douglas Adams',
      totalDurationSeconds: 8 * 3600 + 55 * 60,
    })
    expect(matchConfidence(byAsin, files)).toBe(1)
  })
})

describe('a title spelled a little differently', () => {
  it('treats an apostrophe as part of its word', () => {
    // "Hells Faire" on the files, "Hell's Faire" in the catalogue: 53% before, with
    // the author right and the runtime within a minute.
    const files = book({
      title: 'Hells Faire',
      author: 'John Ringo',
      totalDurationSeconds: 10 * 3600 + 52 * 60,
    })
    const edition = result({
      title: "Hell's Faire",
      authors: [{ name: 'John Ringo' }],
      runtime: 10 * 60 + 52,
    })
    expect(matchConfidence(edition, files)).toBe(1)
  })
})

describe('choosing among editions of one book', () => {
  // The catalogue's lengths for Ender's Shadow; the files run 386 minutes.
  const unabridged = {
    id: 'B002V5CVQW',
    title: "Ender's Shadow",
    asin: 'B002V5CVQW',
    authors: [{ name: 'Orson Scott Card' }],
    lengthMinutes: 942,
  } as SearchResult
  const abridged = { ...unabridged, id: 'B0000547HR', asin: 'B0000547HR', lengthMinutes: 374 }

  it('takes the edition the files run to, not the first that agrees on the author', () => {
    expect(pickBestMatch([unabridged, abridged], 'Orson Scott Card', 386 * 60)).toBe(abridged)
  })

  it('keeps the first when the length cannot say: none fits, or two do', () => {
    const alike = { ...abridged, id: 'B00ANOTHER1', asin: 'B00ANOTHER1', lengthMinutes: 380 }
    expect(pickBestMatch([unabridged, abridged], 'Orson Scott Card', 610 * 60)).toBe(unabridged)
    expect(pickBestMatch([unabridged, abridged, alike], 'Orson Scott Card', 386 * 60)).toBe(
      unabridged,
    )
    expect(pickBestMatch([unabridged, abridged], 'Orson Scott Card')).toBe(unabridged)
  })

  it('still prefers the author the files name over a nearer length by someone else', () => {
    const stranger = {
      ...abridged,
      id: 'B00STRANGER',
      asin: 'B00STRANGER',
      authors: [{ name: 'Someone Else' }],
    }
    expect(pickBestMatch([stranger, unabridged], 'Orson Scott Card', 386 * 60)).toBe(unabridged)
  })
})
