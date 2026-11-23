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
namespace Listenarr.Application.Search.NzbKing
{
    /// <summary>
    /// Estimated balance at a point in time, together with the anchor that unclaimed
    /// refills accrue from.
    /// </summary>
    public readonly record struct NzbKingBalance(int Balance, DateTime RefillAnchor);

    /// <summary>
    /// NZBKing's token rules, expressed as pure functions.
    ///
    /// NZBKing grants a key 100 tokens, deducts one per query, and returns one per hour
    /// while below the cap. Hitting zero costs the key nothing permanent — NZBKing answers
    /// 429 until a token returns — so the cost of overspending is a wasted request, not a
    /// key. What overspending does cost is time: a pool drained of its buffer can only
    /// serve one query per key per hour afterwards, which is the rate everything metered
    /// settles at.
    ///
    /// Kept free of clocks and storage so the arithmetic can be tested exhaustively;
    /// callers pass <c>now</c> in and persist what comes out.
    /// </summary>
    public static class NzbKingTokenPolicy
    {
        /// <summary>Ceiling NZBKing refills towards.</summary>
        public const int MaxTokens = 100;

        /// <summary>
        /// Tokens never spent. The estimate drifts above NZBKing's true figure — every
        /// refusal measured here arrived while it still read twenty to forty — so the
        /// reserve cannot be sized to absorb that drift and is not asked to. It stops a
        /// key being hammered the moment its estimate reaches the bottom; a refusal is
        /// what actually establishes that the real count is zero.
        /// </summary>
        public const int ReserveFloor = 5;

        /// <summary>How often NZBKing returns a token while below the cap.</summary>
        public static readonly TimeSpan RefillInterval = TimeSpan.FromHours(1);

        /// <summary>
        /// Idle period after which a key is touched. NZBKing deletes a key unused for a
        /// month; 28 days leaves room for a missed cycle.
        /// </summary>
        public static readonly TimeSpan KeepaliveAfter = TimeSpan.FromDays(28);

        /// <summary>
        /// Applies whole hours of refill accrued since <paramref name="refillAnchor"/>.
        ///
        /// The anchor advances by the hours consumed rather than jumping to
        /// <paramref name="now"/>, so a partial hour carries forward instead of being lost
        /// across successive calls. While the balance sits at the cap the anchor still
        /// advances, which is what stops an idle key from banking a refill backlog it
        /// never actually earned.
        /// </summary>
        /// <remarks>
        /// refusedSinceLastSuccess says NZBKing has refused this key since it last served
        /// a request. When it has, no time is credited at all: the refusal is direct
        /// evidence the key has nothing, and elapsed time has not been shown to change
        /// that.
        /// </remarks>
        public static NzbKingBalance Accrue(
            int balance, DateTime refillAnchor, DateTime now, bool refusedSinceLastSuccess = false)
        {
            // Measured here, this is what emptied a hundred keys. The hourly rate was
            // taken on trust and credited whether or not NZBKing ever honoured it, so an
            // idle key climbed back towards the cap on paper, the reserve of five was
            // measured against tokens that did not exist, and every call spent against
            // them came back 429. Keys served a median of 160 requests and one served 553
            // against a ceiling of 100: the reserve never had a chance to hold.
            //
            // So a refusal stops the clock. Only a request NZBKing actually serves proves
            // the key has anything, and the backoff is what goes and asks.
            if (refusedSinceLastSuccess)
            {
                return new NzbKingBalance(Clamp(balance), now);
            }

            var elapsed = now - refillAnchor;
            if (elapsed <= TimeSpan.Zero)
            {
                // Clock moved backwards, or no time has passed. Never grant, and never
                // move the anchor backwards.
                return new NzbKingBalance(Clamp(balance), refillAnchor);
            }

            var wholeIntervals = (long)(elapsed.Ticks / RefillInterval.Ticks);
            if (wholeIntervals <= 0)
            {
                return new NzbKingBalance(Clamp(balance), refillAnchor);
            }

            var clamped = Clamp(balance);
            var headroom = MaxTokens - clamped;
            var granted = (int)Math.Min(wholeIntervals, headroom);

            return new NzbKingBalance(
                clamped + granted,
                refillAnchor + TimeSpan.FromTicks(RefillInterval.Ticks * wholeIntervals));
        }

        /// <summary>
        /// Whether one token may be spent without dropping into the reserve.
        /// </summary>
        public static bool CanSpend(int balance) => balance - 1 >= ReserveFloor;

        /// <summary>
        /// The shortest rest after a refusal, and the longest.
        ///
        /// <para>
        /// Two minutes, not an hour. An hour was chosen to match NZBKing's documented
        /// refill of a token per key per hour, but that model is exactly what is in doubt
        /// here: six hours of accrual still met a refusal, so the real interval is unknown
        /// and starting an hour out only makes it slower to find. Doubling from two
        /// minutes reaches an hour in six steps and a day in eleven, and a refusal costs a
        /// request rather than a token.
        /// </para>
        /// </summary>
        public static readonly TimeSpan MinBackoff = TimeSpan.FromMinutes(2);
        public static readonly TimeSpan MaxBackoff = TimeSpan.FromHours(24);

