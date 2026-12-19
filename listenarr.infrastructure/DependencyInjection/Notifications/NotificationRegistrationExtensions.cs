/*
 * Listenarr - Audiobook Management System
 * Copyright (C) 2024-2026 Listenarr Contributors
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU Affero General Public License as published
 * by the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 */

using Listenarr.Infrastructure.Notifications.MediaServers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Listenarr.Infrastructure.DependencyInjection.Notifications;

internal static class NotificationRegistrationExtensions
{
    public static IServiceCollection AddNotificationAndRealtimeServices(this IServiceCollection services)
    {
        services.AddHttpClient<NotificationService>();
        services.AddScoped<NotificationService>(provider =>
            ActivatorUtilities.CreateInstance<NotificationService>(provider));
        services.AddScoped<INotificationService>(provider =>
            provider.GetRequiredService<NotificationService>());
        services.AddSingleton<INotificationPayloadBuilder, NotificationPayloadBuilderAdapter>();
        services.AddSingleton<IDiscordBotService, DiscordBotService>();
        services.AddSingleton<IToastService, ToastService>();
        services.AddSingleton<IHubBroadcaster, SignalRHubBroadcaster>();
        services.AddSingleton<IRealtimeClientRegistry, SignalRClientRegistry>();
        services.AddHttpContextAccessor();

        // Plex is told when a book's files change. The queue is always present, so the
        // jobs that ask need no switch; the worker that sends is a hosted service.
        services.AddHttpClient<PlexClient>(client => client.Timeout = TimeSpan.FromSeconds(30));
        services.TryAddSingleton<MediaServerRefreshQueue>();
        services.TryAddSingleton<IMediaServerRefreshQueue>(provider => provider.GetRequiredService<MediaServerRefreshQueue>());
        services.AddScoped<PlexBookRefresher>();
        services.AddScoped<IMediaServerConnectionTester, PlexConnectionTester>();
        return services;
    }
}
