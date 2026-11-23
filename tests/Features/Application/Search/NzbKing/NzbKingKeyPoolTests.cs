using Listenarr.Application.Search.NzbKing;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Application.Search.NzbKing;

/// <summary>
/// Which of several keys pays for a request.
///
/// NZBKing issues one key per CAPTCHA a person solves, each with its own allowance, so a
/// pool is several allowances and the choice between them is not arbitrary: a key at its
/// cap earns nothing, so the pool only regenerates for the keys below theirs.
/// </summary>
[Trait("Name", "NzbKingKeyPoolTests")]
[Trait("Category", "NzbKingKeyPool")]
public sealed class NzbKingKeyPoolTests : BaseTests
{
    private static NzbKingPoolMember Key(string fingerprint, int balance, bool deleted = false)
        => new(fingerprint, balance, deleted);

    [Fact]
    public void TheFullestKeyPaysFirst()
    {
        var order = NzbKingKeyPool.SpendOrder([Key("b", 40), Key("a", 90), Key("c", 70)]);

        Assert.Equal(["a", "c", "b"], order.Select(member => member.Fingerprint));
    }

    [Fact]
    public void ADeletedKeySortsLastRatherThanBeingDropped()
    {
        // It cannot be spent, but attempting it is what writes the ledger row and what
        // tells an operator the pool is gone rather than merely empty.
        var order = NzbKingKeyPool.SpendOrder([Key("dead", 100, deleted: true), Key("live", 6)]);

        Assert.Equal(["live", "dead"], order.Select(member => member.Fingerprint));
    }

    [Fact]
    public void EqualKeysAreOrderedDeterministically()
    {
        // Otherwise the order follows dictionary enumeration and a pool of equal keys
        // spends from whichever one happens to come out first.
        var first = NzbKingKeyPool.SpendOrder([Key("c", 100), Key("a", 100), Key("b", 100)]);
        var again = NzbKingKeyPool.SpendOrder([Key("b", 100), Key("c", 100), Key("a", 100)]);

        Assert.Equal(first.Select(member => member.Fingerprint), again.Select(member => member.Fingerprint));
    }

    [Fact]
    public void SpendingFromTheFullestKeyKeepsThePoolLevel()
    {
        // The reason for the rule. Refills are forfeit at the cap, so the pool earns one
        // token an hour for each key *below* its cap: a policy that drains one key and
        // parks the rest at 100 buys a burst and no throughput. Always taking the maximum
        // equalises by itself, which keeps every key earning.
        var balances = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["a"] = 100,
            ["b"] = 100,
            ["c"] = 100
        };

        for (var spend = 0; spend < 30; spend++)
        {
            var next = NzbKingKeyPool.SpendOrder(
                balances.Select(entry => Key(entry.Key, entry.Value))).First();

            balances[next.Fingerprint] -= 1;
        }

