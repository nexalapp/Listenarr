using Listenarr.Application.Audiobooks.Covers;
using Listenarr.Application.Search.AbookLink;
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Application.Audiobooks.Covers;

[Trait("Name", "AbookCoverServiceTests")]
[Trait("Category", "AbookLink")]
public sealed class AbookCoverServiceTests : BaseTests
{
    private const string Cover = "https://i.imgur.com/QzrRMKy.jpeg";
    private const string Stored = "config/cache/images/library/img-abook-42309.jpg";

    private readonly Mock<IAudiobookRepository> _audiobooks = new();
    private readonly Mock<IAbookForum> _forum = new();
    private readonly Mock<IImageCacheService> _images = new();

    private AbookCoverService Service()
    {
        var forums = new Mock<IAbookForums>();
        forums.Setup(f => f.For(AbookSite.New)).Returns(_forum.Object);
        return new AbookCoverService(_audiobooks.Object, forums.Object, _images.Object, NullLogger<AbookCoverService>.Instance);
    }

    private void Library(params Audiobook[] books) =>
        _audiobooks.Setup(a => a.GetAllAsync()).ReturnsAsync(books.ToList());

    private void Posts(params AbookCandidate[] candidates) =>
        _forum.Setup(f => f.SearchAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AbookBrowseResult(true, candidates.Length, candidates, new AbookParseReport(), null));

    private static Audiobook Book(string? imageUrl = null, string? asin = null) => new()
    {
        Id = 7,
        Title = "The Shadow over Lone Oak",
        Authors = ["C.J. Sears"],
        Asin = asin,
        ImageUrl = imageUrl,
    };

    private static AbookCandidate Post(string author = "C.J. Sears", string? cover = Cover, string? asin = null) =>
        new(42309, $"{author} - This Fallen World 01 - The Shadow over Lone Oak (2022)", new AbookPost
        {
            Outcome = AbookParseOutcome.Complete,
            Title = "The Shadow over Lone Oak",
            Author = author,
            Asin = asin,
            CoverUrl = cover,
        });

