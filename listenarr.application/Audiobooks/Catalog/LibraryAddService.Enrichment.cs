using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Listenarr.Application.Audiobooks.Catalog;

public partial class LibraryAddService
{
    private async Task<PreparedLibraryImage> PrepareLibraryImageAsync(
        AudibleBookMetadata metadata,
        SearchResult? searchResult,
        string? firstIsbn,
        CancellationToken cancellationToken)
    {
        string? imageKey = null;
        if (!string.IsNullOrWhiteSpace(metadata.Asin))
        {
            imageKey = metadata.Asin;
        }
        else if (!string.IsNullOrWhiteSpace(firstIsbn))
        {
            imageKey = "img-" + ComputeShortHash(firstIsbn);
        }
        else if (!string.IsNullOrWhiteSpace(metadata.ImageUrl))
        {
            var rawKey =
                searchResult?.Id
                ?? searchResult?.ResultUrl
                ?? searchResult?.ProductUrl
                ?? metadata.ImageUrl;
            imageKey = "img-" + ComputeShortHash(rawKey);
        }

        if (!string.IsNullOrWhiteSpace(imageKey)
            && !string.IsNullOrWhiteSpace(metadata.ImageUrl))
        {
            try
            {
                await _imageCacheService.DownloadAndCacheImageAsync(metadata.ImageUrl, imageKey);
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(
                    ex,
                    "Image preparation timed out for key {ImageKey}; retaining the source URL",
                    imageKey);
            }
            catch (Exception ex) when (ex is
                IOException or UnauthorizedAccessException or HttpRequestException
                or InvalidOperationException or UriFormatException)
            {
                _logger.LogWarning(
                    ex,
                    "Image preparation failed for key {ImageKey}; retaining the source URL",
                    imageKey);
            }
        }

        return new PreparedLibraryImage(imageKey, metadata.ImageUrl);
    }

    private async Task<string?> PublishLibraryImageAsync(PreparedLibraryImage prepared)
    {
        if (string.IsNullOrWhiteSpace(prepared.ImageKey))
        {
            return prepared.FallbackImageUrl;
        }

        // A cover extracted from an audiobook file is already sitting in this cache under
        // a key derived from the file, so there is nothing to download and the move has to
        // be told where the bytes are. Only a relative cache path is forwarded; an external
        // URL keeps the previous behaviour of relying on the temp copy made above.
        var localSource = IsLocalCachePath(prepared.FallbackImageUrl)
            ? prepared.FallbackImageUrl
            : null;

        return await TryMoveImageAsync(prepared.ImageKey, localSource)
            ?? prepared.FallbackImageUrl;
    }

    private static bool IsLocalCachePath(string? imageUrl) =>
        !string.IsNullOrWhiteSpace(imageUrl)
        && !Uri.TryCreate(imageUrl, UriKind.Absolute, out _);

    private async Task<string?> TryMoveImageAsync(string imageKey, string? sourceImageUrl)
    {
        try
        {
            var libraryImagePath = await _imageCacheService.MoveToLibraryStorageAsync(
                imageKey,
                sourceImageUrl);
            return string.IsNullOrWhiteSpace(libraryImagePath) ? null : $"/{libraryImagePath}";
        }
        catch (Exception ex) when (ex is
            IOException or UnauthorizedAccessException or HttpRequestException
            or TaskCanceledException or InvalidOperationException or UriFormatException)
        {
            _logger.LogWarning(
                ex,
                "Error moving image for key {ImageKey} to library storage",
                imageKey);
            return null;
        }
    }

    private static string ComputeShortHash(string? input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return Guid.NewGuid().ToString("N").Substring(0, 12);
        }

        var bytes = Encoding.UTF8.GetBytes(input);
        var hash = SHA1.HashData(bytes);
        return BitConverter.ToString(hash).Replace("-", "").Substring(0, 16).ToLowerInvariant();
    }

    private sealed record PreparedLibraryImage(string? ImageKey, string? FallbackImageUrl);
}
