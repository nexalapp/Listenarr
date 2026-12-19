using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Application.Security.Redaction
{
    /// <summary>The Plex token is a secret like every other one in the settings.</summary>
    [Trait("Name", "PlexTokenRedactionTests")]
    [Trait("Category", "Security")]
    public sealed class PlexTokenRedactionTests : BaseTests
    {
        [Fact]
        public void RedactApplicationSettings_HidesThePlexTokenButNotTheAddress()
        {
            var settings = new ApplicationSettings
            {
                PlexServerUrl = "http://plex:32400",
                PlexToken = "abc123"
            };

            var redacted = ApiResponseRedactor.RedactApplicationSettings(settings);

            Assert.Equal(ApiResponseRedactor.RedactedValue, redacted.PlexToken);
            Assert.Equal("http://plex:32400", redacted.PlexServerUrl);
            Assert.Equal("abc123", settings.PlexToken);
        }

        [Fact]
        public void RedactApplicationSettings_NoToken_StaysEmpty()
        {
            var redacted = ApiResponseRedactor.RedactApplicationSettings(new ApplicationSettings());

            Assert.Equal(string.Empty, redacted.PlexToken);
        }
    }
}
