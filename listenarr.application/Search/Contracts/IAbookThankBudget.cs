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
namespace Listenarr.Application.Search.Contracts
{
    /// <summary>
    /// Whether a thank may be pressed now, and why not when it may not.
    /// </summary>
    /// <param name="Allowed">True when the caller may thank.</param>
    /// <param name="Reason">Why it was refused; null when allowed.</param>
    /// <param name="ThanksThisHour">How many have been pressed in the trailing hour.</param>
    /// <param name="NextAllowedAt">When the budget next has room, if it is the rate that refused.</param>
    public sealed record AbookThankDecision(
        bool Allowed,
        string? Reason,
        int ThanksThisHour,
        DateTime? NextAllowedAt);

    /// <summary>
    /// A place taken under the hourly ceiling, before the press that fills it.
    /// </summary>
    /// <param name="Granted">True when the place is held and the caller may press.</param>
    /// <param name="ReservationId">The row to reconcile afterwards; null when refused.</param>
    /// <param name="Reason">Why it was refused; null when granted.</param>
    /// <param name="ThanksThisHour">How many have been pressed in the trailing hour, this one included.</param>
    /// <param name="NextAllowedAt">When the budget next has room, if it is the rate that refused.</param>
    public sealed record AbookThankReservation(
        bool Granted,
        int? ReservationId,
        string? Reason,
        int ThanksThisHour,
        DateTime? NextAllowedAt);

    /// <summary>
    /// The budget for abook.link's thank button.
    ///
    /// It sits at the resolver rather than on any one caller because several reach it -
    /// auto-grab, the automatic search for monitored books, a manual add, a retry after a
    /// failed download - and a limit on one of them is not a limit at all. Measured on
    /// 2026-10-26: auto-grab was adding ten books an hour while ninety-nine thanks were
    /// pressed in three and a half hours.
    ///
    /// It is a safety rail, not a disguise. The forum ranks thanks received, never thanks
    /// given, and runs a posting bot of its own; nothing here is hiding from anyone. What
    /// it prevents is a loop or a retry storm hammering somebody's forum.
    /// </summary>
    public interface IAbookThankBudget
    {
        /// <summary>
        /// Asks for room to press thank once, without taking any. What a page shows.
        ///
        /// Not what a caller about to press should use: between this answer and the press
        /// another caller can take the last place, and both would then thank. Anything
        /// that is going to act wants <see cref="TryReserveAsync"/>.
        /// </summary>
        Task<AbookThankDecision> CheckAsync(CancellationToken ct = default);

        /// <summary>
        /// Takes a place under the ceiling and holds it, for a caller that is about to press.
        ///
        /// <para>
        /// The row is written before the press, not after, because asking and acting were
        /// two steps with a gap between them: preparation used to resolve one book at a
        /// time and could not race itself, and resolving several at once makes that gap
        /// reachable. A thank is public and cannot be undone, so the ceiling has to hold
        /// under concurrency rather than nearly hold.
        /// </para>
        /// <para>
        /// It is written as a success and corrected by <see cref="ReconcileAsync"/>. A
        /// crash in the window therefore spends one place for a press that may not have
        /// happened - the direction to err in - whereas a row written as a failure would
        /// feed the breaker that watches for consecutive failures and could close the
        /// lane on nothing but reservations in flight.
        /// </para>
        /// </summary>
        Task<AbookThankReservation> TryReserveAsync(int topicId, CancellationToken ct = default);

        /// <summary>Fills in what the press actually did, against the place it reserved.</summary>
        Task ReconcileAsync(int reservationId, bool succeeded, string? detail, CancellationToken ct = default);

        /// <summary>Records what a thank did, which is what later checks read.</summary>
        Task RecordAsync(int topicId, bool succeeded, string? detail, CancellationToken ct = default);

        /// <summary>What the panel shows: the trailing hour and the day so far.</summary>
        Task<(int Hour, int Day)> CountsAsync(CancellationToken ct = default);
    }
}
