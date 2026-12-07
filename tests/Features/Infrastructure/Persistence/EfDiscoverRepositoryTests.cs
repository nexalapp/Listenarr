/*
 * Listenarr - Audiobook Management System
 * Copyright (C) 2024-2026 Listenarr Contributors
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU Affero General Public License as published
 * by the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
 * GNU Affero General Public License for more details.
 *
 * You should have received a copy of the GNU Affero General Public License
 * along with this program. If not, see <https://www.gnu.org/licenses/>.
 */
using Listenarr.Domain.Audiobooks.Discover;
using Listenarr.Infrastructure.Persistence.Repositories;
using Listenarr.Tests.Common;
using Microsoft.EntityFrameworkCore;

namespace Listenarr.Tests.Features.Infrastructure.Persistence;

/// <summary>
/// How the discovery cache holds what it has been told.
///
/// <para>
/// The rule worth pinning is that re-reading a page only ever adds. A chart reorders
/// between reads and a board grows from the top, so in both cases a row missing from
/// the page it was last seen on has usually moved rather than gone - and dropping it
/// threw away when it was first seen and the Audible lookup already spent on it.
/// </para>
/// </summary>
[Trait("Name", "EfDiscoverRepositoryTests")]
[Trait("Category", "Infrastructure")]
public sealed class EfDiscoverRepositoryTests : BaseTests
{
    private static readonly DateTime Now = new(2026, 10, 23, 9, 0, 0, DateTimeKind.Utc);

    private static DbContextOptions<ListenArrDbContext> Options() =>
        new DbContextOptionsBuilder<ListenArrDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;

    [Fact]
    public async Task UpsertItems_AddsWhatIsNewAndKeepsWhenAnItemWasFirstOffered()
    {
        var options = Options();
        await using var db = new ListenArrDbContext(options);
        var repository = new EfDiscoverRepository(db);

        await repository.UpsertItemsAsync(
            DiscoverSources.AudibleCharts, "1", [Item("B1", 1, 1, firstSeen: Now)]);
        await repository.UpsertItemsAsync(
            DiscoverSources.AudibleCharts,
            "1",
            [Item("B1", 4, 1, firstSeen: Now.AddDays(1)), Item("B2", 5, 1)]);

        var items = await repository.GetItemsAsync(DiscoverSources.AudibleCharts, ["1"]);
        var first = items.Single(item => item.ExternalId == "B1");
        Assert.Equal(4, first.Rank);
        Assert.Equal(Now, first.FirstSeenAt);
        Assert.Equal(2, items.Count);
    }

    [Fact]
    public async Task UpsertItems_WhenTheForumMovedAndRenumbered_KeepsThePostsRowAndGivesItItsNewName()
    {
        // abook.link moved to a new forum that gave every post a new number and kept
        // its subject line and its time. Read from there, a post already held from
        // the old forum would otherwise be added a second time and shown twice - and
        // the lookup already done for it would be done again.
        var options = Options();
        await using var db = new ListenArrDbContext(options);
        var repository = new EfDiscoverRepository(db);
        const string subject = "Jack Campbell - Lost Fleet 04 - Valiant (2022)";

        // The old forum printed the time on the reader's clock, eight hours behind.
        var held = Item("107230", 1, 1, postedAt: Now.AddHours(-8), firstSeen: Now.AddDays(-3));
        held.SourceNote = subject;
        held.SourceUrl = "https://old.abook.link/book/index.php?topic=107230";
        held.Book = new DiscoverBook { Title = "Valiant", Asin = "B00LOOKEDUP" };
        await repository.UpsertItemsAsync(DiscoverSources.AbookLink, "7", [held]);

        var moved = Item("new:94704", 2, 1, enriched: false, postedAt: Now);
        moved.SourceNote = subject;
        moved.SourceUrl = "https://abook.link/d/94704";
        var somethingElse = Item("new:94705", 3, 1, enriched: false, postedAt: Now);
        somethingElse.SourceNote = "Somebody Else - Another Book (2026)";

        var added = await repository.UpsertItemsAsync(DiscoverSources.AbookLink, "7", [moved, somethingElse]);

        var items = await repository.GetItemsAsync(DiscoverSources.AbookLink, ["7"]);
        Assert.Equal(1, added);
        Assert.Equal(2, items.Count);

        var row = items.Single(item => item.SourceNote == subject);
        Assert.Equal("new:94704", row.ExternalId);
        Assert.Equal("https://abook.link/d/94704", row.SourceUrl);
        Assert.Equal(Now.AddDays(-3), row.FirstSeenAt);
        Assert.Equal("B00LOOKEDUP", row.Book.Asin);
    }

