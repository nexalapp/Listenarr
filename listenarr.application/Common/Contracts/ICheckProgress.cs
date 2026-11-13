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
namespace Listenarr.Application.Common.Contracts
{
    /// <summary>
    /// The steps one availability check passes through, in the order they happen.
    ///
    /// <para>
    /// A book used to be either "in flight" or not, which told a watcher nothing about a
    /// check that takes most of a minute: asking six indexers, reading a post, resolving
    /// an NZB and saving a verdict all looked identical from outside. These are the
    /// points the check actually moves between, so each one is a place it can be seen to
    /// be, or seen to be stuck.
    /// </para>
    /// </summary>
    public static class CheckSteps
    {
        /// <summary>Taken off the work list, nothing asked yet.</summary>
        public const string Starting = "starting";

        /// <summary>Reading what this book has already tried and lost.</summary>
        public const string Blocklist = "blocklist";

        /// <summary>Asking one indexer. The detail names it.</summary>
        public const string Searching = "searching";

        /// <summary>Reading a post in full to confirm it is this book. The detail names the indexer.</summary>
        public const string Matching = "matching";

        /// <summary>Choosing the best of the matches against the quality profile.</summary>
        public const string Choosing = "choosing";

        /// <summary>Turning the chosen post into an NZB that can actually be fetched.</summary>
        public const string Resolving = "resolving";

        /// <summary>Writing the verdict.</summary>
        public const string Saving = "saving";

        /// <summary>Adding the book, or sending the release a library book was waiting for.</summary>
        public const string Grabbing = "grabbing";

        /// <summary>Held at a lane or a budget. The detail names which.</summary>
        public const string Waiting = "waiting";
    }

    /// <summary>One book's position in its check, as a page should show it.</summary>
    /// <param name="Asin">The book.</param>
    /// <param name="Title">Its title, so a page need not look it up.</param>
    /// <param name="SourceKey">The followed list it came from, or null for a library book.</param>
    /// <param name="Step">One of <see cref="CheckSteps"/>.</param>
    /// <param name="Detail">What the step is working on - an indexer's name, a lane's label.</param>
    /// <param name="StartedAt">When the check began, for an elapsed clock.</param>
    /// <param name="StepAt">When it reached this step, for a per-step clock.</param>
    /// <param name="IndexersAsked">How many indexers have been asked so far.</param>
    /// <param name="IndexersTotal">How many there are to ask.</param>
    public sealed record CheckProgressEntry(
        string Asin,
        string Title,
        string? SourceKey,
        string Step,
        string? Detail,
        DateTime StartedAt,
        DateTime StepAt,
        int IndexersAsked,
        int IndexersTotal);

    /// <summary>
    /// Where a check reports what it is doing, so the queue page can show it.
    ///
    /// <para>
    /// Deliberately fire-and-forget and never awaited: reporting progress must not be
    /// able to fail a check or slow one down. Every method is safe to call from several
    /// checks at once, and safe to call for a book that was never begun.
    /// </para>
    /// </summary>
    public interface ICheckProgress
    {
        /// <summary>A check has started for this book.</summary>
        void Begin(string asin, string title, string? sourceKey);

        /// <summary>The check for this book has reached a new step.</summary>
        void Step(string asin, string step, string? detail = null);

        /// <summary>How many indexers this check will ask, and how many it has asked.</summary>
        void Indexers(string asin, int asked, int total);

        /// <summary>The check has finished, whatever its verdict.</summary>
        void End(string asin);

        /// <summary>Every check running at this moment, newest step first.</summary>
        IReadOnlyList<CheckProgressEntry> Snapshot();
    }
}