        Assert.Equal(90, balances["a"]);
        Assert.Equal(90, balances["b"]);
        Assert.Equal(90, balances["c"]);
        Assert.All(balances.Values, balance => Assert.True(balance < NzbKingTokenPolicy.MaxTokens));
    }

    [Fact]
    public void AnEmptyPoolOrdersToNothing()
    {
        Assert.Empty(NzbKingKeyPool.SpendOrder([]));
    }

    [Fact]
    public void EachRefusalInARowRestsTheKeyForLonger()
    {
        // A refusal is the only true reading of a key's balance there is, and it says
        // only "not now". Asking again on the same schedule gets the same answer:
        // measured 2026-11-19, a hundred drained keys produced about sixteen refusals an
        // hour, every hour, with 813,515 requests turned away in between.
        // Two minutes, not an hour: NZBKing's documented token-an-hour refill is exactly
        // the model in doubt, so the schedule probes rather than assumes. It reaches an
        // hour in six steps and a day in eleven.
        Assert.Equal(TimeSpan.FromMinutes(2), NzbKingTokenPolicy.BackoffFor(1));
        Assert.Equal(TimeSpan.FromMinutes(4), NzbKingTokenPolicy.BackoffFor(2));
        Assert.Equal(TimeSpan.FromMinutes(8), NzbKingTokenPolicy.BackoffFor(3));
        Assert.Equal(TimeSpan.FromMinutes(16), NzbKingTokenPolicy.BackoffFor(4));
        Assert.Equal(TimeSpan.FromMinutes(32), NzbKingTokenPolicy.BackoffFor(5));
        Assert.Equal(TimeSpan.FromMinutes(64), NzbKingTokenPolicy.BackoffFor(6));
    }

    [Fact]
    public void TheRestIsCappedSoAKeyIsNeverRetiredByArithmetic()
    {
        // A day is long enough to stop the churn and short enough that a key which comes
        // back is found the same day. Nothing here may overflow into a wait of years.
        Assert.Equal(TimeSpan.FromMinutes(1024), NzbKingTokenPolicy.BackoffFor(10));
        Assert.Equal(NzbKingTokenPolicy.MaxBackoff, NzbKingTokenPolicy.BackoffFor(11));
        Assert.Equal(NzbKingTokenPolicy.MaxBackoff, NzbKingTokenPolicy.BackoffFor(50));
        Assert.Equal(NzbKingTokenPolicy.MaxBackoff, NzbKingTokenPolicy.BackoffFor(int.MaxValue));
    }

    [Fact]
    public void AFirstRefusalIsTreatedAsOneHowOddTheCountIs()
    {
        Assert.Equal(NzbKingTokenPolicy.MinBackoff, NzbKingTokenPolicy.BackoffFor(0));
        Assert.Equal(NzbKingTokenPolicy.MinBackoff, NzbKingTokenPolicy.BackoffFor(-3));
    }

    [Fact]
    public void AKeyIsWorthReplacingOnlyAfterHoursOfRefusals()
    {
        // The flag has to mean more than "out of tokens". At the threshold the wait
        // between attempts is already hours, so the key has been refused across a span no
        // ordinary allowance covers.
        Assert.False(NzbKingTokenPolicy.NeedsAttention(1));
        Assert.False(NzbKingTokenPolicy.NeedsAttention(NzbKingTokenPolicy.RefusalsBeforeAttention - 1));
        Assert.True(NzbKingTokenPolicy.NeedsAttention(NzbKingTokenPolicy.RefusalsBeforeAttention));

        Assert.True(
            NzbKingTokenPolicy.BackoffFor(NzbKingTokenPolicy.RefusalsBeforeAttention) >= TimeSpan.FromHours(4),
            "the flag should not fire while the key has only been rested for minutes");
    }

    [Fact]
    public void AKeyIsRestingUntilItsRetryTimePasses()
    {
        var now = new DateTime(2026, 11, 19, 12, 0, 0, DateTimeKind.Utc);

        Assert.True(NzbKingTokenPolicy.IsResting(now.AddMinutes(1), now));
        Assert.False(NzbKingTokenPolicy.IsResting(now, now));
        Assert.False(NzbKingTokenPolicy.IsResting(now.AddMinutes(-1), now));
        Assert.False(NzbKingTokenPolicy.IsResting(null, now));
    }

    [Fact]
    public void AKeyThatHasNeverWorkedIsDoubtedSoonerThanOneThatHas()
    {
        // The two are not the same question. A key NZBKing has accepted before and now
        // refuses is out of tokens, and that recovers - measured here, a key with 553
        // lifetime spends was still working the next day. A key never accepted at all is
        // not out of anything, because a fresh key is issued with a hundred tokens, so its
        // refusals say it is invalid or revoked. This installation has exactly one: nought
        // spends against twenty-four refusals.
        Assert.False(NzbKingTokenPolicy.NeedsAttention(3, everUsed: true));
        Assert.True(NzbKingTokenPolicy.NeedsAttention(3, everUsed: false));

        Assert.True(
            NzbKingTokenPolicy.RefusalsBeforeAttentionWhenNeverUsed
                < NzbKingTokenPolicy.RefusalsBeforeAttention,
            "a key that has never worked should be doubted sooner, not later");
    }

    [Fact]
    public void ANewKeyIsNotCalledBadMerelyForBeingNew()
    {
        // Never used is not a verdict on its own: a key configured a moment ago has not
        // been used either. It only means something with refusals behind it.
        Assert.True(NzbKingTokenPolicy.NeverUsed(null));
        Assert.False(NzbKingTokenPolicy.NeverUsed(new DateTime(2026, 11, 19, 0, 0, 0, DateTimeKind.Utc)));
        Assert.False(NzbKingTokenPolicy.NeedsAttention(0, everUsed: false));
    }

    [Fact]
    public void TimeAloneDoesNotRefillAKeyNzbKingHasRefused()
    {
        // This is what emptied a hundred keys. The hourly rate was credited whether or
        // not NZBKing honoured it, so an idle key climbed back towards the cap on paper
        // and the reserve of five was measured against tokens that did not exist. Keys
        // served a median of 160 requests against a ceiling of 100, and one served 553.
        var anchor = new DateTime(2026, 11, 19, 0, 0, 0, DateTimeKind.Utc);
        var twoDaysLater = anchor.AddDays(2);

        var refused = NzbKingTokenPolicy.Accrue(0, anchor, twoDaysLater, refusedSinceLastSuccess: true);
        Assert.Equal(0, refused.Balance);
        Assert.False(NzbKingTokenPolicy.CanSpend(refused.Balance));
    }

    [Fact]
    public void AKeyThatHasNotBeenRefusedStillAccruesNormally()
    {
        // The rate is only distrusted once NZBKing has contradicted it. A working key is
        // unaffected, or the pool would never recover on its own.
        var anchor = new DateTime(2026, 11, 19, 0, 0, 0, DateTimeKind.Utc);

        var healthy = NzbKingTokenPolicy.Accrue(10, anchor, anchor.AddHours(5));
        Assert.Equal(15, healthy.Balance);
    }

    [Fact]
    public void ARefusalAdvancesTheAnchorSoNoBacklogIsBankedForLater()
    {
        // If the anchor stood still while a key was refused, the first success would hand
        // back every hour since - the same phantom balance by another route.
        var anchor = new DateTime(2026, 11, 19, 0, 0, 0, DateTimeKind.Utc);
        var later = anchor.AddDays(3);

        var refused = NzbKingTokenPolicy.Accrue(0, anchor, later, refusedSinceLastSuccess: true);
        Assert.Equal(later, refused.RefillAnchor);

        var afterwards = NzbKingTokenPolicy.Accrue(refused.Balance, refused.RefillAnchor, later.AddHours(2));
        Assert.Equal(2, afterwards.Balance);
    }

    [Fact]
    public void AKeyRefusedForDaysIsDroppedFromSelection()
    {
        // The measured case: a hundred keys refused every request for two days, from two
        // unrelated egress addresses, while a freshly issued key answered immediately.
        var since = new DateTime(2026, 11, 19, 0, 0, 0, DateTimeKind.Utc);
        var twoDaysOn = since.AddHours(49);

        Assert.True(NzbKingTokenPolicy.IsRetired(20, since, twoDaysOn));
    }

    [Fact]
    public void ABurstOfRefusalsInOneAfternoonIsNotRetirement()
    {
        // A count alone can be run up in minutes by a burst of searches against a key
        // that is merely out of tokens for the hour. Reading that as death once retired a
        // whole working pool here for five days, so the span is required as well.
        var since = new DateTime(2026, 11, 19, 0, 0, 0, DateTimeKind.Utc);

        Assert.False(NzbKingTokenPolicy.IsRetired(40, since, since.AddHours(2)));
        Assert.False(NzbKingTokenPolicy.IsRetired(40, since, since.AddHours(47)));
    }

    [Fact]
    public void RefusalsAloneDoNotRetireAKeyThatHasNotBeenRefusingLongEnoughToHaveASpan()
    {
        // No recorded start means no claim can be made about duration.
        Assert.False(NzbKingTokenPolicy.IsRetired(99, null, DateTime.UtcNow));
    }

    [Fact]
    public void RetirementTakesMoreThanTheFlagThatAsksForAttention()
    {
        // Two different claims: one asks the operator to look, the other stops using the
        // key. The second must never be the easier of the two to reach.
        Assert.True(
            NzbKingTokenPolicy.RefusalsBeforeRetirement > NzbKingTokenPolicy.RefusalsBeforeAttention,
            "a key should be flagged well before it is dropped");
    }

    [Fact]
    public void ARetiredKeyIsNotOfferedToASearch()
    {
        var healthy = new NzbKingPoolMember("good", 80, false);
        var retired = new NzbKingPoolMember("dead", 80, false, Resting: false, Retired: true);

        var order = NzbKingKeyPool.SpendOrder([retired, healthy]);

        Assert.Contains(order, m => m.Fingerprint == "good");
        Assert.DoesNotContain(order.Where(m => m.Retired), m => m.Fingerprint == "good");
    }
}