    [Theory]
    // Carried across the move: the same line, the same moment.
    [InlineData("new:94704", "Jack Campbell - Lost Fleet 04 - Valiant (2022)", 0, true)]
    [InlineData("new:94704", "jack campbell - lost fleet 04 - valiant (2022) ", 0, true)]
    // A topic people answered: the old forum listed its last reply, months after the
    // new forum's time for when it was started. Still the same topic.
    [InlineData("new:94704", "Jack Campbell - Lost Fleet 04 - Valiant (2022)", -120, true)]
    // Put up again after the move: newer than anything held for it, so another post.
    [InlineData("new:112500", "Jack Campbell - Lost Fleet 04 - Valiant (2022)", 40, false)]
    // Another book.
    [InlineData("new:94704", "Jack Campbell - Lost Fleet 05 - Relentless (2022)", 0, false)]
    // Named the same way as the row held: the book posted twice on one forum, which
    // has always been two rows.
    [InlineData("107999", "Jack Campbell - Lost Fleet 04 - Valiant (2022)", 0, false)]
    [InlineData("107999", "Jack Campbell - Lost Fleet 04 - Valiant (2022)", -120, false)]
    public void SamePostUnderAnotherName_IsTheSameLineUnderADifferentNaming_AndNotANewerPost(
        string incomingId, string subject, int incomingDaysAfterTheRow, bool same)
    {
        var held = Item("107230", 1, 1, postedAt: Now);
        held.SourceNote = "Jack Campbell - Lost Fleet 04 - Valiant (2022)";
        var incoming = Item(incomingId, 1, 1, postedAt: Now.AddDays(incomingDaysAfterTheRow));
        incoming.SourceNote = subject;

        Assert.Equal(same, EfDiscoverRepository.SamePostUnderAnotherName([held], incoming) is not null);
    }

    [Fact]
    public async Task UpsertItems_WhenAPostIsHeldUnderBothItsNames_MakesThemOneRow()
    {
        // What a first reading after the move left behind for any topic it could not
        // yet tell was the same: the row from before, and one under the new name.
        var options = Options();
        await using var db = new ListenArrDbContext(options);
        var repository = new EfDiscoverRepository(db);
        const string subject = "Absorb - audiobook player for Audiobookshelf";

        var before = Item("118510", 1, 1, postedAt: Now.AddDays(-60), firstSeen: Now.AddDays(-40));
        before.SourceNote = subject;
        before.Book = new DiscoverBook { Title = "Absorb", Asin = "B00LOOKEDUP" };
        var after = Item("new:105859", 2, 1, enriched: false, postedAt: Now.AddDays(-120), firstSeen: Now);
        after.SourceNote = subject;
        await repository.UpsertItemsAsync(DiscoverSources.AbookLink, "17", [before, after]);

        var again = Item("new:105859", 1, 1, enriched: false, postedAt: Now.AddDays(-120));
        again.SourceNote = subject;
        await repository.UpsertItemsAsync(DiscoverSources.AbookLink, "17", [again]);

        var row = Assert.Single(await repository.GetItemsAsync(DiscoverSources.AbookLink, ["17"]));
        Assert.Equal("new:105859", row.ExternalId);
        Assert.Equal(Now.AddDays(-40), row.FirstSeenAt);
        Assert.Equal("B00LOOKEDUP", row.Book.Asin);
        Assert.True(row.Enriched);
    }

