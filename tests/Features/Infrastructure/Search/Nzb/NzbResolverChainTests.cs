using Listenarr.Application.Search.Guards;
using Listenarr.Application.Search.Nzb;
using Listenarr.Infrastructure.Search.Nzb;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Infrastructure.Search.Nzb;

/// <summary>
/// The ordering and reporting behaviour of the resolver chain.
/// </summary>
[Trait("Name", "NzbResolverChainTests")]
[Trait("Category", "NzbResolvers")]
public sealed class NzbResolverChainTests : BaseTests
{
    private sealed class StubResolver(
        string name, int order, NzbResolverResult result, bool metered = false, int? keepsDays = null,
        bool inService = true) : INzbResolver
    {
        public bool InService => inService;
        public string Name => name;
        public int Order => order;
        public bool IsMetered => metered;
        public TimeSpan? Retention => keepsDays is { } days ? TimeSpan.FromDays(days) : null;
        public int Calls { get; private set; }

        public Task<NzbResolverResult> ResolveAsync(string searchString, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(result);
        }
    }

    private static NzbResolverChain Chain(params INzbResolver[] resolvers) =>
        new(
            resolvers,
            new MeteredIndexYield(),
            Mock.Of<IConfigurationService>(),
            Mock.Of<IToastService>(),
            TimeProvider.System,
            Mock.Of<ILogger<NzbResolverChain>>());

    private static NzbResolverResult Nothing(string name) =>
        NzbResolverResult.Failed(name, NzbResolutionFailure.NotIndexed, "Nothing indexed.");

    private static DateTime DaysAgo(int days) => DateTime.UtcNow.AddDays(-days);

    [Fact]
    public async Task AnIndexIsNotAskedAboutAPostOlderThanItKeeps()
    {
        // Binsearch keeps 700 days and NZBIndex 1,000. A post 800 days old is on one
        // of them at most, and the other's answer is known without the request.
        var shorter = new StubResolver("Binsearch", 20, Nothing("Binsearch"), keepsDays: 700);
        var longer = new StubResolver("NZBIndex", 10, Nothing("NZBIndex"), keepsDays: 1000);

        var resolution = await Chain(shorter, longer).ResolveAsync("token", postedAt: DaysAgo(800));

        Assert.Equal(0, shorter.Calls);
        Assert.Equal(1, longer.Calls);

        // Recorded as that index holding nothing, and why - not left out of the list.
        var unasked = Assert.Single(resolution.Attempts, attempt => attempt.Resolver == "Binsearch");
        Assert.Equal(NzbResolutionFailure.NotIndexed, unasked.Failure);
        Assert.Contains("800 days ago", unasked.Detail);
        Assert.Contains("keeps 700", unasked.Detail);
    }

    [Fact]
    public async Task AnAnswerReachedWithoutARequest_SaysItWasNotAsked()
    {
        // Ruled out by retention and asked-and-empty both report "not indexed". A
        // record of who was asked has to tell them apart, and the failure cannot.
        var shorter = new StubResolver("Binsearch", 20, Nothing("Binsearch"), keepsDays: 700);
        var longer = new StubResolver("NZBIndex", 10, Nothing("NZBIndex"), keepsDays: 1000);
        var metered = new StubResolver("NZBKing", 30, Nothing("NZBKing"), metered: true);

        var resolution = await Chain(shorter, longer, metered)
            .ResolveAsync("token", meteredAllowed: false, postedAt: DaysAgo(800));

        Assert.True(resolution.Attempts.Single(attempt => attempt.Resolver == "NZBIndex").Asked);
        Assert.False(resolution.Attempts.Single(attempt => attempt.Resolver == "Binsearch").Asked);
        Assert.False(resolution.Attempts.Single(attempt => attempt.Resolver == "NZBKing").Asked);
    }

    [Fact]
    public void TheChainNamesItsIndexesInTheOrderItAsksThem()
    {
        var chain = Chain(
            new StubResolver("NZBKing", 30, Nothing("NZBKing"), metered: true),
            new StubResolver("NZBIndex", 10, Nothing("NZBIndex")),
            new StubResolver("Binsearch", 20, Nothing("Binsearch")));

        Assert.Equal(["NZBIndex", "Binsearch", "NZBKing"], chain.IndexNames);
    }

