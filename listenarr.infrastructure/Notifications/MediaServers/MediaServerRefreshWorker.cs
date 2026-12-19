using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.Notifications.MediaServers
{
    /// <summary>
    /// Sends the refreshes <see cref="MediaServerRefreshQueue"/> has collected, one book at
    /// a time. Nothing here can fail a job: the work that asked has already finished.
    /// </summary>
    public sealed class MediaServerRefreshWorker(
        MediaServerRefreshQueue queue,
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        ILogger<MediaServerRefreshWorker> logger) : BackgroundService
    {
        private static readonly TimeSpan Tick = TimeSpan.FromSeconds(5);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(Tick, timeProvider, stoppingToken);
                    foreach (var request in queue.TakeDue())
                    {
                        await RefreshAsync(request, stoppingToken);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception) when (exception is not OutOfMemoryException && exception is not StackOverflowException)
                {
                    logger.LogWarning(exception, "Media server refresh cycle failed");
                }
            }
        }

        private async Task RefreshAsync(MediaServerRefreshRequest request, CancellationToken cancellationToken)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var settings = await scope.ServiceProvider
                    .GetRequiredService<IConfigurationService>()
                    .GetApplicationSettingsAsync();
                if (string.IsNullOrWhiteSpace(settings.PlexServerUrl) || string.IsNullOrWhiteSpace(settings.PlexToken))
                {
                    return;
                }

                var audiobook = await scope.ServiceProvider
                    .GetRequiredService<IAudiobookRepository>()
                    .GetByIdAsync(request.AudiobookId);
                if (audiobook == null)
                {
                    return;
                }

                var files = (audiobook.Files ?? [])
                    .Where(file => file.NotFoundSinceUtc == null)
                    .Select(file => AudiobookFilePaths.ResolveFullPath(audiobook, file))
                    .Where(path => !string.IsNullOrWhiteSpace(path))
                    .Select(path => path!.Replace('\\', '/'))
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                if (files.Count == 0 && request.PreviousFolders.Count == 0)
                {
                    return;
                }

                var refresher = scope.ServiceProvider.GetRequiredService<PlexBookRefresher>();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(PlexBookRefresher.SettleTimeout + TimeSpan.FromMinutes(1));
                var outcome = await refresher.RefreshAsync(
                    settings.PlexServerUrl.Trim(),
                    settings.PlexToken.Trim(),
                    files,
                    request.PreviousFolders,
                    timeout.Token);

                logger.LogInformation(
                    "Asked Plex to refresh audiobook {AudiobookId}: {Albums} album(s) re-read, {Folders} folder(s) scanned{Section}{Unseen}",
                    request.AudiobookId,
                    outcome.AlbumsRefreshed,
                    outcome.FoldersScanned,
                    outcome.SectionScanned ? ", whole library scanned" : string.Empty,
                    outcome.FilesSeen ? string.Empty : "; Plex did not show every file in time");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException && exception is not StackOverflowException)
            {
                logger.LogWarning(
                    exception,
                    "Could not ask Plex to refresh audiobook {AudiobookId}",
                    request.AudiobookId);
            }
        }
    }

    /// <summary>Checks a Plex address and token by listing its music libraries.</summary>
    public sealed class PlexConnectionTester(PlexClient plex) : IMediaServerConnectionTester
    {
        public async Task<MediaServerConnectionResult> TestAsync(
            string serverUrl,
            string token,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(serverUrl) || string.IsNullOrWhiteSpace(token))
            {
                return new MediaServerConnectionResult(false, "Enter the server address and a token.", []);
            }

            if (!Uri.TryCreate(serverUrl.Trim(), UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                return new MediaServerConnectionResult(false, "The address must start with http:// or https://.", []);
            }

            try
            {
                var sections = await plex.GetMusicSectionsAsync(serverUrl.Trim(), token.Trim(), cancellationToken);
                if (sections.Count == 0)
                {
                    return new MediaServerConnectionResult(
                        true,
                        "Connected, but the server has no music libraries; audiobooks live in one.",
                        []);
                }

                return new MediaServerConnectionResult(
                    true,
                    $"Connected. {sections.Count} music librar{(sections.Count == 1 ? "y" : "ies")} found.",
                    sections.Select(s => s.Title).ToList());
            }
            catch (HttpRequestException exception) when (exception.StatusCode is System.Net.HttpStatusCode.Unauthorized)
            {
                return new MediaServerConnectionResult(false, "Plex refused the token (401).", []);
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                return new MediaServerConnectionResult(false, $"Could not reach Plex: {exception.Message}", []);
            }
        }
    }
}
