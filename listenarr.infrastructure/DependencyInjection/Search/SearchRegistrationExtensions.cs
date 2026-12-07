/*
 * Listenarr - Audiobook Management System
 * Copyright (C) 2024-2026 Listenarr Contributors
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU Affero General Public License as published
 * by the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 */
using Listenarr.Application.Audiobooks.AutoGrab;
using Listenarr.Application.Search.AbookLink;
using Listenarr.Application.Search.Guards;
using Listenarr.Application.Search.Nzb;
using Listenarr.Application.Search.Usenet;
using Listenarr.Infrastructure.Persistence.Repositories;
using Listenarr.Infrastructure.Search.AbookLink;
using Listenarr.Infrastructure.Search.Providers.AbookLink;
using Listenarr.Infrastructure.Search.Providers.UsenetIndex;
using Listenarr.Infrastructure.Search.Nzb;
using Listenarr.Infrastructure.Search.NzbKing;
using Listenarr.Infrastructure.Search.Usenet;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace Listenarr.Infrastructure.DependencyInjection.Search;

internal static class SearchRegistrationExtensions
{
    public static IServiceCollection AddSearchServices(this IServiceCollection services)
    {
        services.AddScoped<IIndexerSearchProvider, InternetArchiveSearchProvider>();
        services.AddScoped<IIndexerSearchProvider, TorznabNewznabSearchProvider>();
        services.AddScoped<IIndexerSearchProvider, MyAnonamouseSearchProvider>();
        services.AddScoped<IIndexerSearchProvider, AbookLinkSearchProvider>();
        services.AddScoped<IIndexerSearchProvider, UsenetIndexSearchProvider>();
        services.AddScoped<IMyAnonamouseConnectionTester, MyAnonamouseConnectionTester>();
        services.AddScoped<IndexerAdditionalSettingsParser>();
        services.AddScoped<IndexerSearchWorkflow>();
        services.AddScoped<MetadataSourceCatalog>();
        services.AddScoped<SearchFinalDispositionLogger>();
        services.AddScoped<ISearchService, SearchService>();
        return services;
    }

    public static IServiceCollection AddSearchInfrastructure(this IServiceCollection services)
    {
        services.AddScoped<IIndexerRepository, EfIndexerRepository>();
        services.AddScoped<INzbKingLedgerRepository, EfNzbKingLedgerRepository>();
        services.AddScoped<INzbKingTokenBudget, NzbKingTokenBudget>();
        services.AddScoped<NzbKingApiClient>();

        // What stops the spending when it stops working. Singletons because what they
        // hold is the recent past, which a scope per request would forget each time.
        services.AddSingleton<NzbKingOutage>();
        services.AddSingleton<AbookLinkOutage>();
        services.AddSingleton<AbookLinkAvailability>();
        services.AddSingleton<NewAbookForumOutage>();
        services.AddSingleton<NewAbookForumAvailability>();
        services.AddSingleton<MeteredIndexYield>();
        services.AddSingleton<AbookThankYield>();

        // Free indexes first; the metered one is only reached when they have nothing.
        // How long each free index keeps a post. Read from configuration so a figure
        // can be corrected without a build; the defaults are the indexes' own.
        //
        // Bound by hand and not with BindConfiguration, which insists on there being a
        // configuration at all: anything that composes these services without one -
        // every test that builds the container - then fails to construct a resolver,
        // for want of a file whose absence only means "use the defaults". The
        // resolvers ask for a snapshot, which is built afresh for each scope, so a
        // change to the file is still picked up without a restart.
        services.AddOptions<NzbIndexRetentionOptions>()
            .Configure<IServiceProvider>((options, provider) =>
                provider.GetService<IConfiguration>()?.GetSection(NzbIndexRetentionOptions.Section).Bind(options));
        services.AddScoped<INzbResolver, NzbIndexResolver>();
        services.AddScoped<INzbResolver, BinsearchResolver>();
        services.AddScoped<INzbResolver, NzbKingResolver>();
        services.AddScoped<INzbResolver, UsenetIndexResolver>();
        services.AddScoped<INzbResolverChain, NzbResolverChain>();

        // The index read from the operator's own news server. Singletons throughout:
        // the worker that fills it lives as long as the process, and what it has
        // learned - the settings, how far the read has got - is one truth for all.
        services.AddSingleton<LegacyNewsServerFile>();
        services.AddSingleton<INewsServerSettingsStore, IndexerNewsServerSettingsStore>();
        services.AddSingleton<INewsServer, NntpNewsServer>();
        services.AddSingleton<IUsenetIndexStore, SqliteUsenetIndexStore>();
        services.AddSingleton<UsenetIndexActivity>();
        services.AddSingleton<UsenetIndexReader>();
        services.AddSingleton<UsenetIndexSearch>();
        services.AddSingleton<UsenetIndexProbe>();
        services.AddSingleton<UsenetIndexNzbSource>();
        services.AddSingleton<IDownloadClientNewsServerSource, NzbgetNewsServerSource>();
        services.AddSingleton<UsenetIndexService>();

        services.AddScoped<AbookLinkClient>();
        // Its own client: the session cookie is issued on the login redirect, and a
        // client that follows redirects discards those headers before they can be read.
        services.AddHttpClient<AbookLinkSession>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                AutomaticDecompression = System.Net.DecompressionMethods.All,
                UseProxy = false
            });
        services.AddScoped<IAbookLinkBrowser, AbookLinkBrowser>();

        // The two forums, each under its own key, so a caller names the one it wants
        // and gets that one's reader. Which is asked for what is IAbookSiteRouting's.
        services.AddKeyedScoped<IAbookForum>(
            AbookSite.Old, (provider, _) => provider.GetRequiredService<IAbookLinkBrowser>());
        services.AddKeyedScoped<IAbookForum, FlarumAbookForum>(AbookSite.New);
        services.AddScoped<IAbookForums, AbookForums>();

        // The new forum's requests. One session for the process: the token is shared,
        // and so is the memory of a sign-in the forum refused.
        services.AddSingleton<FlarumSession>();
        services.AddHttpClient<FlarumAbookClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                AutomaticDecompression = System.Net.DecompressionMethods.All,
                UseProxy = false
            });

        // What differs between the forums when a release is fetched - opening the post
        // and pressing thank - under the same keys as the readers.
        services.AddKeyedScoped<IAbookReleaseGate, SmfReleaseGate>(AbookSite.Old);
        services.AddKeyedScoped<IAbookReleaseGate, FlarumReleaseGate>(AbookSite.New);
        services.AddScoped<IAbookReleaseGates, AbookReleaseGates>();

        // Which forum is asked for what: an AbookRouting section in appsettings.json,
        // read each time it is asked.
        services.AddSingleton<IAbookSiteRouting, AbookSiteRouting>();
        services.AddScoped<IAbookThankBudget, AbookThankBudget>();
        services.AddScoped<IAutoGrabBackfillService, AutoGrabBackfillService>();
        services.AddScoped<IAbookGrabResolver, AbookGrabResolver>();
        services.AddScoped<AbookDownloadDispatcher>();
        services.AddScoped<IAbookGrabDispatcher, AbookGrabDispatcher>();
        services.TryAddSingleton(TimeProvider.System);
        return services;
    }
}
