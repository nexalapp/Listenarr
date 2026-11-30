using Microsoft.AspNetCore.Mvc;

namespace Listenarr.Api.Features.Library;

public sealed partial class LibraryUpdateWorkflow
{
    private async Task<IActionResult> ApplyMetadataUpdatesAsync(
        int id,
        AudiobookUpdateRequest request,
        bool basePathRewritten,
        bool suppressStaleImageUrl,
        bool metadataUpdateRequested,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var scope = _scopeFactory.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IAudiobookRepository>();
        var existingAudiobook = await repository.GetByIdAsync(id);
        cancellationToken.ThrowIfCancellationRequested();
        if (existingAudiobook == null)
        {
            return new NotFoundObjectResult(new { message = "Audiobook not found" });
        }

        // Resolved before anything is assigned: an auto-lock is decided by comparing the
        // request against what is still stored, and one field of the comparison disappears
        // the moment the assignments below run.
        existingAudiobook.LockedFields = ResolveLockedFields(
            existingAudiobook,
            request,
            suppressStaleImageUrl);

        var legacyIdentifierFieldsTouched = false;
        if (request.Title != null) existingAudiobook.Title = request.Title;
        if (request.Subtitle != null) existingAudiobook.Subtitle = request.Subtitle;
        if (request.Authors != null) existingAudiobook.Authors = request.Authors;
        if (request.ImageUrl != null && !suppressStaleImageUrl)
        {
            existingAudiobook.ImageUrl = request.ImageUrl;
        }
        if (request.PublishYear != null) existingAudiobook.PublishYear = request.PublishYear;
        if (request.PublishedDate != null) existingAudiobook.PublishedDate = request.PublishedDate;
        if (request.Description != null) existingAudiobook.Description = request.Description;
        if (request.Genres != null) existingAudiobook.Genres = request.Genres;
        if (request.Tags != null) existingAudiobook.Tags = request.Tags;
        if (request.Narrators != null) existingAudiobook.Narrators = request.Narrators;
        if (request.Isbn != null)
        {
            existingAudiobook.Isbn = request.Isbn;
            legacyIdentifierFieldsTouched = true;
        }

        if (request.Asin != null)
        {
            existingAudiobook.Asin = request.Asin;
            legacyIdentifierFieldsTouched = true;
        }

        if (request.OpenLibraryId != null)
        {
            existingAudiobook.OpenLibraryId = request.OpenLibraryId;
            legacyIdentifierFieldsTouched = true;
        }

        if (request.Publisher != null) existingAudiobook.Publisher = request.Publisher;
        if (request.Language != null) existingAudiobook.Language = request.Language;
        if (request.Runtime != null) existingAudiobook.Runtime = request.Runtime;
        if (request.Edition != null) existingAudiobook.Edition = request.Edition;
        if (request.Version != null) existingAudiobook.Version = request.Version;

        ApplySeriesMembershipUpdates(existingAudiobook, request);

        if (request.Explicit.HasValue) existingAudiobook.Explicit = request.Explicit.Value;
        if (request.Abridged.HasValue) existingAudiobook.Abridged = request.Abridged.Value;
        if (request.Monitored.HasValue) existingAudiobook.Monitored = request.Monitored.Value;

        if (!basePathRewritten && request.FilePath != null) existingAudiobook.FilePath = request.FilePath;
        if (request.FileSize.HasValue) existingAudiobook.FileSize = request.FileSize;
        if (request.Quality != null) existingAudiobook.Quality = request.Quality;

        await ApplyQualityProfileAsync(
            existingAudiobook,
            request,
            cancellationToken);

        if (legacyIdentifierFieldsTouched)
        {
            AudiobookIdentifierMapper.SyncImportedIdentifiersFromLegacyFields(existingAudiobook);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (metadataUpdateRequested
            && !await repository.UpdateAsync(existingAudiobook))
        {
            return new NotFoundObjectResult(new
            {
                message = "Audiobook not found"
            });
        }

        _logger.LogInformation(
            "Updated audiobook '{Title}' (ID: {Id})",
            LogRedaction.SanitizeText(existingAudiobook.Title),
            id);

        if (metadataUpdateRequested)
        {
            RefreshHealthFactsInBackground(id);
        }

        return new OkObjectResult(new
        {
            message = "Audiobook updated successfully",
            audiobook = existingAudiobook
        });
    }

    /// <summary>
    /// A record edit changes what a tag write would write and what the renamer would
    /// name, so the stored health facts for this book are stale the moment the save
    /// lands. Rebuilding the tag index for one book costs a stat per file against the
    /// NAS, which does not belong on the edit's own latency — fire and forget, like the
    /// scan hook's post-completion work.
    /// </summary>
    private void RefreshHealthFactsInBackground(int audiobookId)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var index = scope.ServiceProvider.GetService<ILibraryTagIndexService>();
                if (index != null)
                {
                    await index.BuildAsync(refresh: false, CancellationToken.None, audiobookIds: [audiobookId]);
                }

                await AutoRenameIfAskedAsync(scope.ServiceProvider, audiobookId);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException && exception is not StackOverflowException)
            {
                _logger.LogDebug(exception, "Could not refresh health facts for audiobook {AudiobookId} after its edit", audiobookId);
            }
        });
    }

    /// <summary>
    /// Rename the book to the names the pattern now produces, when the operator has asked
    /// for that to follow a metadata change.
    /// </summary>
    /// <remarks>
    /// Renaming is otherwise only ever started by hand, so a folder is named once — at
    /// import, from whatever metadata was known then — and every correction afterwards
    /// leaves it behind. Nothing reconciles it. Measured on a 10,576-book library: 6,662
    /// books whose record carried a narrator the folder did not, because the narrator
    /// arrived after the folder was named.
    ///
    /// <para>
    /// Runs after the index rebuild above, so the decision is made against facts that
    /// already include this edit. Off by default, and a no-op when the preview reports no
    /// change, so a book already correctly named is never touched.
    /// </para>
    /// </remarks>
    private async Task AutoRenameIfAskedAsync(IServiceProvider services, int audiobookId)
    {
        try
        {
            var configuration = services.GetService<IConfigurationService>();
            if (configuration == null)
            {
                return;
            }

            var settings = await configuration.GetApplicationSettingsAsync();
            if (!settings.AutoRenameAfterMetadataChange)
            {
                return;
            }

            var renames = services.GetService<IRenameService>();
            if (renames == null)
            {
                return;
            }

            var preview = (await renames.PreviewRenameAsync([audiobookId], CancellationToken.None))
                .FirstOrDefault();
            if (preview == null || !preview.HasChanges)
            {
                return;
            }

            var results = await renames.ExecuteRenameAsync(
                [
                    new RenameOperation
                    {
                        AudiobookId = audiobookId,
                        CurrentFolderPath = preview.CurrentFolderPath,
                        CurrentFolderSemantics = preview.CurrentFolderSemantics,
                        NewFolderPath = preview.NewFolderPath,
                        FileRenames = preview.FileRenames
                            .Select(file => new FileRenameOperation
                            {
                                FileId = file.FileId,
                                CurrentPath = file.CurrentPath ?? string.Empty,
                                NewPath = file.NewPath ?? string.Empty,
                            })
                            .ToList(),
                    }
                ],
                CancellationToken.None);

            var result = results.FirstOrDefault();
            if (result?.Success == true)
            {
                _logger.LogInformation(
                    "Renamed audiobook {AudiobookId} to follow its metadata change",
                    audiobookId);
            }
            else
            {
                _logger.LogInformation(
                    "Did not rename audiobook {AudiobookId} after its metadata change: {Reason}",
                    audiobookId,
                    result?.Error ?? "no result");
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException && exception is not StackOverflowException)
        {
            // The edit is saved. A rename that could not run is the state this setting
            // exists to improve, not a reason to surface a failure on the edit.
            _logger.LogWarning(
                exception,
                "Could not rename audiobook {AudiobookId} after its metadata change",
                audiobookId);
        }
    }
}
