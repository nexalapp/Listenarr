using Listenarr.Api.Attributes;
using Listenarr.Application.Notifications.MediaServers;
using Microsoft.AspNetCore.Mvc;

namespace Listenarr.Api.Features.Configuration
{
    /// <summary>The media server Listenarr tells when a book's files change.</summary>
    [ApiController]
    [Route("api/v{version:apiVersion}/media-server")]
    [RequireAdminOrApiKey]
    public class MediaServerController(
        IConfigurationService configurationService,
        IMediaServerConnectionTester tester,
        IMediaServerRefreshQueue refreshQueue) : ControllerBase
    {
        private const int MaxRefreshIds = 20_000;

        public sealed record MediaServerTestRequest(string? ServerUrl, string? Token);

        public sealed record MediaServerRefreshRequestBody(IReadOnlyList<int>? AudiobookIds);

        /// <summary>
        /// Try an address and token before saving them. A token sent as the redaction
        /// placeholder, or left empty, is taken from the saved settings, so the page can
        /// test what is stored without ever holding it.
        /// </summary>
        /// <response code="200">What the server answered.</response>
        [HttpPost("test")]
        public async Task<IActionResult> Test(
            [FromBody] MediaServerTestRequest request,
            CancellationToken cancellationToken)
        {
            var settings = await configurationService.GetApplicationSettingsAsync();
            var token = string.IsNullOrWhiteSpace(request.Token)
                        || string.Equals(request.Token, ApiResponseRedactor.RedactedValue, StringComparison.Ordinal)
                ? settings.PlexToken
                : request.Token;
            var url = string.IsNullOrWhiteSpace(request.ServerUrl) ? settings.PlexServerUrl : request.ServerUrl;

            var result = await tester.TestAsync(url ?? string.Empty, token ?? string.Empty, cancellationToken);
            return Ok(result);
        }

        /// <summary>
        /// Ask the media server to re-read these books. For catching up books whose files
        /// changed before a server was configured; new changes ask on their own.
        /// </summary>
        /// <response code="202">Queued; refreshes are sent in the background.</response>
        /// <response code="400">No ids, or more than the limit.</response>
        /// <response code="409">No media server is configured.</response>
        [HttpPost("refresh")]
        public async Task<IActionResult> Refresh([FromBody] MediaServerRefreshRequestBody body)
        {
            var ids = body.AudiobookIds?.Where(id => id > 0).Distinct().ToList() ?? [];
            if (ids.Count == 0 || ids.Count > MaxRefreshIds)
            {
                return BadRequest(new { message = $"Send between 1 and {MaxRefreshIds} audiobook ids." });
            }

            var settings = await configurationService.GetApplicationSettingsAsync();
            if (string.IsNullOrWhiteSpace(settings.PlexServerUrl) || string.IsNullOrWhiteSpace(settings.PlexToken))
            {
                return Conflict(new { message = "No media server is configured." });
            }

            foreach (var id in ids)
            {
                refreshQueue.Request(id);
            }

            return Accepted(new { queued = ids.Count });
        }
    }
}