    [Fact]
    public async Task WithNoDate_EveryIndexIsAsked()
    {
        var shorter = new StubResolver("Binsearch", 20, Nothing("Binsearch"), keepsDays: 700);
        var longer = new StubResolver("NZBIndex", 10, Nothing("NZBIndex"), keepsDays: 1000);

        await Chain(shorter, longer).ResolveAsync("token");

        Assert.Equal(1, shorter.Calls);
        Assert.Equal(1, longer.Calls);
    }

    [Fact]
    public async Task AnIndexWithNoKnownLimit_IsAskedHoweverOldThePostIs()
    {
        var unlimited = new StubResolver("Index", 10, Nothing("Index"));

        await Chain(unlimited).ResolveAsync("token", postedAt: DaysAgo(5000));

        Assert.Equal(1, unlimited.Calls);
    }

    [Fact]
    public void NothingIsKnownWithoutAsking_WhileOneIndexCouldStillHoldIt()
    {
        var chain = Chain(
            new StubResolver("Binsearch", 20, Nothing("Binsearch"), keepsDays: 700),
            new StubResolver("NZBIndex", 10, Nothing("NZBIndex"), keepsDays: 1000),
            new StubResolver("NZBKing", 30, Nothing("NZBKing"), metered: true));

        Assert.Null(chain.KnownWithoutAsking(DaysAgo(800), meteredAllowed: false));
        Assert.Null(chain.KnownWithoutAsking(null, meteredAllowed: false));
    }

    [Fact]
    public void WhenEveryFreeIndexHasDroppedIt_TheAnswerIsKnown_AndItWaitsOnTheMeteredOne()
    {
        var free = new StubResolver("NZBIndex", 10, Nothing("NZBIndex"), keepsDays: 1000);
        var metered = new StubResolver("NZBKing", 30, Nothing("NZBKing"), metered: true);
        var chain = Chain(free, metered);

        var known = chain.KnownWithoutAsking(DaysAgo(1200), meteredAllowed: false);

        Assert.NotNull(known);
        Assert.False(known.Succeeded);
        Assert.True(known.WaitingOnMetered);
        Assert.Equal(0, free.Calls + metered.Calls);

        // With the metered index allowed there is somebody to ask, so nothing is known.
        Assert.Null(chain.KnownWithoutAsking(DaysAgo(1200), meteredAllowed: true));
    }

    [Fact]
    public void AChainWithNobodyInIt_KnowsNothing() =>
        Assert.Null(Chain().KnownWithoutAsking(DaysAgo(5000), meteredAllowed: false));

    /// <summary>A chain over one metered index, with the settings and the bell it would use.</summary>
    private sealed class MeteredHarness
    {
        public MeteredHarness(NzbResolverResult answer, bool savingFails = false)
        {
            Resolver = new StubResolver("NZBKing", 30, answer, metered: true);
            Configuration.Setup(c => c.GetApplicationSettingsAsync()).ReturnsAsync(Settings);
            if (savingFails)
            {
                Configuration.Setup(c => c.SaveApplicationSettingsAsync(It.IsAny<ApplicationSettings>()))
                    .ThrowsAsync(new InvalidOperationException("Settings changed underneath."));
            }

            Chain = new NzbResolverChain(
                [Resolver],
                new MeteredIndexYield(),
                Configuration.Object,
                Toasts.Object,
                TimeProvider.System,
                Mock.Of<ILogger<NzbResolverChain>>());
        }

        public StubResolver Resolver { get; }

        public ApplicationSettings Settings { get; } = new() { PrepareReleasesMayUseMeteredIndexes = true };

        public Mock<IConfigurationService> Configuration { get; } = new();

        public Mock<IToastService> Toasts { get; } = new();

        public NzbResolverChain Chain { get; }

        public async Task AskAsync(int times)
        {
            for (var ask = 0; ask < times; ask++)
            {
                await Chain.ResolveAsync("token");
            }
        }
    }

    [Fact]
    public async Task AMeteredIndexsAnswerIsMarkedAsSuch()
    {
        // What tells a release waiting on the one metered index from one a free index
        // simply could not answer about.
        var harness = new MeteredHarness(
            NzbResolverResult.Failed("NZBKing", NzbResolutionFailure.Unavailable, "HTTP 503."));

        var resolution = await harness.Chain.ResolveAsync("token");

        Assert.True(resolution.Attempts.Single().Metered);
        Assert.True(resolution.WaitingOnMetered);
    }

