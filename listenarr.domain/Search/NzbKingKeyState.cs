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
using System.ComponentModel.DataAnnotations;

namespace Listenarr.Domain.Search
{
    /// <summary>
    /// Locally estimated state of a single NZBKing API key.
    ///
    /// NZBKing issues a key carrying 100 tokens, deducts one per query, and returns one
    /// per hour up to that cap. Reaching zero does not destroy the key: NZBKing answers
    /// 429 while there is nothing to spend, and the key works again once a token has
    /// returned. Measured on this installation - twenty-six keys refused on 2026-11-05
    /// all answered normally five days later.
    ///
    /// There is no endpoint that reports the real balance, so the figure below is an
    /// estimate, and it drifts high: every refusal observed here arrived while it still
    /// read twenty to forty tokens. A refusal is therefore treated as the authority it
    /// is and resets the estimate to nothing.
    /// </summary>
    public class NzbKingKeyState
    {
        [Key]
        public int Id { get; set; }

        /// <summary>
        /// Stable hash of the API key. The key itself lives in the owning indexer's
        /// settings and is deliberately never copied here, so the ledger holds no secret.
        /// A newly issued key hashes differently and therefore starts a fresh balance.
        /// </summary>
        public string KeyFingerprint { get; set; } = string.Empty;

        public int EstimatedBalance { get; set; }

        /// <summary>
        /// Point from which unclaimed hourly refills accrue. Advanced by whole hours only,
        /// so a partial hour is carried forward rather than discarded.
        /// </summary>
        public DateTime LastRefillAt { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// Last query NZBKing actually accepted. Drives the keepalive: an unused key is
        /// deleted after a month.
        /// </summary>
        public DateTime? LastSuccessfulUseAt { get; set; }

        /// <summary>
        /// When the current unbroken run of refusals began, or null while the key is
        /// serving requests. With <see cref="ConsecutiveRefusals"/> it is what separates a
        /// key that is briefly out of tokens from one that is finished: a count alone can
        /// be run up in a minute, while a span cannot.
        /// </summary>
        public DateTime? RefusingSince { get; set; }

        /// <summary>
        /// Historic: set when a 429 was read as the key being gone, which stopped spending
        /// against this fingerprint permanently.
        ///
        /// Nothing sets it any more. A 429 cannot distinguish a key with no tokens from a
        /// key NZBKing has never heard of - both come back empty-bodied with that status -
        /// so inferring deletion from it retired a whole working pool for five days. Any
        /// accepted query clears it, which is what brings a pool retired by the old rule
        /// back without an operator having to know it happened.
        /// </summary>
        public DateTime? KeyDeletedAt { get; set; }

        /// <summary>
        /// How many times NZBKing has refused this key in a row. Cleared by any accepted
        /// query, so a key that works again starts from nothing.
        /// </summary>
        public int ConsecutiveRefusals { get; set; }

        /// <summary>
        /// When this key may be tried again. A refusal means NZBKing has nothing for it,
        /// and the estimate cannot tell us when that changes - so each refusal in a row
        /// rests the key for longer rather than asking again on the same schedule and
        /// being refused the same way.
        ///
        /// Measured 2026-11-19: with a flat six-hour wait, a hundred drained keys produced
        /// about sixteen refusals an hour, every hour, indefinitely - 1,326 of them on
        /// record and 813,515 requests turned away in between.
        /// </summary>
        public DateTime? RetryAfter { get; set; }

        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    }
}
