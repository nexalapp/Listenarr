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
using System.Collections.Concurrent;

namespace Listenarr.Infrastructure.HostedServices
{
    /// <summary>
    /// The lanes this application has, and how busy each one is.
    ///
    /// Enforced lanes are the ones nothing else was limiting: reads of abook.link and
    /// queries to a Newznab indexer went out as fast as the loop asked for them.
    /// Observed lanes are limited elsewhere and reported here so the page can show one
    /// picture - the GPU by the enhancer broker, conversions and repairs by their own
    /// one-job-per-book claim, thanks by their hourly budget.
    /// </summary>
    public sealed class LaneRegistry : ILaneRegistry
    {
        private sealed class Lane
        {
            public required LaneDefinition Definition;
            public PriorityGate? Gate;
            public int Running;

            /// <summary>The rank of the last work to take a place, for "is the wrong work in front".</summary>
            public int RankInLane = LaneWork.Foremost;
            public Func<CancellationToken, Task<LaneOccupancy>>? Probe;
        }

        /// <summary>
        /// Places in a lane, handed to whoever is finishing something first.
        ///
        /// <para>
        /// Not a <see cref="SemaphoreSlim"/>, which serves its waiters in the order they
        /// arrived and cannot be told that one of them matters more. A monitored book whose
        /// download failed and needs another source was queuing behind two thousand
        /// availability checks for books nobody has asked for, and it would have waited out
        /// the lot.
        /// </para>
        /// <para>
        /// Starvation is possible in principle - exploring work waits while anything is
        /// finishing - and is not a problem in practice: finishing work is bounded by the
        /// library's own queues, which empty, while exploring work is a standing backlog
        /// that only ever has to make progress.
        /// </para>
        /// </summary>
        private sealed class PriorityGate(int limit)
        {
            private readonly object _sync = new();
            private readonly LinkedList<Waiter> _waiting = new();
            private int _free = limit;

            private sealed record Waiter(TaskCompletionSource<bool> Taken, int Rank);

            public int Waiting
            {
                get
                {
                    lock (_sync)
                    {
                        return _waiting.Count;
                    }
                }
            }

            /// <summary>How many waiters outrank what is already in the lane.</summary>
            public int WaitingAhead(int rankInLane)
            {
                lock (_sync)
                {
                    return _waiting.Count(waiter => waiter.Rank < rankInLane);
                }
            }

            public async Task<bool> TakeAsync(int rank, TimeSpan wait, CancellationToken cancellationToken)
            {
                LinkedListNode<Waiter> node;
                lock (_sync)
                {
                    if (_free > 0)
                    {
                        _free--;
                        return true;
                    }

                    // Inserted in rank order and after its equals, so Give can take the
                    // front and the queue stays first-come-first-served among equals.
                    var waiter = new Waiter(
                        new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously),
                        rank);
                    var before = _waiting.First;
                    while (before is not null && before.Value.Rank <= rank)
                    {
                        before = before.Next;
                    }

                    node = before is null
                        ? _waiting.AddLast(waiter)
                        : _waiting.AddBefore(before, waiter);
                }

                try
                {
                    using var giveUp = new CancellationTokenSource(wait);
                    using var either = CancellationTokenSource.CreateLinkedTokenSource(
                        giveUp.Token, cancellationToken);
                    using var registration = either.Token.Register(
                        () => node.Value.Taken.TrySetResult(false));

                    if (await node.Value.Taken.Task)
                    {
                        return true;
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    return false;
                }
                finally
                {
                    // Unlinked on the way out whatever happened, so the waiting count a
                    // page reads is what is really waiting rather than a tally of
                    // everything that ever gave up.
                    lock (_sync)
                    {
                        if (node.List is not null)
                        {
                            _waiting.Remove(node);
                        }
                    }
                }
            }

            public void Give()
            {
                lock (_sync)
                {
                    // A waiter that has already given up is skipped rather than handed the
                    // place, which would lose it: nothing would be left to hand it back.
                    while (_waiting.First is { } first)
                    {
                        _waiting.Remove(first);
                        if (first.Value.Taken.TrySetResult(true))
                        {
                            return;
                        }
                    }

                    _free++;
                }
            }
        }

        private sealed class Watched(string key) : ILaneLease
        {
            public string Key => key;

            public void Dispose()
            {
            }
        }

        private sealed class Lease(LaneRegistry registry, Lane lane) : ILaneLease
        {
            private int _returned;

            public string Key => lane.Definition.Key;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _returned, 1) == 1)
                {
                    return;
                }

