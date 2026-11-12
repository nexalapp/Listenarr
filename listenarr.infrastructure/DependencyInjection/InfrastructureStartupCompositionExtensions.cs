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

using Listenarr.Domain.Common;
using Listenarr.Infrastructure.Persistence;
using Listenarr.Infrastructure.Persistence.Repositories;
using Listenarr.Infrastructure.Configuration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Listenarr.Infrastructure.HostedServices;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Serilog;

namespace Listenarr.Infrastructure.DependencyInjection;

public static class InfrastructureStartupCompositionExtensions
{
    public static IServiceCollection AddListenarrInfrastructureComposition(
        this IServiceCollection services,
        IConfiguration configuration,
        IWebHostEnvironment environment)
    {
        services.AddListenarrHttpClients(configuration);

        var sqliteDbPath = ResolveSqliteDbPath(configuration, environment);
        Log.Logger.Information("[Startup] Resolved SQLite DB path: {SqliteDbPath}", sqliteDbPath);

        services.AddListenarrAdapters(configuration);
        services.AddListenarrInfrastructure(options =>
            options.UseSqlite($"Data Source={sqliteDbPath}", sqliteOptions =>
                sqliteOptions.MigrationsAssembly(typeof(QualityProfileRepository).Assembly.GetName().Name)),
            environment.ContentRootPath);
        services.AddListenarrAppServices(configuration);
        services.AddListenarrHostedWorkers(configuration);
        services.AddListenarrExternalRequests(configuration);
        services.AddScoped<IDownloadHistoryService, DownloadHistoryService>();

        return services;
    }

    public static void ApplyListenarrDatabaseMigrations(this IServiceProvider serviceProvider)
    {
        try
        {
            Log.Logger.Information("[Startup] Applying EF Core migrations at startup");
            using var migrateScope = serviceProvider.CreateScope();
            var factory = migrateScope.ServiceProvider.GetRequiredService<IDbContextFactory<ListenArrDbContext>>();
            using var ctx = factory.CreateDbContext();
            var repairedLegacyData =
                ListenarrDatabaseMigrationPreflight.RepairLegacyData(ctx);
            if (repairedLegacyData.DefaultRootsNormalized > 0)
            {
                Log.Logger.Warning(
                    "[Startup] Normalized {Count} duplicate default root folder row(s) before applying the single-default constraint",
                    repairedLegacyData.DefaultRootsNormalized);
            }

            ctx.Database.Migrate();
            var repairedPostMigrationData =
                ListenarrDatabaseMigrationPreflight.RepairPostMigrationData(ctx);
            if (repairedPostMigrationData.MoveJobsRepaired > 0)
            {
                Log.Logger.Warning(
                    "[Startup] Normalized {Count} legacy move job row(s) after applying durable move migrations",
                    repairedPostMigrationData.MoveJobsRepaired);
            }
            if (repairedPostMigrationData.AuditVerdictsRenamed > 0)
            {
                Log.Logger.Warning(
                    "[Startup] Renamed {Count} audio audit verdict(s) written under a name this build no longer knows",
                    repairedPostMigrationData.AuditVerdictsRenamed);
            }
            if (repairedPostMigrationData.FailureReasonsClassified > 0)
            {
                Log.Logger.Information(
                    "[Startup] Named the reason for {Count} download(s) recorded as failed before the reason was kept",
                    repairedPostMigrationData.FailureReasonsClassified);
            }
            if (repairedPostMigrationData.RetiredNzbKingKeysRestored > 0)
            {
                Log.Logger.Warning(
                    "[Startup] Returned {Count} NZBKing key(s) to the pool that an earlier build retired on a 429; "
                    + "a refusal now corrects the balance estimate instead of writing the key off",
                    repairedPostMigrationData.RetiredNzbKingKeysRestored);
            }
            Log.Logger.Information("[Startup] EF Core migrations applied successfully");
        }
        catch (Exception ex) when (ex is not OperationCanceledException && ex is not OutOfMemoryException && ex is not StackOverflowException)
        {
            Log.Logger.Error(ex, "[Startup] Failed to apply EF Core migrations at startup. Listenarr cannot start safely with an unknown database schema.");
            throw;
        }
    }

