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
    /// <summary>How a lane's limit is applied.</summary>
    public enum LaneControl
    {
        /// <summary>The registry holds the limit: work waits here for a place.</summary>
        Enforced,

        /// <summary>
        /// Something else holds the limit and reports what it is doing. The GPU is
        /// brokered by the enhancer workers and conversions are serialised by their own
        /// claim; re-limiting those here would be a second, disagreeing opinion.
        /// </summary>
        Observed
    }

    /// <summary>Why work is happening, which is what decides who gets a place first.</summary>
    public enum LanePriority
    {
        /// <summary>
        /// Finishing something already started: a monitored book whose download failed and
        /// needs another source, an import, a conversion, anything a person is waiting on.
        /// This is the default, so work that does not declare itself is never starved.
        /// </summary>
        Finishing,

        /// <summary>
        /// Looking for something new: checking whether a suggested book can be found,
        /// reading another page of the charts, rebuilding the suggestion lists. Valuable,
        /// and there are thousands of them, which is exactly why they go second.
        /// </summary>
        Exploring
    }

    /// <summary>
    /// Why the work running here is happening, for whatever asks for a lane beneath it.
    ///
    /// <para>
    /// Ambient rather than a parameter, because the answer is known only at the top - the
    /// worker that started the cycle - and needed only at the bottom, inside the lane. In
    /// between sit <c>ISearchService</c>, <c>IIndexerSearchProvider</c>, the abook browser
    /// and the metadata clients, none of which has any business carrying it: threading a
    /// priority through them would change every caller of each, including the ones a
    /// person drives from the UI, to say the same thing they already say by default.
    /// </para>
    /// <para>
    /// It flows across awaits with the execution context, so a cycle that fans out into
    /// several tasks carries it into all of them.
    /// </para>
    /// </summary>
    public static class LaneWork
    {
        private static readonly AsyncLocal<LanePriority?> Declared = new();

        /// <summary>What the work running here is; <see cref="LanePriority.Finishing"/> unless it said otherwise.</summary>
        public static LanePriority Priority => Declared.Value ?? LanePriority.Finishing;

        /// <summary>
        /// Marks everything run inside the returned scope as speculative. A worker wraps
        /// its cycle in this; the scope ends when it is disposed.
        /// </summary>
        public static IDisposable Exploring() => new Scope(LanePriority.Exploring);

        private sealed class Scope : IDisposable
        {
            private readonly LanePriority? _previous;
            private int _ended;

            public Scope(LanePriority priority)
            {
                _previous = Declared.Value;
                Declared.Value = priority;
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _ended, 1) == 0)
                {
                    Declared.Value = _previous;
                }
            }
        }
    }

    /// <param name="Key">Stable identifier, e.g. "abook:read" or "cpu".</param>
    /// <param name="Label">What to call it on a page.</param>
    /// <param name="Limit">How many may run at once; null when only a rate limits it.</param>
    /// <param name="Control">Whether this registry enforces the limit or merely watches.</param>
    /// <param name="Detail">A sentence for the reader, e.g. what the lane protects.</param>
    public sealed record LaneDefinition(
        string Key,
        string Label,
        int? Limit,
        LaneControl Control,
        string Detail);

    /// <param name="Running">How many are in the lane now.</param>
    /// <param name="Waiting">How many are blocked on it.</param>
    /// <param name="Note">What else is worth saying - a budget's remainder, a closed breaker.</param>
    public sealed record LaneOccupancy(int Running, int Waiting, string? Note = null);

    /// <param name="Definition">The lane this is the state of.</param>
    /// <param name="Running">How many are in the lane now.</param>
    /// <param name="Waiting">How many are blocked on the lane, of any priority.</param>
    /// <param name="Note">What else is worth saying - a budget's remainder, a closed breaker.</param>
    /// <param name="WaitingToFinish">
    /// How many of those waiting are finishing something. A number above zero here while
    /// the lane is full of exploring work is the thing worth seeing: it says the wrong
    /// work is in front.
    /// </param>
    public sealed record LaneState(
        LaneDefinition Definition,
        int Running,
        int Waiting,
        string? Note,
        int WaitingToFinish = 0);

    /// <summary>A place in a lane, given back when the work finishes.</summary>
    public interface ILaneLease : IDisposable
    {
        string Key { get; }
    }

    /// <summary>
    /// What the background work contends for, and how much of it there is.
    ///
    /// Jobs are not parallel or serial in themselves; they contend for things. A repair
    /// wants the GPU and that one book, an availability check wants abook.link and a
    /// Prowlarr indexer, and those two have no reason to wait for each other - though
    /// for a long time they did, because one cap governed everything.
    ///
    /// A lane is one contended thing. The registry holds the limit where nothing else
    /// does, watches where something already does, and can say what is in each - which
    /// is the part that was missing: there was no way to see why a thing was not
    /// happening.
    /// </summary>
    public interface ILaneRegistry
    {
        IReadOnlyList<LaneDefinition> Lanes { get; }

        /// <summary>
        /// Takes a place in the lane named. Waits up to <paramref name="wait"/>; returns
        /// null when the lane is still full.
        ///
        /// <para>
        /// A freed place goes to whoever is finishing something before it goes to anything
        /// exploring, whatever order they arrived in - see <see cref="LaneWork"/>. Within
        /// one priority it is first come, first served.
        /// </para>
        /// </summary>
        Task<ILaneLease?> TryAcquireAsync(
            string key, TimeSpan wait, CancellationToken cancellationToken = default);

        /// <summary>
        /// Where an observed lane's occupancy is read from. The thing that already holds
        /// the limit - the enhancer broker, the transcriber's slots, the thank budget -
        /// installs a probe, and the registry asks it when somebody looks. Pull rather
        /// than push, because a pushed number goes stale the moment the pusher stops and
        /// there is no way to tell that from a quiet lane. Asynchronous because two of
        /// them - the thank budget and the NZBKing ledger - are rows, not counters.
        /// </summary>
        void Observe(string key, Func<CancellationToken, Task<LaneOccupancy>> probe);

        Task<IReadOnlyList<LaneState>> SnapshotAsync(CancellationToken cancellationToken = default);
    }
}
