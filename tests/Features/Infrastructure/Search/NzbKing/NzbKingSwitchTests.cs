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
using System.Net;
using Listenarr.Application.Search.Guards;
using Listenarr.Application.Search.Nzb;
using Listenarr.Infrastructure.Search.Nzb;
using Listenarr.Infrastructure.Search.NzbKing;
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Infrastructure.Search.NzbKing;

/// <summary>
/// "Off" has to mean that nothing is sent. The setting that keeps background work from
/// spending NZBKing's tokens never stopped a grab made by hand, so with the site offline
/// requests went on reaching it; this one is asked by the class every request goes through.
/// </summary>
[Trait("Name", "NzbKingSwitchTests")]
[Trait("Category", "NzbResolvers")]
public sealed class NzbKingSwitchTests : BaseTests
{
    private readonly ApplicationSettings _settings = new() { PrepareReleasesMayUseMeteredIndexes = true };
    private readonly List<string> _requested = [];
    private readonly Mock<INzbKingTokenBudget> _budget = new(MockBehavior.Strict);
    private readonly Mock<IIndexerRepository> _indexers = new(MockBehavior.Strict);

    private NzbKingApiClient Client()
    {
        var handler = new DelegatingHandlerMock((request, _) =>
        {
            _requested.Add(request.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });
        var configuration = new Mock<IConfigurationService>();
        configuration.Setup(c => c.GetApplicationSettingsAsync()).ReturnsAsync(_settings);

        return new NzbKingApiClient(
            new HttpClient(handler),
            _budget.Object,
            new NzbKingOutage(),
            configuration.Object,
            Mock.Of<IToastService>(),
            TimeProvider.System,
            NullLogger<NzbKingApiClient>.Instance);
    }

    [Fact]
    public async Task SwitchedOff_ASearchSendsNothing_AndChargesNoKey()
    {
        _settings.NzbKingEnabled = false;
        var client = Client();

        var one = await client.SearchAsync("key", "code", NzbKingAccessPurpose.Keepalive);
        var pool = await client.SearchFromPoolAsync(["key", "other"], "code", NzbKingAccessPurpose.Grab);

        Assert.False(one.Succeeded);
        Assert.False(pool.Succeeded);
        Assert.Equal(NzbKingApiClient.SwitchedOffReason, one.Reason);
        Assert.Equal(NzbKingApiClient.SwitchedOffReason, pool.Reason);
        Assert.Empty(_requested);

        // The budget is strict and has no setup: asking it for a lease would have thrown.
        // Nothing was recorded against a key, because nothing was asked of one.
        _budget.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task SwitchedOff_TheResolverSaysItWasNotAsked_WithoutReadingAKey()
    {
        _settings.NzbKingEnabled = false;
        var resolver = new NzbKingResolver(Client(), _indexers.Object);

        var result = await resolver.ResolveAsync("abook.link - fm8lssqHWLW7Bownef");

        // Not "nothing here": the release stays waiting on this index, which may hold it.
        Assert.False(result.Succeeded);
        Assert.Equal(NzbResolutionFailure.NotAsked, result.Failure);
        Assert.False(result.Asked);
        Assert.Contains("switched off", result.Detail);
        Assert.Empty(_requested);
        _indexers.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ItIsOnUnlessSomeoneTurnedItOff()
    {
        Assert.True(new ApplicationSettings().NzbKingEnabled);
        Assert.False(await Client().IsSwitchedOffAsync());
    }
}
