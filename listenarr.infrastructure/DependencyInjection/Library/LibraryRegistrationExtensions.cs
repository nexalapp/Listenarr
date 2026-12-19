/*
 * Listenarr - Audiobook Management System
 * Copyright (C) 2024-2026 Listenarr Contributors
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU Affero General Public License as published
 * by the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 */
using Listenarr.Application.Audiobooks.Covers;
using Listenarr.Application.Audiobooks.Audit;
using Listenarr.Application.Audiobooks.Authors;
using Listenarr.Application.Audiobooks.Repair;
using Listenarr.Infrastructure.Library.Repair;
using Listenarr.Application.Audiobooks.Chapters;
using Listenarr.Application.Audiobooks.Transcription;
using Listenarr.Infrastructure.Ffmpeg.Analysis;
using Listenarr.Infrastructure.Library.Transcription;
using Listenarr.Application.Audiobooks.AutoGrab;
using Listenarr.Application.Audiobooks.Suggestions;
using Listenarr.Infrastructure.Library.Suggestions;
using Listenarr.Application.Audiobooks.Discover;
using Listenarr.Infrastructure.Library.Discover;
using Listenarr.Application.Audiobooks.Deletion;
using Listenarr.Application.Audiobooks.RootFolders;
using Listenarr.Infrastructure.Library.Realtime;
using Listenarr.Infrastructure.Persistence;
using Listenarr.Infrastructure.Persistence.Repositories;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using Listenarr.Application.Audiobooks.Editions;

namespace Listenarr.Infrastructure.DependencyInjection.Library;

