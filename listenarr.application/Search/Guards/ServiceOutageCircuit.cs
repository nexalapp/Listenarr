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
    /// <summary>What an outage circuit says about asking a service right now.</summary>
    /// <param name="MayAsk">Whether a request may be sent.</param>
    /// <param name="RestingUntil">When the service is next tried, while it is not being asked.</param>
    /// <param name="Reason">Why it is not being asked, worded for a person.</param>
    public sealed record OutageVerdict(bool MayAsk, DateTime? RestingUntil, string? Reason);

    /// <summary>What a recorded failure did to the circuit.</summary>
    public enum OutageTransition
    {
        /// <summary>Counted, and the service is still being asked.</summary>
        None,

        /// <summary>This failure is the one that stopped the asking.</summary>
        Opened,

        /// <summary>The service was tried again after a rest and is still not answering.</summary>
        StillOut
    }

    /// <summary>
    /// Stops asking a service that has stopped answering.
    ///
    /// <para>
    /// A failed request says something about one request. Several in a row, none of them
    /// a refusal addressed to us, say something about the service - and the only useful
    /// response to that is to leave it alone and look again later, less and less often.
    /// Measured 2026-12-05: NZBKing was taken offline by its owner on 2026-11-30 and
    /// answered every request with a 503 page, and nothing here was counting. 24,303
    /// requests followed over five days, each one charged to a different key as though
    /// the key were the problem.
    /// </para>
    ///
    /// <para>
    /// After the rest exactly one caller is let through to find out. If that fails the
    /// rest doubles, up to a ceiling of a day, so a long outage costs about one request a
    /// day instead of thousands.
    /// </para>
    ///
    /// <para>
    /// Held in memory. A restart forgets it, which costs the handful of requests it takes
    /// to notice again and is not worth a table.
    /// </para>
    /// </summary>
    public class ServiceOutageCircuit
    {
        private readonly object _gate = new();
        private readonly string _service;
        private readonly int _failuresBeforeResting;
        private readonly TimeSpan _firstRest;
        private readonly TimeSpan _longestRest;
        private readonly TimeSpan _probeWindow;

        private int _consecutiveFailures;
        private int _rests;
        private DateTime? _restingUntil;
        private DateTime? _probeUntil;
        private DateTime? _failingSince;
        private string? _lastFailure;

        public ServiceOutageCircuit(
            string service,
            int failuresBeforeResting,
            TimeSpan firstRest,
            TimeSpan longestRest,
            TimeSpan probeWindow)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(service);
            ArgumentOutOfRangeException.ThrowIfLessThan(failuresBeforeResting, 1);

            _service = service;
            _failuresBeforeResting = failuresBeforeResting;
            _firstRest = firstRest;
            _longestRest = longestRest;
            _probeWindow = probeWindow;
        }

        /// <summary>Whether the service is being left alone at this moment.</summary>
        public bool IsResting(DateTime now)
        {
            lock (_gate)
            {
                return _restingUntil is { } until && now < until;
            }
        }

        /// <summary>
        /// Whether a request may be sent now. Once a rest has run out, the first caller to
        /// ask is the probe and everyone else waits for its answer, so four runners
        /// arriving together do not turn one look into four.
        /// </summary>
        public OutageVerdict Check(DateTime now)
        {
            lock (_gate)
            {
                if (_restingUntil is not { } until)
                {
                    return new OutageVerdict(true, null, null);
                }

                if (now < until)
                {
                    return Resting(until);
                }

                if (_probeUntil is { } probing && now < probing)
                {
                    return Resting(probing);
                }

                _probeUntil = now + _probeWindow;
                return new OutageVerdict(true, null, null);
            }
        }

        /// <summary>
        /// Records a request the service did not answer: an error status that is not a
        /// refusal, a page where an answer should be, or no response at all.
        /// </summary>
        public OutageTransition RecordFailure(DateTime now, string what)
        {
            lock (_gate)
            {
                _lastFailure = what;
                _failingSince ??= now;

                if (_restingUntil is { } until)
                {
                    if (now < until)
                    {
                        // A request that was already on its way when the rest began. It
                        // says nothing the rest does not already know, and counting it
                        // would lengthen the rest once for every runner that was busy.
                        return OutageTransition.None;
                    }

                    _rests++;
                    _restingUntil = now + RestFor(_rests);
                    _probeUntil = null;
                    return OutageTransition.StillOut;
                }

                _consecutiveFailures++;
                if (_consecutiveFailures < _failuresBeforeResting)
                {
                    return OutageTransition.None;
                }

                _rests = 1;
                _restingUntil = now + RestFor(_rests);
                _probeUntil = null;
                return OutageTransition.Opened;
            }
        }

        /// <summary>
        /// Records that the service answered - with a result or with a refusal, which is
        /// still an answer. Returns true when that ends an outage.
        /// </summary>
        public bool RecordAnswer()
        {
            lock (_gate)
            {
                var wasOut = _restingUntil.HasValue;
                _consecutiveFailures = 0;
                _rests = 0;
                _restingUntil = null;
                _probeUntil = null;
                _failingSince = null;
                _lastFailure = null;
                return wasOut;
            }
        }

        private TimeSpan RestFor(int rests)
        {
            // Doubling from the first rest. The shift is bounded so a very long outage
            // cannot overflow it into a short rest.
            var doublings = Math.Min(rests - 1, 16);
            var rest = TimeSpan.FromTicks(_firstRest.Ticks << doublings);
            return rest > _longestRest ? _longestRest : rest;
        }

        private OutageVerdict Resting(DateTime until)
        {
            var since = _failingSince is { } start ? $" since {GuardClock.Stamp(start)}" : string.Empty;
            var what = string.IsNullOrWhiteSpace(_lastFailure) ? string.Empty : $" ({_lastFailure})";
            return new OutageVerdict(
                false,
                until,
                $"{_service} has not been answering{since}{what}, so it was not asked. "
                + $"It is tried again at {GuardClock.Stamp(until)}.");
        }
    }

    /// <summary>How the guards write a moment into a sentence a person will read.</summary>
    internal static class GuardClock
    {
        /// <summary>
        /// Day, month and time in UTC, the same on every machine: these end up stored
        /// against a release and read back on a page, not only logged.
        /// </summary>
        public static string Stamp(DateTime utc) =>
            utc.ToString("d MMM HH:mm", System.Globalization.CultureInfo.InvariantCulture) + " UTC";
    }

    /// <summary>
    /// NZBKing's circuit. Three failures in a row rest it for a quarter of an hour, and a
    /// rest that ends in another failure doubles, to a day at most.
    /// </summary>
    public sealed class NzbKingOutage() : ServiceOutageCircuit(
        ResolverName,
        failuresBeforeResting: 3,
        firstRest: TimeSpan.FromMinutes(15),
        longestRest: TimeSpan.FromHours(24),
        probeWindow: TimeSpan.FromMinutes(2))
    {
        /// <summary>The name its resolver answers under, and so what a release it resolved is marked with.</summary>
        public const string ResolverName = "NZBKing";

        /// <summary>
        /// Whether an address is on NZBKing. A release it resolved keeps an NZB address
        /// there, so fetching that file is a request to the same service as asking it a
        /// question, and is stopped by the same things.
        /// </summary>
        public static bool Hosts(string? url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri)
            && (uri.Host.Equals("nzbking.com", StringComparison.OrdinalIgnoreCase)
                || uri.Host.EndsWith(".nzbking.com", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The new forum at abook.link, which is a different server from the old one and
    /// fails or answers by itself.
    /// </summary>
    public sealed class NewAbookForumOutage() : ServiceOutageCircuit(
        "abook.link's new forum",
        failuresBeforeResting: 8,
        firstRest: TimeSpan.FromMinutes(15),
        longestRest: TimeSpan.FromHours(24),
        probeWindow: TimeSpan.FromMinutes(2));

    /// <summary>
    /// abook.link's circuit.
    ///
    /// <para>
    /// Eight in a row, not three: one topic that has been removed answers 404 on a forum
    /// that is perfectly well, and a run of old posts can hold several. Eight with no
    /// answer between them is the site, not the posts. The case behind it: on 2026-12-05
    /// the forum was replaced by a different one at the same address, every address this
    /// asks for began answering 404, and it went on being asked nine times a minute.
    /// </para>
    /// </summary>
    public sealed class AbookLinkOutage() : ServiceOutageCircuit(
        "abook.link",
        failuresBeforeResting: 8,
        firstRest: TimeSpan.FromMinutes(15),
        longestRest: TimeSpan.FromHours(24),
        probeWindow: TimeSpan.FromMinutes(2));
}