    [Fact]
    public async Task TokensThatStopFindingAnythingSwitchTheMeteredIndexOff_AndSaySoOnce()
    {
        // 23,257 tokens bought 527 books while a filter discarded every correct hit, and
        // nothing stopped it because each spend was inside its allowance. Forty answers
        // with next to nothing found is now where it ends.
        var harness = new MeteredHarness(
            NzbResolverResult.Failed("NZBKing", NzbResolutionFailure.NotIndexed, "Nothing."));

        await harness.AskAsync(39);
        Assert.True(harness.Settings.PrepareReleasesMayUseMeteredIndexes);

        await harness.AskAsync(1);

        Assert.False(harness.Settings.PrepareReleasesMayUseMeteredIndexes);
        harness.Configuration.Verify(
            c => c.SaveApplicationSettingsAsync(harness.Settings), Times.Once);
        harness.Toasts.Verify(
            t => t.PublishNotificationAsync(
                "NZBKing tokens paused",
                It.Is<string>(message => message.Contains("Only 0 of the last 40") && message.Contains("switched off")),
                It.IsAny<string?>(),
                It.IsAny<int?>()),
            Times.Once);
    }

    [Fact]
    public async Task AnIndexThatDidNotAnswerIsNotCountedAgainstItsYield()
    {
        // An empty pool or an outage spent nothing and says nothing about whether our
        // asking works. Counting them once read an empty wallet as bad aim and paused a
        // run that was converting at 58%.
        var harness = new MeteredHarness(
            NzbResolverResult.Failed("NZBKing", NzbResolutionFailure.BudgetExhausted, "No tokens."));

        await harness.AskAsync(200);

        Assert.True(harness.Settings.PrepareReleasesMayUseMeteredIndexes);
        Assert.Equal(200, harness.Resolver.Calls);
    }