    [Fact]
    public void SamePostUnderAnotherName_NeverMatchesASourceThatSendsNoLineOfItsOwn()
    {
        // A chart's rows carry no such line, and are told apart by their ids alone.
        var held = Item("B1", 1, 1, postedAt: Now);
        var incoming = Item("B2", 2, 1, postedAt: Now);

        Assert.Null(EfDiscoverRepository.SamePostUnderAnotherName([held], incoming));
    }

    [Fact]
    public async Task UpsertItems_ForAChart_KeepsABookThatHasLeftThePage()
    {
        // A chart reorders between reads, so a book missing from a page has usually
        // moved to another one rather than left the chart. Dropping it here lost when
        // it was first seen and the Audible lookup already spent on it, and the next
        // page put it straight back as a new row.
        var options = Options();
        await using var db = new ListenArrDbContext(options);
        var repository = new EfDiscoverRepository(db);

        await repository.UpsertItemsAsync(
            DiscoverSources.AudibleCharts, "1", [Item("B1", 1, 1), Item("B2", 2, 1)]);
        await repository.UpsertItemsAsync(
            DiscoverSources.AudibleCharts, "1", [Item("B2", 1, 1)]);

        var items = await repository.GetItemsAsync(DiscoverSources.AudibleCharts, ["1"]);
        Assert.Equal(2, items.Count);
    }

    [Fact]
    public async Task UpsertItems_KeepsTheLookupAlreadySpentOnARowThatMovedPages()
    {
        var options = Options();
        await using var db = new ListenArrDbContext(options);
        var repository = new EfDiscoverRepository(db);

        await repository.UpsertItemsAsync(
            DiscoverSources.AudibleCharts,
            "1",
            [Item("B1", 1, 1, title: "The looked-up title", firstSeen: Now)]);

        // Page one is read again without it, then it turns up on page two, where the
        // chart's own listing knows nothing but a rank.
        await repository.UpsertItemsAsync(DiscoverSources.AudibleCharts, "1", [Item("B9", 2, 1)]);
        await repository.UpsertItemsAsync(
            DiscoverSources.AudibleCharts, "1", [Item("B1", 21, 2, enriched: false, title: "B1")]);

        var items = await repository.GetItemsAsync(DiscoverSources.AudibleCharts, ["1"]);
        var moved = items.Single(item => item.ExternalId == "B1");
        Assert.True(moved.Enriched);
        Assert.Equal("The looked-up title", moved.Book?.Title);
        Assert.Equal(Now, moved.FirstSeenAt);
        Assert.Equal(2, moved.Page);
        Assert.Equal(21, moved.Rank);
    }

    [Fact]
    public async Task UpsertItems_ForAChart_LeavesTheOtherPagesAlone()
    {
        var options = Options();
        await using var db = new ListenArrDbContext(options);
        var repository = new EfDiscoverRepository(db);

        await repository.UpsertItemsAsync(
            DiscoverSources.AudibleCharts, "1", [Item("B1", 1, 1)]);
        await repository.UpsertItemsAsync(
            DiscoverSources.AudibleCharts, "1", [Item("B21", 21, 2)]);
        await repository.UpsertItemsAsync(
            DiscoverSources.AudibleCharts, "1", [Item("B1", 1, 1)]);

        var items = await repository.GetItemsAsync(DiscoverSources.AudibleCharts, ["1"]);
        Assert.Equal(2, items.Count);
    }

    [Fact]
    public async Task UpsertItems_ForABoard_KeepsTopicsPushedOffThePage()
    {
        var options = Options();
        await using var db = new ListenArrDbContext(options);
        var repository = new EfDiscoverRepository(db);

        await repository.UpsertItemsAsync(
            DiscoverSources.AbookLink, "7", [Item("100", 1, 1), Item("99", 2, 1)]);
        // Two new posts arrive; the board's first page no longer mentions 99.
        await repository.UpsertItemsAsync(
            DiscoverSources.AbookLink, "7", [Item("102", 1, 1), Item("101", 2, 1)]);

        var items = await repository.GetItemsAsync(DiscoverSources.AbookLink, ["7"]);
        Assert.Equal(4, items.Count);
    }

