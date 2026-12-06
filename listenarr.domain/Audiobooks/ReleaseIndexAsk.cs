/*
 * Listenarr - Audiobook Management System
 * Copyright (C) 2024-2025 Robbie Davis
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

using System.ComponentModel.DataAnnotations;

namespace Listenarr.Domain.Audiobooks
{
    /// <summary>
    /// The two questions an index is asked about a book. They are different questions,
    /// put to different indexes, and an answer to one says nothing about the other.
    /// </summary>
    public static class ReleaseIndexAskKinds
    {
        /// <summary>
        /// Whether it lists the book at all: the availability check's question, asked by
        /// title and author of the forum and of the Newznab indexers.
        /// </summary>
        public const string Search = "Search";

        /// <summary>
        /// Whether it holds the articles a forum post points at: preparation's question,
        /// asked by the post's search string of the NZB indexes.
        /// </summary>
        public const string Resolve = "Resolve";
    }

    /// <summary>
    /// What an index said, or why it said nothing.
    ///
    /// <para>
    /// Names in a column, not an enum with a conversion. A stored name EF cannot map
    /// back throws on every query that touches the row - that took the library page
    /// down once, over a renamed audit verdict - and a string read as a string cannot.
    /// These are still the stored values, so renaming one orphans the rows that hold it.
    /// </para>
    /// </summary>
    public static class ReleaseIndexAnswers
    {
        /// <summary>It has the release.</summary>
        public const string Held = "Held";

        /// <summary>It answered, and has nothing for this release.</summary>
        public const string NotHeld = "NotHeld";

        /// <summary>It has the release with parts missing, which may yet arrive.</summary>
        public const string Incomplete = "Incomplete";

        /// <summary>
        /// Not asked, because the post is older than the index keeps anything. That is
        /// the index's own answer reached without the request, so it counts as one.
        /// </summary>
        public const string PastRetention = "PastRetention";

        /// <summary>Asked, and it did not answer: down, erroring, or refusing.</summary>
        public const string Unreachable = "Unreachable";

        /// <summary>
        /// Not asked, for a reason that says nothing about what the index holds: it is
        /// metered and automatic work may not spend it, its allowance was out, or the
        /// post gave nothing to ask about.
        /// </summary>
        public const string NotAsked = "NotAsked";

        /// <summary>
        /// Whether this is something known about what the index holds, as opposed to a
        /// record that nothing was learned.
        /// </summary>
        public static bool IsAnswer(string? answer) =>
            answer is Held or NotHeld or Incomplete or PastRetention;

        /// <summary>Whether a request actually went to the index.</summary>
        public static bool WasAsked(string? answer) =>
            answer is Held or NotHeld or Incomplete or Unreachable;
    }

    /// <summary>
    /// The latest thing known about one release at one index.
    ///
    /// <para>
    /// A release row keeps only how the whole attempt ended - "no free index holds
    /// this" - which cannot say which indexes that was. So when an index is added, or
    /// one that was down comes back, nothing could tell which books it had never been
    /// asked about, and the only way to find out was to ask about all of them again.
    /// One row per release per index is that record. The absence of a row is the
    /// statement that matters most: this index has never been asked about this book.
    /// </para>
    /// </summary>
    public class ReleaseIndexAsk
    {
        [Key]
        public int Id { get; set; }

        /// <summary>The book's key, as <see cref="SuggestionRelease.Asin"/> holds it.</summary>
        public string ReleaseKey { get; set; } = string.Empty;

        /// <summary>Which question; one of <see cref="ReleaseIndexAskKinds"/>.</summary>
        public string Kind { get; set; } = ReleaseIndexAskKinds.Resolve;

        /// <summary>The index, by the name it gives itself.</summary>
        public string IndexName { get; set; } = string.Empty;

        /// <summary>One of <see cref="ReleaseIndexAnswers"/>.</summary>
        public string Answer { get; set; } = ReleaseIndexAnswers.NotAsked;

        /// <summary>
        /// What exactly was asked about, where the question has an identity of its own:
        /// the fingerprint of the post's payload. A post that is put up again carries a
        /// new one, and an answer about the old one is no longer an answer about it.
        /// </summary>
        public string? Subject { get; set; }

        /// <summary>The index's own words, or the reason it was not asked.</summary>
        public string? Detail { get; set; }

        public DateTime RecordedAt { get; set; } = DateTime.UtcNow;

        /// <summary>How many requests about this release have gone to this index.</summary>
        public int Asks { get; set; }

        /// <summary>
        /// When a request last went to the index about this release, whatever came of it.
        /// Apart from <see cref="RecordedAt"/>, which is when the answer held here was
        /// given: an index asked again that does not answer leaves its earlier answer
        /// standing, and the two times then differ. Null when it has never been asked -
        /// passed over, ruled out by its retention, or carried over from before the record.
        /// </summary>
        public DateTime? LastAskedAt { get; set; }
    }
}
