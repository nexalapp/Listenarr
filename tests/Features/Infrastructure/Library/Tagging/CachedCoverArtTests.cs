using Listenarr.Infrastructure.Library.Tagging;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Infrastructure.Library.Tagging;

[Trait("Name", "CachedCoverArtTests")]
[Trait("Category", "Tagging")]
public sealed class CachedCoverArtTests : BaseTests
{
    [Theory]
    [InlineData("/config/cache/images/library/img-abook-42309.jpg", "img-abook-42309")]
    [InlineData("config/cache/images/library/img-8a9761fb587c322d.jpg", "img-8a9761fb587c322d")]
    [InlineData("https://m.media-amazon.com/images/I/51wF.jpg", null)]
    [InlineData("/config/cache/images/authors/B000APZOQA.jpg", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ABookWithoutAnAsinIsKnownByTheStoredCoverItPointsAt(string? imageUrl, string? expected) =>
        Assert.Equal(expected, CachedCoverArt.LibraryImageKey(imageUrl));

    [Theory]
    [InlineData("https://thumbs2.imgbox.com/b8/35/7qBhErvX_t.jpg", "https://thumbs2.imgbox.com/no_image.jpg", true)]
    [InlineData("https://i.imgur.com/QzrRMKy.jpeg", "https://i.imgur.com/removed.png", true)]
    [InlineData("https://i.imgur.com/QzrRMKy.jpeg", "https://i.imgur.com/QzrRMKy.jpeg", false)]
    [InlineData("https://example.com/removed.png", "https://example.com/removed.png", false)]
    public void ARedirectToAHostsMissingImagePictureIsNotACover(string requested, string final, bool placeholder) =>
        Assert.Equal(placeholder, ImageCacheContentValidator.IsHostPlaceholder(requested, new Uri(final)));
}