    [Fact]
    public async Task UpsertItems_DoesNotOverwriteARecordThatHasBeenLookedUp()
    {
        var options = Options();
        await using var db = new ListenArrDbContext(options);
        var repository = new EfDiscoverRepository(db);

        await repository.UpsertItemsAsync(
            DiscoverSources.AbookLink, "7", [Item("100", 1, 1, enriched: false, title: "Valiant")]);
        var stored = (await repository.GetItemsAsync(DiscoverSources.AbookLink, ["7"])).Single();
        await repository.ResolveItemAsync(
            stored.Id,
            new DiscoverBook { Asin = "B9", Title = "Valiant", ImageUrl = "https://example.invalid/cover.jpg" },
            Now);

        // The board page is read again and offers only what its title says.
        await repository.UpsertItemsAsync(
            DiscoverSources.AbookLink, "7", [Item("100", 1, 1, enriched: false, title: "Valiant")]);

        var item = (await repository.GetItemsAsync(DiscoverSources.AbookLink, ["7"])).Single();
        Assert.True(item.Enriched);
        Assert.Equal("https://example.invalid/cover.jpg", item.Book.ImageUrl);
    }

    [Fact]
    public async Task GetUnresolved_OffersTheNewestPostsFirst()
    {
        var options = Options();
        await using var db = new ListenArrDbContext(options);
        var repository = new EfDiscoverRepository(db);

        await repository.UpsertItemsAsync(
            DiscoverSources.AbookLink,
            "7",
            [
                Item("100", 1, 1, enriched: false, postedAt: Now.AddDays(-3)),
                Item("101", 2, 1, enriched: false, postedAt: Now),
                Item("102", 3, 1, enriched: true, postedAt: Now.AddDays(-1))
            ]);

        var unresolved = await repository.GetUnresolvedAsync(DiscoverSources.AbookLink, 5);

        Assert.Equal(["101", "100"], unresolved.Select(item => item.ExternalId));
    }

    [Fact]
    public async Task TrimSection_KeepsTheNewestAndDropsTheRest()
    {
        var options = Options();
        await using var db = new ListenArrDbContext(options);
        var repository = new EfDiscoverRepository(db);

        await repository.UpsertItemsAsync(
            DiscoverSources.AbookLink,
            "7",
            [
                Item("100", 1, 1, postedAt: Now.AddDays(-3)),
                Item("101", 2, 1, postedAt: Now.AddDays(-1)),
                Item("102", 3, 1, postedAt: Now)
            ]);

        var removed = await repository.TrimSectionAsync(DiscoverSources.AbookLink, "7", 2);

        Assert.Equal(1, removed);
        var items = await repository.GetItemsAsync(DiscoverSources.AbookLink, ["7"]);
        Assert.Equal(["102", "101"], items.OrderByDescending(item => item.PostedAt).Select(item => item.ExternalId));
    }

    [Fact]
    public async Task PruneSections_ForgetsWhatIsNoLongerFollowed()
    {
        var options = Options();
        await using var db = new ListenArrDbContext(options);
        var repository = new EfDiscoverRepository(db);

        await repository.UpsertItemsAsync(DiscoverSources.AbookLink, "7", [Item("100", 1, 1)]);
        await repository.UpsertItemsAsync(DiscoverSources.AbookLink, "9", [Item("200", 1, 1)]);
        await repository.SaveSectionAsync(
            DiscoverSources.AbookLink, "9", "Crime", 1, null, false, null, Now);

        var removed = await repository.PruneSectionsAsync(DiscoverSources.AbookLink, ["7"]);

        Assert.Equal(2, removed);
        Assert.Empty(await repository.GetItemsAsync(DiscoverSources.AbookLink, ["9"]));
        Assert.Single(await repository.GetItemsAsync(DiscoverSources.AbookLink, ["7"]));
    }

