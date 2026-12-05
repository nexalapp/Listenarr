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
using Listenarr.Application.Search.AbookLink;

namespace Listenarr.Application.Search.Contracts
{
    /// <summary>
    /// A topic's first post as it reads now, and whether it could be read at all.
    /// </summary>
    /// <param name="Succeeded">True when the post was opened.</param>
    /// <param name="Stage">Where it failed, in <see cref="AbookGrabStages"/>' terms, when it did.</param>
    /// <param name="Reason">Why, in the forum's or the reader's own words.</param>
    /// <param name="Post">The post, parsed.</param>
    /// <param name="PostedAt">
    /// When the release was last put up, or null where the page does not say. Null is
    /// "age unknown" and never "old".
    /// </param>
    public sealed record AbookGateReading(
        bool Succeeded,
        string? Stage,
        string? Reason,
        AbookPost? Post,
        DateTime? PostedAt)
    {
        public static AbookGateReading Failed(string stage, string reason) =>
            new(false, stage, reason, null, null);
    }

    /// <summary>
    /// The part of fetching a release that differs between the two forums: opening its
    /// post, and pressing whatever that forum calls thank to see the search string.
    ///
    /// <para>
    /// Everything else about a grab - when a thank is worth pressing, the hourly
    /// allowance, which indexes are asked - is the same wherever the post lives, and
    /// stays in one place. Each forum registers one of these under its
    /// <see cref="AbookSite"/>, and the grab takes the one the topic belongs to.
    /// </para>
    /// </summary>
    public interface IAbookReleaseGate
    {
        /// <summary>Which forum's posts this opens.</summary>
        AbookSite Site { get; }

        /// <summary>Reads the topic's first post. Free: nothing is pressed.</summary>
        Task<AbookGateReading> ReadAsync(int topicId, CancellationToken ct = default);

        /// <summary>
        /// Presses thank on the topic's first post and reads it again. Public, and not
        /// to be taken back; the caller holds the allowance for it.
        /// </summary>
        Task<AbookGateReading> ThankAsync(int topicId, CancellationToken ct = default);
    }

    /// <summary>Hands out the gate for whichever forum a topic is on.</summary>
    public interface IAbookReleaseGates
    {
        IAbookReleaseGate For(AbookSite site);
    }
}