        /// <summary>
        /// Refusals in a row after which a key is worth a person's attention.
        ///
        /// <para>
        /// By here the rest is already hours long, so the key has been refused across a
        /// span no ordinary allowance covers and is likelier revoked than empty. It is
        /// flagged and never disabled: a 429 cannot tell a key with no tokens from a key
        /// NZBKing has never heard of, and inferring the second retired a whole working
        /// pool here for five days. The pool keeps trying it on the backoff; the operator
        /// decides whether to replace it.
        /// </para>
        /// </summary>
        public const int RefusalsBeforeAttention = 8;

        /// <summary>
        /// Refusals after which a key that has never once worked is called bad.
        ///
        /// <para>
        /// Lower, because the two cases are not the same question. A key NZBKing has
        /// accepted before and now refuses is out of tokens, and that recovers: measured
        /// here, a key with 553 lifetime spends was still working the next day. A key that
        /// has never been accepted at all is not out of anything - a fresh key is issued
        /// with a hundred tokens - so its refusals say it is invalid, revoked, or mistyped.
        /// This installation has exactly one: nought spends against twenty-four refusals.
        /// </para>
        /// </summary>
        public const int RefusalsBeforeAttentionWhenNeverUsed = 3;

        /// <summary>
        /// Refusals, and the span they must cover, before a key is dropped from automatic
        /// use altogether.
        ///
        /// <para>
        /// Both are required, and the span is the one that matters. A count alone can be
        /// run up in a minute by a burst of searches against a key that is merely out of
        /// tokens for the hour - which is how reading a 429 as death once retired a whole
        /// working pool here for five days. Two days of refusals across a backoff that
        /// has reached its daily cap is a different claim, and the one measured on this
        /// installation: a hundred keys refused every request, from two unrelated egress
        /// addresses, for two days, while a freshly issued key answered immediately.
        /// </para>
        /// </summary>
        public const int RefusalsBeforeRetirement = 12;

        /// <summary>How long the refusals must have been going on. See <see cref="RefusalsBeforeRetirement"/>.</summary>
        public static readonly TimeSpan RefusingForBeforeRetirement = TimeSpan.FromHours(48);

        /// <summary>
        /// Whether a key has been refused for long enough, and often enough, to stop
        /// offering it. Retirement removes the key from automatic selection; it never
        /// deletes it, so the operator still holds it and can put it back.
        /// </summary>
        public static bool IsRetired(int consecutiveRefusals, DateTime? refusingSince, DateTime now) =>
            consecutiveRefusals >= RefusalsBeforeRetirement
            && refusingSince is { } since
            && now - since >= RefusingForBeforeRetirement;

        /// <summary>
        /// Whether a key is worth replacing rather than waiting for.
        ///
        /// <para>
        /// A key that has worked before has to be refused across hours before it is
        /// doubted, because running out of tokens looks exactly like this and fixes itself.
        /// A key that has never worked is doubted far sooner, because nothing it has done
        /// suggests it ever will.
        /// </para>
        /// </summary>
        public static bool NeedsAttention(int consecutiveRefusals, bool everUsed = true) =>
            consecutiveRefusals >= (everUsed
                ? RefusalsBeforeAttention
                : RefusalsBeforeAttentionWhenNeverUsed);

        /// <summary>
        /// True for a key NZBKing has never once accepted. Not a verdict on its own - a
        /// key configured a moment ago has not been used either - but with refusals behind
        /// it, it is the difference between a key that is empty and a key that is wrong.
        /// </summary>
        public static bool NeverUsed(DateTime? lastSuccessfulUseAt) => lastSuccessfulUseAt is null;

        /// <summary>
        /// How long to rest a key that NZBKing has just refused, doubling with each
        /// refusal in a row: one hour, two, four, eight, sixteen, then a day.
        ///
        /// A refusal is the only true reading of the balance there is, and it says only
        /// "not now". Asking again on the same schedule gets the same answer, which is how
        /// a hundred drained keys came to produce a refusal every four minutes without end.
        /// </summary>
        public static TimeSpan BackoffFor(int consecutiveRefusals)
        {
            if (consecutiveRefusals <= 1)
            {
                return MinBackoff;
            }

            // Shifting rather than Math.Pow, and capped before the shift can overflow.
            var doublings = Math.Min(consecutiveRefusals - 1, 20);
            var ticks = MinBackoff.Ticks * (1L << doublings);
            return ticks >= MaxBackoff.Ticks ? MaxBackoff : TimeSpan.FromTicks(ticks);
        }

        /// <summary>Whether a key is resting, and so must not be asked yet.</summary>
        public static bool IsResting(DateTime? retryAfter, DateTime now) =>
            retryAfter is { } until && until > now;

        /// <summary>
        /// When the next token lands, for telling an operator how long to wait.
        /// </summary>
        public static DateTime NextRefillAt(DateTime refillAnchor) => refillAnchor + RefillInterval;

        /// <summary>
        /// Whether an unused key should be touched to stop NZBKing deleting it.
        /// A key never used successfully is measured from when it was first recorded.
        /// </summary>
        public static bool IsDueForKeepalive(DateTime? lastSuccessfulUseAt, DateTime createdAt, DateTime now)
            => now - (lastSuccessfulUseAt ?? createdAt) >= KeepaliveAfter;

        private static int Clamp(int balance) => Math.Clamp(balance, 0, MaxTokens);
    }
}