internal static class LibraryRegistrationExtensions
{
    public static IServiceCollection AddLibraryServices(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IFilesystemMutationCoordinator, FilesystemMutationCoordinator>();
        services.AddSingleton<ILibraryRootMarkerStore, LibraryRootMarkerStore>();
        services.AddSingleton<IDirectoryObjectIdentityResolver, DirectoryObjectIdentityResolver>();
        services.AddSingleton<IRootFolderStorageHealthResolver, RootFolderStorageHealthResolver>();
        services.AddSingleton<LibraryDirectoryOwnershipBoundaryAuthorizer>();
        services.AddSingleton<IAudiobookOperationCoordinator, AudiobookOperationCoordinator>();
        services.AddSingleton<IAudiobookUpdatePublisher, AudiobookUpdatePublisher>();
        services.AddSingleton<IRootFolderRelocationService, RootFolderRelocationService>();
        services.AddSingleton<IMoveCleanupBoundaryResolver, MoveCleanupBoundaryResolver>();
        services.AddSingleton<ILibraryDirectoryOwnershipStore, EfLibraryDirectoryOwnershipStore>();
        services.AddSingleton<IAudiobookDeletionIntentProbe, AudiobookDeletionIntentProbe>();
        services.AddSingleton<IFileRegistrationRecoveryProbe, FileRegistrationRecoveryProbe>();
        services.AddSingleton<IFileRenameRecoveryProbe, FileRenameRecoveryProbe>();
        services.AddSingleton<IMoveQueueService, MoveQueueService>();
        services.AddScoped<IAudiobookDeletionCommitService, AudiobookDeletionCommitService>();
        services.AddScoped<IAudiobookDeletionIntentStore, AudiobookDeletionIntentStore>();
        services.AddScoped<IAudiobookDeletionIntentReconciler, AudiobookDeletionIntentReconciler>();
        services.AddScoped<IRootFolderStorageConfirmationService, RootFolderStorageConfirmationService>();
        services.AddScoped<IAudiobookFilePathIdentityResolver, AudiobookFilePathIdentityResolver>();
        services.AddScoped<IFileRenameCommitStore, FileRenameCommitStore>();
        services.AddScoped<IFileRegistrationRecoveryService, FileRegistrationRecoveryService>();
        services.AddScoped<CompatibilityFilePublicationRecoveryService>();
        services.AddScoped<ICompatibilityFilePublicationRecoveryService>(provider =>
            provider.GetRequiredService<CompatibilityFilePublicationRecoveryService>());
        services.AddScoped<IFileRenameRecoveryReconciler, FileRenameRecoveryReconciler>();
        services.AddScoped<IAudiobookFileIdentityReconciler, AudiobookFileIdentityReconciler>();
        services.AddScoped<IRootFolderObjectIdentityReconciler, RootFolderObjectIdentityReconciler>();
        services.AddScoped<ILibraryDirectoryOwnershipReconciler, LibraryDirectoryOwnershipReconciler>();
        services.AddScoped<IAudiobookFileService, AudiobookFileService>();
        services.AddScoped<IScanPathAuthorizationService, ScanPathAuthorizationService>();
        services.AddScoped<IAudiobookScanService, AudiobookScanService>();
        services.AddScoped<MoveSourceManifestService>();
        services.AddScoped<IMoveSourceManifestService>(serviceProvider =>
            serviceProvider.GetRequiredService<MoveSourceManifestService>());
        services.AddScoped<IMoveSourcePlanService>(serviceProvider =>
            serviceProvider.GetRequiredService<MoveSourceManifestService>());
        services.AddScoped<IAuthorCatalogService, AuthorCatalogService>();
        services.AddScoped<IEmbeddedFileMetadataService, EmbeddedFileMetadataService>();
        services.AddSingleton<IEmbeddedCoverExtractor, TagLibEmbeddedCoverExtractor>();
        services.AddScoped<ISeriesCatalogService, SeriesCatalogService>();
        services.AddScoped<ISuggestionService, SuggestionService>();
        services.AddScoped<ISuggestionReleaseRepository, EfSuggestionReleaseRepository>();
        services.AddScoped<IReleaseIndexAskRepository, EfReleaseIndexAskRepository>();
        services.AddScoped<IReleaseIndexCoverageService, ReleaseIndexCoverageService>();
        services.AddScoped<ISuggestionReleaseService, SuggestionReleaseService>();
        services.AddScoped<IAutoGrabService, AutoGrabService>();
        // One process, one measurement: the runners that serve books and the page that
        // projects from them have to be looking at the same figure.
        services.AddSingleton<IGrabQueuePace, GrabQueuePace>();
        services.AddScoped<IReleasePreparationService, ReleasePreparationService>();
        services.AddScoped<AuthorAliasApplyService>();
        services.AddSingleton<ISuggestionRefreshService, SuggestionRefreshService>();

        // Discovery: the Suggested page's two outward-looking tabs. One reader per
        // source, resolved by name; the refresher is a singleton because it holds the
        // progress the page polls, and it opens its own scope for every unit of work.
        services.AddScoped<IDiscoverRepository, EfDiscoverRepository>();
        services.AddScoped<IDiscoverSourceReader, AudibleChartsReader>();
        services.AddScoped<IDiscoverSourceReader, AbookBoardsReader>();
        services.AddScoped<IDiscoverSourceReader, UsenetIndexDiscoverReader>();
        services.AddScoped<IDiscoverMetadataResolver, AudibleDiscoverMetadataResolver>();
        services.AddSingleton<DiscoverSectionCatalogCache>();
        services.AddSingleton<IDiscoverRefreshService, DiscoverRefreshService>();
        services.AddScoped<IDiscoverService, DiscoverService>();
        services.AddScoped<ILibraryDestinationMutationGuard, LibraryDestinationMutationGuard>();
        services.AddScoped<ILibraryAddService, LibraryAddService>();
        services.AddScoped<IAudiobookFilesystemDeleteService, AudiobookFilesystemDeleteService>();
        services.AddScoped<ILibraryListService, LibraryListService>();
        services.AddScoped<IAuthorMonitoringService, AuthorMonitoringService>();
        services.AddScoped<ISeriesMonitoringService, SeriesMonitoringService>();
        services.AddScoped<IFileNamingService, FileNamingService>();

        // The one place a tag value is decided, for both tag writing and conversion.
        // Scoped because it holds the naming service, which holds a DbContext-backed
        // configuration service.
        services.AddScoped<AudiobookTagPlanner>();
        services.AddScoped<ITagPreviewService, TagPreviewService>();
        services.AddScoped<IRenameService, RenameService>();
        services.AddScoped<IQualityProfileService, QualityProfileService>();
        return services;
    }

