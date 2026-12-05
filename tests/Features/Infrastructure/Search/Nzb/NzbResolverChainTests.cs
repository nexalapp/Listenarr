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
        string name, int order, NzbResolverResult result, bool metered = false) : INzbResolver
    {
        public string Name => name;
        public int Order => order;
        public bool IsMetered => metered;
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
}