    [Fact]
    public async Task ABookThatHasACoverIsNeitherSearchedForNorChanged()
    {
        Library(Book(imageUrl: "/config/cache/images/library/img-1234.jpg"));
        Posts(Post());

        var results = await Service().FillAsync(null, apply: true, limit: 10);

        Assert.Empty(results);
        _forum.Verify(f => f.SearchAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
        _audiobooks.Verify(
            a => a.TryUpdateImageUrlAsync(It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task ABookWhoseAsinHasACachedCoverIsSkipped()
    {
        Library(Book(asin: "B00TEST123"));
        _images.Setup(i => i.GetCachedImagePathAsync("B00TEST123")).ReturnsAsync("config/cache/images/library/B00TEST123.jpg");
        Posts(Post());

        Assert.Empty(await Service().FillAsync(null, apply: true, limit: 10));
        _forum.Verify(f => f.SearchAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AMatchingPostsCoverIsStoredOnlyWhereTheRecordStillHasNone()
    {
        Library(Book());
        Posts(Post());
        _images.Setup(i => i.MoveToLibraryStorageAsync("img-abook-42309", Cover)).ReturnsAsync(Stored);
        _audiobooks.Setup(a => a.TryUpdateImageUrlAsync(7, null, "/" + Stored, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var result = Assert.Single(await Service().FillAsync(null, apply: true, limit: 10));

        Assert.Equal(AbookCoverOutcome.Filled, result.Outcome);
        Assert.Equal("/" + Stored, result.ImageUrl);
        _audiobooks.Verify(a => a.TryUpdateImageUrlAsync(7, null, "/" + Stored, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ACoverSetWhileThisRanIsLeftAsItIs()
    {
        Library(Book());
        Posts(Post());
        _images.Setup(i => i.MoveToLibraryStorageAsync(It.IsAny<string>(), It.IsAny<string?>())).ReturnsAsync(Stored);
        _audiobooks.Setup(a => a.TryUpdateImageUrlAsync(7, null, It.IsAny<string?>(), It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var result = Assert.Single(await Service().FillAsync(null, apply: true, limit: 10));

        Assert.Equal(AbookCoverOutcome.ChangedMeanwhile, result.Outcome);
    }

    [Fact]
    public async Task APostByAnotherAuthorIsNotThisBook()
    {
        Library(Book());
        Posts(Post(author: "Someone Else"));

        var result = Assert.Single(await Service().FillAsync(null, apply: true, limit: 10));

        Assert.Equal(AbookCoverOutcome.NotFound, result.Outcome);
        _images.Verify(i => i.MoveToLibraryStorageAsync(It.IsAny<string>(), It.IsAny<string?>()), Times.Never);
    }

    [Theory]
    [InlineData("00", "11", AbookCoverOutcome.NotFound)]
    [InlineData("03", "3", AbookCoverOutcome.Found)]
    [InlineData(null, "11", AbookCoverOutcome.Found)]
    [InlineData("01", null, AbookCoverOutcome.Found)]
    public async Task APostFromElsewhereInTheSeriesIsNotThisBook(string? postPosition, string? bookPosition, AbookCoverOutcome expected)
    {
        // Measured 2026-12-19: Goodkind's "Confessor" (Sword of Truth 11) matched a post
        // whose own text said "Title: Confessor" and which was Sword of Truth 00.
        var book = Book();
        book.SeriesNumber = bookPosition;
        Library(book);
        var post = Post();
        post.Post.SeriesPosition = postPosition;
        Posts(post);

        var result = Assert.Single(await Service().FillAsync(null, apply: false, limit: 10));

        Assert.Equal(expected, result.Outcome);
    }

    [Fact]
    public async Task APostWithoutACoverIsPassedOverForOneWithIt()
    {
        Library(Book());
        Posts(Post(cover: null), Post());

        var result = Assert.Single(await Service().FillAsync(null, apply: false, limit: 10));

        Assert.Equal(AbookCoverOutcome.Found, result.Outcome);
        Assert.Equal(Cover, result.CoverUrl);
    }

    [Fact]
    public async Task AHostThatTimesOutCostsOnlyThatBook()
    {
        // Measured 2026-12-19: one host held the request for the HttpClient's full sixty
        // seconds and the timeout ended the whole run.
        Library(Book());
        Posts(Post());
        _images.Setup(i => i.MoveToLibraryStorageAsync(It.IsAny<string>(), It.IsAny<string?>()))
            .ThrowsAsync(new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout"));

        var result = Assert.Single(await Service().FillAsync(null, apply: true, limit: 10));

        Assert.Equal(AbookCoverOutcome.Unreachable, result.Outcome);
    }

    [Fact]
    public async Task APreviewStoresNothing()
    {
        Library(Book());
        Posts(Post());

        var result = Assert.Single(await Service().FillAsync(null, apply: false, limit: 10));

        Assert.Equal(AbookCoverOutcome.Found, result.Outcome);
        _images.Verify(i => i.MoveToLibraryStorageAsync(It.IsAny<string>(), It.IsAny<string?>()), Times.Never);
        _audiobooks.Verify(
            a => a.TryUpdateImageUrlAsync(It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task APostsAsinDoesNotDisqualifyItForABookThatHasNone()
    {
        // A book without an ASIN is exactly what this is for, and most release posts name one.
        Library(Book());
        Posts(Post(asin: "B07XYZ1234"));

        var result = Assert.Single(await Service().FillAsync(null, apply: false, limit: 10));

        Assert.Equal(AbookCoverOutcome.Found, result.Outcome);
    }

    [Fact]
    public async Task AThumbnailIsTheFallbackWhenTheFullSizeCannotBeFetched()
    {
        const string thumbnail = "https://thumbs2.imgbox.com/b8/35/7qBhErvX_t.jpg";
        Library(Book());
        Posts(Post(cover: thumbnail));
        _images.Setup(i => i.MoveToLibraryStorageAsync(It.IsAny<string>(), "https://images2.imgbox.com/b8/35/7qBhErvX_o.jpg"))
            .ReturnsAsync((string?)null);
        _images.Setup(i => i.MoveToLibraryStorageAsync(It.IsAny<string>(), thumbnail)).ReturnsAsync(Stored);
        _audiobooks.Setup(a => a.TryUpdateImageUrlAsync(7, null, "/" + Stored, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var result = Assert.Single(await Service().FillAsync(null, apply: true, limit: 10));

        Assert.Equal(AbookCoverOutcome.Filled, result.Outcome);
    }
}
