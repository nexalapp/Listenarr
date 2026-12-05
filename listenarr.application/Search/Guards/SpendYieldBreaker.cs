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

namespace Listenarr.Application.Search.Guards
{
    /// <summary>How a spend is judged to be buying too little.</summary>
    /// <param name="Window">How many of the latest spends are weighed.</param>
    /// <param name="MinimumSpends">Spends needed before anything is concluded.</param>
    /// <param name="Floor">The share that must have bought something, from 0 to 1.</param>
    /// <param name="ProbeSpends">Spends allowed after a rest, to see whether it has changed.</param>
    /// <param name="FirstRest">How long the first pause lasts.</param>
    /// <param name="LongestRest">The longest a pause grows to.</param>
    public sealed record SpendYieldPolicy(
        int Window,
        int MinimumSpends,
        double Floor,
        int ProbeSpends,
        TimeSpan FirstRest,
        TimeSpan LongestRest);

    /// <summary>Whether something scarce may be spent right now.</summary>
    /// <param name="MaySpend">Whether the spend may go ahead.</param>
    /// <param name="RestingUntil">When spending is next tried, while it is paused.</param>
    /// <param name="Reason">Why it is paused, worded for a person.</param>
    public sealed record SpendYieldVerdict(bool MaySpend, DateTime? RestingUntil, string? Reason);

    /// <summary>The moment spending was paused, and on what evidence.</summary>
    /// <param name="Bought">How many of the spends weighed bought something.</param>
    /// <param name="Spent">How many spends were weighed.</param>
    /// <param name="RestingUntil">When spending is next tried.</param>
    public sealed record SpendYieldTrip(int Bought, int Spent, DateTime RestingUntil);

    /// <summary>
    /// Pauses a spend that has stopped buying anything.
    ///
    /// <para>
    /// A budget stops something scarce being spent too fast. It says nothing about
    /// whether the spending is working, and that is the failure that has actually cost
    /// the most here: 23,257 NZBKing tokens bought 527 books while a filter threw away
    /// every correct answer, and nothing noticed because every spend was inside its
    /// allowance. A fall in what the spend buys is the earliest sign that something of
    /// ours is broken, and the cheapest moment to stop.
    /// </para>
    ///
    /// <para>
    /// So the latest spends are weighed, and when too few of them bought anything the
    /// spending rests. After the rest a few more are allowed, as a probe: if they do buy
    /// something it carries on as before, and if not the rest doubles. Whatever is next
    /// in the queue is what the probe is spent on, and the queue serves the likeliest
    /// books first, so a probe is the best case rather than a random one.
    /// </para>
    ///
    /// <para>
    /// Held in memory: a restart begins a fresh count, which costs at most one window.
    /// </para>
    /// </summary>
    public class SpendYieldBreaker
    {
        private readonly object _gate = new();
        private readonly string _what;
        private readonly SpendYieldPolicy _policy;
        private readonly Queue<bool> _recent = new();

        private int _recentBought;
        private int _rests;
        private DateTime? _restingUntil;
        private int _probeSpent;
        private int _probeBought;
        private SpendYieldTrip? _lastTrip;

        public SpendYieldBreaker(string what, SpendYieldPolicy policy)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(what);
            ArgumentNullException.ThrowIfNull(policy);
            ArgumentOutOfRangeException.ThrowIfLessThan(policy.Window, 1);
            ArgumentOutOfRangeException.ThrowIfLessThan(policy.MinimumSpends, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(policy.MinimumSpends, policy.Window);
            ArgumentOutOfRangeException.ThrowIfLessThan(policy.ProbeSpends, 1);

            _what = what;
            _policy = policy;
        }

        /// <summary>The thresholds in force, for whoever words the announcement.</summary>
        public SpendYieldPolicy Policy => _policy;

        /// <summary>Whether a spend may go ahead now.</summary>
        public SpendYieldVerdict Check(DateTime now)
        {
            lock (_gate)
            {
                if (_restingUntil is { } until && now < until)
                {
                    var evidence = _lastTrip is { } trip
                        ? $"only {trip.Bought} of the last {trip.Spent} fetched a book"
                        : "the last ones fetched too little";
                    return new SpendYieldVerdict(
                        false,
                        until,
                        $"{_what} are paused: {evidence}. They are tried again at {GuardClock.Stamp(until)}.");
                }

                return new SpendYieldVerdict(true, null, null);
            }
        }