    public static IServiceCollection AddLibraryInfrastructure(this IServiceCollection services)
    {
        services.AddScoped<IAudiobookRepository, AudiobookRepository>();
        services.AddScoped<ILibraryAddCommitStore, EfLibraryAddCommitStore>();
        services.AddScoped<IQualityProfileRepository, QualityProfileRepository>();
        services.AddScoped<IAudiobookFileRepository, EfAudiobookFileRepository>();
        services.AddScoped<IMoveJobRepository, EfMoveJobRepository>();
        services.AddScoped<IConversionJobRepository, EfConversionJobRepository>();

        // Scoped, because both hold a DbContext through the repository. The conversion
        // worker is a singleton and resolves them from a per-job scope rather than
        // capturing them.
        services.AddScoped<IConversionQueueService, ConversionQueueService>();
        services.AddScoped<IAudiobookConverter, FfmpegAudiobookConverter>();
        services.AddScoped<ITagJobRepository, EfTagJobRepository>();
        services.AddScoped<ITagQueueService, TagQueueService>();
        services.AddScoped<IRetagOnEdit, RetagOnEdit>();
        services.AddScoped<IAbookCoverService, AbookCoverService>();
        services.AddScoped<FfprobeTagReader>();
        services.AddScoped<IAudiobookTagWriter, M4bTagWriter>();
        // The tag table's cache is a singleton because it outlives a request by design:
        // the point of it is that the second load of a several-hundred-file library does
        // not spawn a probe per file. The service that fills it stays scoped, because it
        // reads through the repository.
        services.AddSingleton<LibraryTagCache>();
        services.AddScoped<ILibraryTagCacheStore, EfLibraryTagCacheStore>();
        services.AddScoped<ILibraryTagIndexService, LibraryTagIndexService>();
        // Chapter repair rides the tag queue: same job table, same publication path.
        services.AddScoped<IChapterAtomRecovery, ChapterAtomRecovery>();
        services.AddScoped<IChapterRewriter, FfmpegChapterRewriter>();
        services.AddScoped<IChapterRepairService, ChapterRepairService>();
        services.AddScoped<ISilenceDetector, FfmpegSilenceDetector>();
        // The loaded whisper model is the expensive part, so the transcriber outlives a
        // request; what it has heard is remembered for the same reason.
        services.AddSingleton<WhisperTranscriber>();
        services.AddSingleton<ITranscriber>(provider => provider.GetRequiredService<WhisperTranscriber>());
        services.AddSingleton<TranscriptCache>();
        services.AddScoped<IAudioAuditService, AudioAuditService>();
        services.AddScoped<IAudioSampleReader, FfmpegAudioSampler>();
        services.AddScoped<IAudioQualityService, AudioQualityService>();
        // The enhancer is a singleton for the same reason the transcriber is: its state
        // (the provisioning task, the install's standing) is per process, and the gate
        // exists precisely to be the only one.
        services.AddSingleton<ResembleAudioEnhancer>();
        services.AddSingleton<IEnhancerWorkerBroker, EnhancerWorkerBroker>();
        services.AddSingleton<IAudioEnhancer, GpuFirstAudioEnhancer>();
        services.AddSingleton<EnhancerGate>();
        services.AddSingleton<IRepairPreviewService, RepairPreviewService>();
        services.AddScoped<IRepairCheckpointRepository, EfRepairCheckpointRepository>();
        services.AddScoped<IEditionCheckService, EditionCheckService>();
        services.AddScoped<IMonitoredAuthorRepository, EfMonitoredAuthorRepository>();
        services.AddScoped<IMonitoredSeriesRepository, EfMonitoredSeriesRepository>();
        services.AddScoped<IRootFolderRepository, EfRootFolderRepository>();
        return services;
    }
}