    [Fact]
    public async Task SaveSection_RecordsProgressAndThenClearsTheErrorWhenOneSucceeds()
    {
        var options = Options();
        await using var db = new ListenArrDbContext(options);
        var repository = new EfDiscoverRepository(db);

        await repository.SaveSectionAsync(
            DiscoverSources.AudibleCharts, "1", "Science Fiction & Fantasy", 0, null, false, "It broke", Now);
        await repository.SaveSectionAsync(
            DiscoverSources.AudibleCharts, "1", "Science Fiction & Fantasy", 2, 100, false, null, Now.AddHours(1));

        var section = Assert.Single(await repository.GetSectionsAsync(DiscoverSources.AudibleCharts));
        Assert.Equal(2, section.PagesFetched);
        Assert.Equal(100, section.TotalItems);
        Assert.Null(section.LastError);
    }

    [Fact]
    public async Task Shelve_MovesALookedUpPostUnderItsSection_AndTheSourceStillKnowsItHoldsIt()
    {
        var options = Options();
        await using var db = new ListenArrDbContext(options);
        var repository = new EfDiscoverRepository(db);
        await repository.UpsertItemsAsync(
            DiscoverSources.UsenetIndex, "posts", [Item("p1", 1, 1, title: "Horror one"), Item("p2", 2, 1, title: "Romance"), Item("p3", 3, 1, title: "Horror two")]);
        await repository.UpsertItemsAsync(DiscoverSources.AbookLink, "43", [Item("p1", 1, 1, title: "Horror one")]);
        var first = (await repository.GetItemsAsync(DiscoverSources.UsenetIndex, ["posts"])).Single(item => item.ExternalId == "p1");

        // One post, just looked up.
        Assert.Equal(1, await repository.ShelveAsync(DiscoverSources.UsenetIndex, _ => "666", first.Id));
        Assert.Equal(
            new Dictionary<string, int> { ["posts"] = 2, ["666"] = 1 },
            await repository.CountBySectionAsync(DiscoverSources.UsenetIndex));

        // Then all of them, as when the followed genres change. One already in place does not count as moved.
        var moved = await repository.ShelveAsync(
            DiscoverSources.UsenetIndex, item => item.Book.Title.StartsWith("Horror", StringComparison.Ordinal) ? "666" : "posts", null);

        Assert.Equal(1, moved);
        Assert.Equal(["p1", "p3"], (await repository.GetItemsAsync(DiscoverSources.UsenetIndex, ["666"])).Select(item => item.ExternalId).Order());
        Assert.Equal(["p1", "p2", "p3"], (await repository.GetExternalIdsAsync(DiscoverSources.UsenetIndex)).Order());
        Assert.Equal(3, (await repository.GetSourceItemsAsync(DiscoverSources.UsenetIndex)).Count);

        // Another source's rows are its own.
        Assert.Equal("43", Assert.Single(await repository.GetSourceItemsAsync(DiscoverSources.AbookLink)).SectionId);
    }

    [Fact]
    public async Task Shelve_RemovesAnItemNoSectionIsNamedFor()
    {
        var options = Options();
        await using var db = new ListenArrDbContext(options);
        var repository = new EfDiscoverRepository(db);
        await repository.UpsertItemsAsync(
            DiscoverSources.UsenetIndex, "posts", [Item("p1", 1, 1, title: "A book"), Item("p2", 2, 1, title: "kR7mWq2ZxLp9")]);

        var changed = await repository.ShelveAsync(
            DiscoverSources.UsenetIndex, item => item.Book.Title == "A book" ? "posts" : null, null);

        Assert.Equal(1, changed);
        Assert.Equal(["p1"], await repository.GetExternalIdsAsync(DiscoverSources.UsenetIndex));
    }

    private static DiscoverItem Item(
        string externalId,
        int rank,
        int page,
        bool enriched = true,
        string title = "A book",
        DateTime? postedAt = null,
        DateTime? firstSeen = null) =>
        new()
        {
            Source = string.Empty,
            SectionId = string.Empty,
            ExternalId = externalId,
            Rank = rank,
            Page = page,
            Enriched = enriched,
            PostedAt = postedAt,
            FirstSeenAt = firstSeen ?? Now,
            UpdatedAt = firstSeen ?? Now,
            Book = new DiscoverBook { Title = title }
        };
}