        /// <summary>
        /// Records what one spend bought. Returns the trip when this is the spend that
        /// paused it, so the caller can say so once.
        /// </summary>
        public SpendYieldTrip? Record(bool bought, DateTime now)
        {
            lock (_gate)
            {
                if (_restingUntil is { } until)
                {
                    if (now < until)
                    {
                        // Already on its way when the pause began. The pause was decided
                        // on what came before it.
                        return null;
                    }

                    return RecordProbe(bought, now);
                }

                _recent.Enqueue(bought);
                if (bought)
                {
                    _recentBought++;
                }

                while (_recent.Count > _policy.Window)
                {
                    if (_recent.Dequeue())
                    {
                        _recentBought--;
                    }
                }

                if (_recent.Count < _policy.MinimumSpends
                    || (double)_recentBought / _recent.Count >= _policy.Floor)
                {
                    return null;
                }

                return Trip(_recentBought, _recent.Count, now);
            }
        }

        /// <summary>Forgets everything, for when a person has looked and switched it back on.</summary>
        public void Reset()
        {
            lock (_gate)
            {
                Clear();
                _rests = 0;
                _restingUntil = null;
                _lastTrip = null;
            }
        }

        private SpendYieldTrip? RecordProbe(bool bought, DateTime now)
        {
            _probeSpent++;
            if (bought)
            {
                _probeBought++;
            }

            var needed = (int)Math.Ceiling(_policy.Floor * _policy.ProbeSpends);
            if (_probeBought >= needed)
            {
                // Enough of the probe worked. Back to weighing the window as before.
                Clear();
                _rests = 0;
                _restingUntil = null;
                _lastTrip = null;
                return null;
            }

            // Stop as soon as the probe can no longer reach the floor, rather than
            // spending the rest of it to confirm what is already settled.
            var remaining = _policy.ProbeSpends - _probeSpent;
            if (_probeBought + remaining >= needed)
            {
                return null;
            }

            return Trip(_probeBought, _probeSpent, now);
        }

        private SpendYieldTrip Trip(int bought, int spent, DateTime now)
        {
            _rests++;
            var doublings = Math.Min(_rests - 1, 16);
            var rest = TimeSpan.FromTicks(_policy.FirstRest.Ticks << doublings);
            if (rest > _policy.LongestRest)
            {
                rest = _policy.LongestRest;
            }

            Clear();
            _restingUntil = now + rest;
            _lastTrip = new SpendYieldTrip(bought, spent, now + rest);
            return _lastTrip;
        }

        private void Clear()
        {
            _recent.Clear();
            _recentBought = 0;
            _probeSpent = 0;
            _probeBought = 0;
        }
    }

    /// <summary>
    /// Watches what NZBKing tokens buy. Forty spends, of which a quarter must find the
    /// release: measured across this library a healthy run finds between 58% and 79%, so
    /// a quarter is not a bad afternoon, it is a fault.
    /// </summary>
    public sealed class MeteredIndexYield() : SpendYieldBreaker(
        "NZBKing tokens",
        new SpendYieldPolicy(
            Window: 40,
            MinimumSpends: 40,
            Floor: 0.25,
            ProbeSpends: 10,
            FirstRest: TimeSpan.FromHours(1),
            LongestRest: TimeSpan.FromHours(24)));

    /// <summary>
    /// Watches what abook.link thanks buy. A thank is public and cannot be taken back, and
    /// it is only worth pressing for a release some index can then supply - so when the
    /// posts being thanked stop resolving, the pressing rests rather than carrying on at
    /// the hourly allowance.
    /// </summary>
    public sealed class AbookThankYield() : SpendYieldBreaker(
        "abook.link thanks",
        new SpendYieldPolicy(
            Window: 40,
            MinimumSpends: 40,
            Floor: 0.25,
            ProbeSpends: 10,
            FirstRest: TimeSpan.FromHours(1),
            LongestRest: TimeSpan.FromHours(6)));
}
