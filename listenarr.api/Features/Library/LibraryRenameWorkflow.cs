/*
 * Listenarr - Audiobook Management System
 * Copyright (C) 2024-2026 Listenarr Contributors
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU Affero General Public License as published
 * by the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 */
using Listenarr.Application.Audiobooks.Tagging;
using Listenarr.Application.Common.Exceptions;
using Microsoft.AspNetCore.Mvc;

namespace Listenarr.Api.Features.Library;

public sealed class LibraryRenameWorkflow(
    ILibraryFilesystemMutationGate filesystemMutationGate,
    IRenameService? renameService = null,
    ILibraryTagIndexService? tagIndex = null,
    ILogger<LibraryRenameWorkflow>? logger = null)
{
    /// <summary>
    /// Re-measure the naming facts of the books that were just renamed.
    /// </summary>
    /// <remarks>
    /// The health page reads stored facts and a rename does not touch them, so a book
    /// whose folder was just corrected went on reporting "the folder name differs from
    /// the naming pattern" until somebody pressed Refresh. Measured on a 10,576-book
    /// library: 7,734 books renamed, and every one of them still read dirty afterwards.
    ///
    /// <para>
    /// This lives in the workflow rather than in <c>RenameService</c> because the index
    /// already depends on <c>IRenameService</c>; calling back the other way from inside
    /// the service would close a dependency cycle. The workflow sits above both.
    /// </para>
    /// </remarks>
    private async Task RefreshNamingFactsAsync(
        IReadOnlyList<RenameResult> results,
        CancellationToken cancellationToken)
    {
        if (tagIndex == null)
        {
            return;
        }

        var renamed = results
            .Where(result => result.Success)
            .Select(result => result.AudiobookId)
            .Distinct()
            .ToArray();
        if (renamed.Length == 0)
        {
            return;
        }

        try
        {
            // refresh: false — only the paths moved, and naming is derived from those.
            // Re-reading every file's tags would be work for an answer that cannot have
            // changed.
            await tagIndex.BuildAsync(refresh: false, cancellationToken, audiobookIds: renamed);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The rename is done and recorded. Leaving the fact stale is the behaviour
            // this method set out to fix, not a reason to report the rename as failed.
            logger?.LogWarning(
                exception,
                "Renamed {Count} audiobook(s) but could not re-measure their naming facts",
                renamed.Length);
        }
    }

    public async Task<IActionResult> PreviewAsync(
        BulkRenameRequest request,
        CancellationToken cancellationToken)
    {
        if (renameService == null)
        {
            return Unavailable();
        }

        if (request?.AudiobookIds == null || request.AudiobookIds.Length == 0)
        {
            return new BadRequestObjectResult(new { message = "At least one audiobook ID is required" });
        }

        if (request.AudiobookIds.Length > 500)
        {
            return new BadRequestObjectResult(new { message = "Cannot preview more than 500 audiobooks at once" });
        }

        return new OkObjectResult(
            await renameService.PreviewRenameAsync(request.AudiobookIds, cancellationToken));
    }

    public async Task<IActionResult> ExecuteAsync(
        ExecuteRenameRequest request,
        CancellationToken cancellationToken)
    {
        if (renameService == null)
        {
            return Unavailable();
        }

        if (request?.Operations == null || request.Operations.Count == 0)
        {
            return new BadRequestObjectResult(new { message = "At least one rename operation is required" });
        }

        if (request.Operations.Count > 500)
        {
            return new BadRequestObjectResult(new { message = "Cannot execute more than 500 rename operations at once" });
        }

        filesystemMutationGate.EnsureReady();

        try
        {
            var results = await renameService.ExecuteRenameAsync(request.Operations, cancellationToken);
            await RefreshNamingFactsAsync(results, cancellationToken);
            return new OkObjectResult(results);
        }
        catch (ApplicationConflictException exception)
        {
            return MoveConflict(exception);
        }
    }

    public async Task<IActionResult> PreviewSingleAsync(
        int id,
        CancellationToken cancellationToken)
    {
        if (renameService == null)
        {
            return Unavailable();
        }

        var preview = (await renameService.PreviewRenameAsync([id], cancellationToken))
            .FirstOrDefault();
        return preview == null
            ? new NotFoundObjectResult(new { message = "Audiobook not found" })
            : new OkObjectResult(preview);
    }

    public async Task<IActionResult> ExecuteSingleAsync(
        int id,
        RenameOperation operation,
        CancellationToken cancellationToken)
    {
        if (renameService == null)
        {
            return Unavailable();
        }

        if (operation == null)
        {
            return new BadRequestObjectResult(new { message = "Rename operation is required" });
        }

        operation.AudiobookId = id;
        filesystemMutationGate.EnsureReady();
        try
        {
            var results = await renameService.ExecuteRenameAsync([operation], cancellationToken);
            await RefreshNamingFactsAsync(results, cancellationToken);
            var result = results.FirstOrDefault();
            return result == null
                ? new NotFoundObjectResult(new { message = "Audiobook not found" })
                : new OkObjectResult(result);
        }
        catch (ApplicationConflictException exception)
        {
            return MoveConflict(exception);
        }
    }

    private static ConflictObjectResult MoveConflict(ApplicationConflictException exception) =>
        new(new
        {
            message = exception.SafeDetail,
            code = exception.Code
        });

    private static ObjectResult Unavailable() =>
        new(new { message = "Rename service not available" })
        {
            StatusCode = StatusCodes.Status503ServiceUnavailable
        };
}
