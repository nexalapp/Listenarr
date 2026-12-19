using Listenarr.Application.Search.AbookLink;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Application.Search.AbookLink;

[Trait("Name", "AbookPostCoverTests")]
[Trait("Category", "AbookLink")]
public sealed class AbookPostCoverTests : BaseTests
{
    [Fact]
    public void TheCoverIsTheFirstPictureAndTheBadgesAfterItAreNot()
    {
        // The shape of the new forum's posts, 2026-12-18: the cover in a table cell, then
        // shields.io badges for the format and bitrate.
        const string html = """
            <table><tr><td><br><img src="https://i.imgur.com/QzrRMKy.jpeg" title="" alt=""><br></td>
            <td><img src="https://img.shields.io/badge/format-m4b-blue"></td></tr></table>
            """;

        Assert.Equal("https://i.imgur.com/QzrRMKy.jpeg", AbookPostCover.Find(html));
    }

    [Fact]
    public void ABadgeAheadOfTheCoverIsPassedOver()
    {
        const string html = """
            <img src="https://img.shields.io/badge/bitrate-64k-green"><img src="https://m.media-amazon.com/images/I/51wF.jpg">
            """;

        Assert.Equal("https://m.media-amazon.com/images/I/51wF.jpg", AbookPostCover.Find(html));
    }

    [Theory]
    [InlineData("<p>Request: a book nobody has posted</p>")]
    [InlineData("<img src=\"https://abook.link/book/Smileys/default/smiley.gif\">")]
    [InlineData("<img src=\"/assets/local.png\">")]
    [InlineData("")]
    [InlineData(null)]
    public void APostWithoutACoverHasNone(string? html) =>
        Assert.Null(AbookPostCover.Find(html));

    [Fact]
    public void AnEncodedAddressIsDecoded() =>
        Assert.Equal(
            "https://example.com/c.jpg?a=1&b=2",
            AbookPostCover.Find("<img src=\"https://example.com/c.jpg?a=1&amp;b=2\">"));

    [Fact]
    public void AnImgboxThumbnailIsFetchedFullSizeFirst() =>
        Assert.Equal(
            ["https://images2.imgbox.com/b8/35/7qBhErvX_o.jpg", "https://thumbs2.imgbox.com/b8/35/7qBhErvX_t.jpg"],
            AbookPostCover.Sources("https://thumbs2.imgbox.com/b8/35/7qBhErvX_t.jpg"));

    [Fact]
    public void AnyOtherAddressIsFetchedAsPosted() =>
        Assert.Equal(["https://i.imgur.com/QzrRMKy.jpeg"], AbookPostCover.Sources("https://i.imgur.com/QzrRMKy.jpeg"));
}
