using System.Text.Json;

namespace Listenarr.Api.Features.Library;

public sealed partial class LibraryMetadataRescanWorkflow
{
    private async Task<MetadataRescanApplyResult> ApplyMetadataRescanResultAsync(
        int audiobookId,
        AudibleBookMetadata metadata,
        string expectedMetadataState,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var scope = _scopeFactory.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IAudiobookRepository>();
        var audiobook = await repository.GetByIdAsync(audiobookId);
        cancellationToken.ThrowIfCancellationRequested();
        if (audiobook == null)
        {
            return new MetadataRescanApplyResult(MetadataRescanApplyStatus.NotFound);
        }

        if (!string.Equals(
                CreateMetadataStateFingerprint(audiobook),
                expectedMetadataState,
                StringComparison.Ordinal))
        {
            return new MetadataRescanApplyResult(MetadataRescanApplyStatus.Conflict);
        }

        var taggedBefore = TaggedFields.Fingerprint(audiobook);
        var legacyIdentifierFieldsTouched = ApplyMetadataRescanPatch(audiobook, metadata);

        // The cover is set here rather than in the patch, because publishing it into library
        // storage is a second step that happens after the record is saved. Its lock has to
        // be checked in both places or the download would run and then overwrite the URL a
        // moment after the patch declined to.
        var coverLocked = LockableFields.AsSet(audiobook.LockedFields).Contains(LockableFields.Cover);
        var fallbackImageUrl = audiobook.ImageUrl;
        if (!coverLocked && !string.IsNullOrWhiteSpace(metadata.ImageUrl))
        {
            fallbackImageUrl = metadata.ImageUrl;
            audiobook.ImageUrl = fallbackImageUrl;
        }

        if (legacyIdentifierFieldsTouched)
        {
            AudiobookIdentifierMapper.SyncImportedIdentifiersFromLegacyFields(audiobook);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!await repository.UpdateAsync(audiobook))
        {
            return new MetadataRescanApplyResult(
                MetadataRescanApplyStatus.NotFound);
        }

        var retag = scope.ServiceProvider.GetService<IRetagOnEdit>();
        if (retag != null)
        {
            await retag.QueueIfChangedAsync(
                audiobookId,
                taggedBefore,
                TaggedFields.Fingerprint(audiobook),
                "metadata rescan",
                CancellationToken.None);
        }

        if (!coverLocked && !string.IsNullOrWhiteSpace(metadata.ImageUrl))
        {
            var publishedImageUrl =
                await MoveMetadataImageToLibraryStorageAsync(
                    audiobook,
                    metadata.ImageUrl);
            if (!string.IsNullOrWhiteSpace(publishedImageUrl)
                && !string.Equals(
                    publishedImageUrl,
                    fallbackImageUrl,
                    StringComparison.Ordinal))
            {
                if (await repository.TryUpdateImageUrlAsync(
                        audiobook.Id,
                        fallbackImageUrl,
                        publishedImageUrl,
                        CancellationToken.None))
                {
                    audiobook.ImageUrl = publishedImageUrl;
                }
                else
                {
                    _logger.LogWarning(
                        "Metadata rescan committed for audiobook {AudiobookId}, but its published image URL could not be enrolled because the stored value changed",
                        audiobook.Id);
                }
            }
        }

        return new MetadataRescanApplyResult(
            MetadataRescanApplyStatus.Applied,
            audiobook);
    }

    private static string CreateMetadataStateFingerprint(Audiobook audiobook) =>
        JsonSerializer.Serialize(new
        {
            audiobook.Title,
            audiobook.Subtitle,
            audiobook.PublishYear,
            audiobook.PublishedDate,
            audiobook.Description,
            audiobook.Publisher,
            audiobook.Language,
            audiobook.Runtime,
            audiobook.Version,
            audiobook.Series,
            audiobook.SeriesNumber,
            audiobook.Authors,
            audiobook.Narrators,
            audiobook.Genres,
            audiobook.Isbn,
            audiobook.Asin,
            audiobook.OpenLibraryId,
            audiobook.ImageUrl,
            SeriesMemberships = audiobook.SeriesMemberships?
                .OrderBy(membership => membership.Id)
                .Select(membership => new
                {
                    membership.Id,
                    membership.SeriesName,
                    membership.SeriesAsin,
                    membership.SeriesNumber,
                    membership.IsPrimary,
                    membership.SortOrder
                }),
            ExternalIdentifiers = audiobook.ExternalIdentifiers?
                .OrderBy(identifier => identifier.Id)
                .Select(identifier => new
                {
                    identifier.Id,
                    identifier.Type,
                    identifier.ValueRaw,
                    identifier.ValueNormalized,
                    identifier.Region,
                    identifier.IsPrimary,
                    identifier.Source
                })
        });

    private enum MetadataRescanApplyStatus
    {
        Applied,
        NotFound,
        Conflict
    }

    private sealed record MetadataRescanApplyResult(
        MetadataRescanApplyStatus Status,
        Audiobook? Audiobook = null);
}