    private static IServiceCollection AddListenarrHostedWorkers(this IServiceCollection services, IConfiguration configuration)
    {
        var disableHostedServices =
            configuration.GetValue<bool>("Listenarr:DisableHostedServices") ||
            string.Equals(Environment.GetEnvironmentVariable("LISTENARR_DISABLE_HOSTED_SERVICES"), "true", StringComparison.OrdinalIgnoreCase);

        if (disableHostedServices)
        {
            Log.Logger.Warning("[Startup] Hosted/background services are disabled by configuration override");
        }
        else
        {
            Log.Logger.Information("[Startup] Hosted/background services are enabled");
        }

        services.AddSingleton<IUnmatchedScanQueueService, UnmatchedScanQueueService>();

        // Outside the switch, because the two registries are read by things that run
        // whether or not the background loops do. The reconciliation below is one: it
        // announces that the library has been read, which is what releases the loops'
        // startup wait, and it is registered unconditionally. Registered inside
        // AddFeatureWorkers alone, it could not be constructed with the loops turned off
        // and the host threw on every request - which is what the API tests were doing.
        services.TryAddSingleton<IWorkerScheduleRegistry, WorkerScheduleRegistry>();
        services.TryAddSingleton<ILaneRegistry, LaneRegistry>();
        services.TryAddSingleton<
            Listenarr.Application.Common.Contracts.ICheckProgress,
            Listenarr.Infrastructure.Library.Suggestions.Workers.CheckProgress>();
        services.AddHostedService<LibraryFilesystemStartupReconciliationService>();

        if (!disableHostedServices)
        {
            services.AddListenarrHostedServices(configuration);
        }

        services.AddHostedService<StartupDbNormalizer>();
        return services;
    }

    private static IServiceCollection AddListenarrExternalRequests(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<ExternalRequestOptions>()
            .Bind(configuration.GetSection("ExternalRequests"))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<ExternalRequestOptions>, ExternalRequestOptionsValidator>();

        return services;
    }

    private static string ResolveSqliteDbPath(IConfiguration configuration, IWebHostEnvironment environment)
    {
        var sqliteDbPathOverride = configuration["Listenarr:SqliteDbPath"];
        var sqliteDbPath = string.IsNullOrWhiteSpace(sqliteDbPathOverride)
            ? Path.Join(environment.ContentRootPath, "config", "database", "listenarr.db")
            : (Path.IsPathRooted(sqliteDbPathOverride)
                ? sqliteDbPathOverride
                : Path.Join(environment.ContentRootPath, sqliteDbPathOverride));

        if (environment.IsEnvironment("Test"))
        {
            var repoDbPath = Path.GetFullPath(Path.Join(environment.ContentRootPath, "config", "database", "listenarr.db"));
            var resolvedSqlitePath = Path.GetFullPath(sqliteDbPath);
            if (FileUtils.AreFilesystemPathsEquivalentForCurrentOs(resolvedSqlitePath, repoDbPath))
            {
                sqliteDbPath = Path.Join(Path.GetTempPath(), "listenarr-tests", "program-main", $"listenarr-{Guid.NewGuid():N}.db");
                Log.Logger.Warning("[Startup] Test environment attempted to use repo sqlite path; forcing isolated test DB path: {SqliteDbPath}", sqliteDbPath);
            }
        }

        var sqliteDbDir = Path.GetDirectoryName(sqliteDbPath);
        if (!string.IsNullOrEmpty(sqliteDbDir) && !Directory.Exists(sqliteDbDir))
        {
            Directory.CreateDirectory(sqliteDbDir);
        }

        return sqliteDbPath;
    }
}