                Interlocked.Decrement(ref lane.Running);
                lane.Gate?.Give();
                GC.KeepAlive(registry);
            }
        }

        private readonly ConcurrentDictionary<string, Lane> _lanes = new(StringComparer.OrdinalIgnoreCase);

        public LaneRegistry()
        {
            foreach (var definition in Defaults)
            {
                _lanes[definition.Key] = new Lane
                {
                    Definition = definition,
                    Gate = definition is { Control: LaneControl.Enforced, Limit: > 0 }
                        ? new PriorityGate(definition.Limit!.Value)
                        : null
                };
            }
        }

        /// <summary>
        /// The lanes, with the numbers measured on this library rather than guessed:
        /// a repair runs at about 1.3x realtime so the machine can afford very few at
        /// once, while an availability check is a single request and can afford several.
        /// </summary>
        internal static readonly LaneDefinition[] Defaults =
        [
            new("abook:read", "abook.link reads", 2, LaneControl.Enforced,
                "Searching the forum and opening a topic. Free, but it is somebody's server."),
            new("abook:thank", "abook.link thanks", null, LaneControl.Observed,
                "Pressing thank, which is public and cannot be undone. Held to an hourly budget."),
            new("prowlarr", "Newznab indexers", 4, LaneControl.Enforced,
                "Queries to NZBgeek, NzbPlanet and anything else behind Prowlarr."),
            new("audible", "Audible and Audnexus", 2, LaneControl.Enforced,
                "Chart pages, book details and chapter lists. Audnexus is Audible behind a proxy, so they share."),
            new("nzbking", "NZBKing", null, LaneControl.Observed,
                "Metered. Held to the token ledger, and only ever asked last."),
            new("gpu", "GPU enhancement", null, LaneControl.Observed,
                "Repair chunks on an enhancer worker's card. The broker decides."),
            new("cpu", "Local encoding", null, LaneControl.Observed,
                "ffmpeg and the local model. Conversions and repairs each run one at a time."),
            new("book", "One job per book", null, LaneControl.Observed,
                "A book is never converted and tagged at once; the claim enforces it.")
        ];

        public IReadOnlyList<LaneDefinition> Lanes => [.. Defaults];

        public async Task<ILaneLease?> TryAcquireAsync(
            string key, TimeSpan wait, CancellationToken cancellationToken = default)
        {
            if (!_lanes.TryGetValue(key, out var lane) || lane.Gate is null)
            {
                // An unknown or observed lane never refuses: the limit, if there is one,
                // belongs to somebody else and refusing here would be a second opinion.
                // Nothing is counted either - what is in an observed lane comes from
                // whoever holds its limit, through Report.
                return new Watched(key);
            }

            var rank = LaneWork.Rank;
            if (!await lane.Gate.TakeAsync(rank, wait, cancellationToken))
            {
                return null;
            }

            Interlocked.Increment(ref lane.Running);
            Interlocked.Exchange(ref lane.RankInLane, rank);
            return new Lease(this, lane);
        }

        public void Observe(string key, Func<CancellationToken, Task<LaneOccupancy>> probe)
        {
            ArgumentNullException.ThrowIfNull(probe);
            var lane = _lanes.GetOrAdd(key, _ => Unlimited(key));
            lane.Probe = probe;
        }

        public async Task<IReadOnlyList<LaneState>> SnapshotAsync(CancellationToken cancellationToken = default)
        {
            var states = new List<LaneState>(_lanes.Count);
            foreach (var lane in _lanes.Values)
            {
                states.Add(await ReadAsync(lane, cancellationToken));
            }

            return [.. states.OrderBy(state => state.Definition.Label, StringComparer.OrdinalIgnoreCase)];
        }

        private static async Task<LaneState> ReadAsync(Lane lane, CancellationToken cancellationToken)
        {
            var probe = lane.Probe;
            if (probe is null)
            {
                return new LaneState(
                    lane.Definition,
                    Volatile.Read(ref lane.Running),
                    lane.Gate?.Waiting ?? 0,
                    null,
                    lane.Gate?.WaitingAhead(Volatile.Read(ref lane.RankInLane)) ?? 0);
            }

            try
            {
                var occupancy = await probe(cancellationToken);
                return new LaneState(lane.Definition, occupancy.Running, occupancy.Waiting, occupancy.Note);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // A probe reads somebody else's live state; a page asking what is running
                // must not be the thing that breaks. Say nothing rather than fail.
                return new LaneState(lane.Definition, 0, 0, "Could not be read.");
            }
        }

        private static Lane Unlimited(string key) => new()
        {
            Definition = new LaneDefinition(key, key, null, LaneControl.Observed, string.Empty)
        };
    }
}