    [Fact]
    public async Task AHealthyMeteredIndexIsLeftOn()
    {
        var harness = new MeteredHarness(
            NzbResolverResult.Found("NZBKing", "https://example.test/a.nzb", []));

        await harness.AskAsync(200);

        Assert.True(harness.Settings.PrepareReleasesMayUseMeteredIndexes);
        harness.Toasts.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task WhenTheSettingCannotBeSaved_TheIndexIsStillNotAskedAgain()
    {
        // The switch is what makes the pause last past a restart, but it is not what
        // makes it a pause. If it cannot be written the spending stops all the same.
        var harness = new MeteredHarness(
            NzbResolverResult.Failed("NZBKing", NzbResolutionFailure.NotIndexed, "Nothing."),
            savingFails: true);

        await harness.AskAsync(40);
        var resolution = await harness.Chain.ResolveAsync("token");

        Assert.Equal(40, harness.Resolver.Calls);
        var attempt = resolution.Attempts.Single();
        Assert.Equal(NzbResolutionFailure.NotAsked, attempt.Failure);
        Assert.True(attempt.Metered);
        Assert.Contains("paused", attempt.Detail);
    }

    [Fact]
    public async Task TheFreeIndexIsAskedBeforeTheMeteredOne()
    {
        // The metered index must never be spent on a release a free one already has.
        var free = new StubResolver("Free", 10,
            NzbResolverResult.Found("Free", "https://example.test/a.nzb", []));
        var metered = new StubResolver("Metered", 30,
            NzbResolverResult.Found("Metered", "https://example.test/b.nzb", []));

        var resolution = await Chain(metered, free).ResolveAsync("token");

        Assert.True(resolution.Succeeded);
        Assert.Equal("Free", resolution.ResolvedBy);
        Assert.Equal(1, free.Calls);
        Assert.Equal(0, metered.Calls);
    }

    [Fact]
    public async Task EveryAnswerIsRecordedEvenWhenOneSucceeds()
    {
        var first = new StubResolver("First", 10,
            NzbResolverResult.Failed("First", NzbResolutionFailure.NotIndexed, "nothing"));
        var second = new StubResolver("Second", 20,
            NzbResolverResult.Found("Second", "https://example.test/a.nzb", []));

        var resolution = await Chain(first, second).ResolveAsync("token");

        // "Nothing was found" is not actionable; which index said what is.
        Assert.Equal(2, resolution.Attempts.Count);
        Assert.Equal("First", resolution.Attempts[0].Resolver);
        Assert.Equal(NzbResolutionFailure.NotIndexed, resolution.Attempts[0].Failure);
    }

    [Fact]
    public async Task AnIncompleteOnlyResultIsWorthRetrying()
    {
        // The release exists and may finish propagating, which is a different situation
        // from nothing having it — and needs a different message.
        var resolver = new StubResolver("Index", 10,
            NzbResolverResult.Failed("Index", NzbResolutionFailure.OnlyIncomplete, "missing parts"));

        var resolution = await Chain(resolver).ResolveAsync("token");

        Assert.False(resolution.Succeeded);
        Assert.True(resolution.WorthRetrying);
    }

    [Fact]
    public async Task NothingIndexedAnywhereIsNotWorthRetrying()
    {
        var resolver = new StubResolver("Index", 10,
            NzbResolverResult.Failed("Index", NzbResolutionFailure.NotIndexed, "nothing"));

        var resolution = await Chain(resolver).ResolveAsync("token");

        Assert.False(resolution.WorthRetrying);
    }

    [Fact]
    public async Task AnAbsentSearchStringAsksNobody()
    {
        var resolver = new StubResolver("Index", 10,
            NzbResolverResult.Found("Index", "https://example.test/a.nzb", []));

        var resolution = await Chain(resolver).ResolveAsync(null);

        Assert.False(resolution.Succeeded);
        Assert.Equal(0, resolver.Calls);
        Assert.Equal(NzbResolutionFailure.NothingToResolve, resolution.Attempts[0].Failure);
    }

    [Fact]
    public void IncompleteCandidatesAreRejectedRatherThanDownloaded()
    {
        var candidates = new List<NzbCandidate>
        {
            new("a", "code part one", SizeBytes: 100, Complete: false)
        };

        var result = NzbResolverChain.SelectBest("Index", "code", candidates, id => $"https://example.test/{id}");

        Assert.False(result.Succeeded);
        Assert.Equal(NzbResolutionFailure.OnlyIncomplete, result.Failure);
    }

    [Fact]
    public void TheLargestCompleteCandidateIsChosen()
    {
        // A split release lists its fragments alongside the collection; the collection is
        // the one worth taking.
        var candidates = new List<NzbCandidate>
        {
            new("small", "code part", SizeBytes: 100, Complete: true),
            new("big", "code collection", SizeBytes: 9000, Complete: true),
            new("broken", "code collection", SizeBytes: 99000, Complete: false)
        };

        var result = NzbResolverChain.SelectBest("Index", "code", candidates, id => $"https://example.test/{id}");

        Assert.True(result.Succeeded);
        Assert.Equal("https://example.test/big", result.NzbUrl);
        // And says which of them it took, for whoever has to check the choice.
        Assert.Same(candidates[1], result.Chosen);
    }

    [Fact]
    public void ACandidateWithNoCompletenessFlagIsAllowed()
    {
        // Not every index reports completeness. Absent must mean "did not say", not "no".
        var candidates = new List<NzbCandidate> { new("a", "code thing", SizeBytes: 100) };

        var result = NzbResolverChain.SelectBest("Index", "code", candidates, id => $"https://example.test/{id}");

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void BinsearchCombinesEveryCompletePartIntoOneNzb()
    {
        // Taking a single hit would fetch a fragment of a multi-part release.
        var candidates = new List<NzbCandidate>
        {
            new("aWQx", "part 1", Complete: true),
            new("aWQy", "part 2", Complete: true),
            new("aWQz", "broken", Complete: false)
        };

        var url = BinsearchResolver.BuildNzbUrl(candidates, "the token");

        Assert.Contains("aWQx=on", url);
        Assert.Contains("aWQy=on", url);
        Assert.DoesNotContain("aWQz", url);
        Assert.Contains("q=the%20token", url);
    }

    private const long Megabyte = 1024 * 1024;

    private static NzbResolverResult Holding(string name, params long?[] megabytes) =>
        NzbResolverResult.Found(
            name,
            $"https://example.test/{name}.nzb",
            [.. megabytes.Select((size, index) => new NzbCandidate(
                $"{name}-{index}", "[1/1] - \"token.rar\" yEnc", size * Megabyte, 1, true))]);

    [Fact]
    public async Task APieceOfThePostIsNotTheRelease_AndTheNextIndexIsAsked()
    {
        // A Curse Carved in Bone, 2026-12-06: the post says 478 MB, Binsearch lists one
        // complete 1 MB file under its search string and nothing else. Taken as the
        // release it failed on missing articles; so did four of the five like it.
        var piece = new StubResolver("Binsearch", 20, Holding("Binsearch", 1));
        var whole = new StubResolver("Later", 30, Holding("Later", 545));

        var resolution = await Chain(piece, whole).ResolveAsync("token", statedSizeBytes: 478 * Megabyte);

        Assert.True(resolution.Succeeded);
        Assert.Equal("Later", resolution.ResolvedBy);
        var turnedAway = Assert.Single(resolution.Attempts, attempt => attempt.Resolver == "Binsearch");
        Assert.False(turnedAway.Succeeded);
        Assert.Equal(NzbResolutionFailure.OnlyIncomplete, turnedAway.Failure);
        Assert.Contains("1 MB", turnedAway.Detail);
        Assert.Contains("478 MB", turnedAway.Detail);

        // What it did hold is still shown, so a person can see what was turned away.
        Assert.Single(turnedAway.Candidates!);
    }

    [Fact]
    public async Task APieceIsAllThereIs_SoThePostIsNotReady()
    {
        var piece = new StubResolver("Binsearch", 20, Holding("Binsearch", 20));

        var resolution = await Chain(piece).ResolveAsync("token", statedSizeBytes: 689 * Megabyte);

        Assert.False(resolution.Succeeded);
        Assert.Null(resolution.NzbUrl);
    }

    [Theory]
    [InlineData(552, 552)]  // Breaking Point: the index's figure is the post's own
    [InlineData(465, 532)]  // Tea and Tarot: archives and recovery set, a seventh over
    [InlineData(1126, 600)] // a forum figure rounded up generously is still the release
    public async Task TheWholeReleaseIsTaken(int statedMegabytes, int heldMegabytes)
    {
        var index = new StubResolver("Index", 10, Holding("Index", heldMegabytes));

        var resolution = await Chain(index).ResolveAsync("token", statedSizeBytes: statedMegabytes * Megabyte);

        Assert.True(resolution.Succeeded);
    }

    [Fact]
    public async Task AReleaseListedInPartsIsJudgedAsTheSumOfThem()
    {
        // Binsearch builds one NZB from every part that carries the search string, so
        // five parts of 100 MB are a 500 MB release and not five pieces of one.
        var index = new StubResolver("Binsearch", 20, Holding("Binsearch", 100, 100, 100, 100, 100));

        var resolution = await Chain(index).ResolveAsync("token", statedSizeBytes: 480 * Megabyte);

        Assert.True(resolution.Succeeded);
    }

    [Fact]
    public async Task NothingIsJudgedWithoutBothSizes()
    {
        // A post that states no size, and an index that gives none, are both ordinary.
        // Neither is evidence of anything.
        var small = new StubResolver("Index", 10, Holding("Index", 1));
        Assert.True((await Chain(small).ResolveAsync("token")).Succeeded);

        var unsized = new StubResolver("Index", 10, Holding("Index", [null]));
        Assert.True((await Chain(unsized).ResolveAsync("token", statedSizeBytes: 478 * Megabyte)).Succeeded);
    }

    [Fact]
    public async Task AnIndexThatIsNotInServiceIsNeitherAskedNorListed()
    {
        // One nobody has set up is not one that holds nothing. Written down as that,
        // it would stand against every release that passed while it was switched off.
        var absent = new StubResolver("Own index", 25, Nothing("Own index"), inService: false);
        var free = new StubResolver("Free", 10, Nothing("Free"));
        var chain = Chain(absent, free);

        var resolution = await chain.ResolveAsync("token");

        Assert.Equal(0, absent.Calls);
        Assert.DoesNotContain(resolution.Attempts, attempt => attempt.Resolver == "Own index");
        Assert.Equal(["Free"], chain.IndexNames);
    }
}
