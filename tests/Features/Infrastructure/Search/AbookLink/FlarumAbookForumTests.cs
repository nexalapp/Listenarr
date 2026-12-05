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
using Listenarr.Application.Search.AbookLink;
using Listenarr.Infrastructure.Search.AbookLink;
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Infrastructure.Search.AbookLink
{
    /// <summary>
    /// Reading the new forum at abook.link, and above all not mistaking being signed
    /// out of it for an answer.
    ///
    /// <para>
    /// The forum does not refuse a caller whose token has lapsed. It answers as it
    /// would a guest, and a guest's answer to a search is a 200 with an empty list -
    /// the same thing it says when nothing was posted. Believed, that reports every
    /// wanted book as absent for as long as nobody notices, which is how two dead
    /// services were hidden here before.
    /// </para>
    /// </summary>
    [Trait("Name", "FlarumAbookForumTests")]
    [Trait("Category", "AbookLink")]
    public sealed class FlarumAbookForumTests : BaseTests
    {
        private static readonly DateTime Now = new(2026, 12, 5, 18, 0, 0, DateTimeKind.Utc);

        private readonly FakeNewForum _site = new();
        private readonly FlarumSession _session = new();
        private readonly HandClock _clock = new(Now);

        private FlarumAbookForum Forum(string? settings = null) => new(
            settings is null ? _site.Client(_session, _clock) : _site.Client(_session, _clock, settings),
            _clock,
            NullLogger<FlarumAbookForum>.Instance);

        private FakeDiscussion Posted(int id, string title, bool locked = true, string board = "science-fiction-7")
        {
            var discussion = new FakeDiscussion
            {
                Id = id,
                FirstPostId = id + 19062,
                Title = title,
                Locked = locked,
                Board = board
            };
            _site.Discussions.Add(discussion);
            return discussion;
        }

        [Fact]
        public async Task ASearchSignsInOnce_AndReadsEveryHitFromTheOneAnswer()
        {
            Posted(102456, "An Author - A Book (2025)");
            Posted(94704, "An Author - Another Book (2008) (64k)", locked: false);
            Posted(33213, "Somebody Else - Unrelated (2015)");

            var first = await Forum().SearchAsync("An Author", 5);
            var second = await Forum().SearchAsync("An Author", 5);

            Assert.True(first.Succeeded);
            Assert.Equal(2, first.HitCount);
            Assert.Equal([102456, 94704], first.Candidates.Select(candidate => candidate.TopicId));

            // Each hit's post came inside the search's own answer: nothing was opened
            // one topic at a time, and the token from the first search served the second.
            Assert.Equal(1, _site.SignIns);
            Assert.Equal(2, _site.Requests.Count(request => request.StartsWith("GET /api/discussions", StringComparison.Ordinal)));
            Assert.True(second.Succeeded);

            var shut = first.Candidates[0].Post;
            Assert.Equal("A Book", shut.Title);
            Assert.Equal("An Author", shut.Author);
            Assert.False(shut.CanGrab);

            var open = first.Candidates[1].Post;
            Assert.True(open.CanGrab);
            Assert.Equal("0a1b2c3d4e5f60718293a4b5c6d7e8f9", open.SearchString);
        }

        [Fact]
        public async Task OnlyTheWordsOfASearchAreSent()
        {
            Posted(102456, "An Author - Sci Fi Stories: Volume 2 (2025)");

            var found = await Forum().SearchAsync("An Author - \"Sci-Fi\" Stories: Volume 2 (+2025)", 5);

            // In the forum's full-text search a hyphen, a quote and a plus are
            // instructions: sent as typed, "Sci-Fi" asks for "Sci" without "Fi".
            Assert.Equal(1, found.HitCount);
            Assert.Contains(
                "GET /api/discussions?filter[q]=An Author Sci Fi Stories Volume 2 2025&include=firstPost&page[limit]=50",
                _site.Requests);

            var nothing = await Forum().SearchAsync(" -- ", 5);
            Assert.False(nothing.Succeeded);
            Assert.Equal(1, _site.Requests.Count(request => request.Contains("filter[q]", StringComparison.Ordinal)));
        }

        [Theory]
        // Measured against the forum: a word with an apostrophe in it finds nothing,
        // and the same word broken at the apostrophe finds the post.
        [InlineData("A Lich's Love Michael Chatfield", "A Lich s Love Michael Chatfield")]
        [InlineData("The Things They Carried Tim O'Brien", "The Things They Carried Tim O Brien")]
        [InlineData("Ender\u2019s Game", "Ender s Game")]
        public async Task AnApostropheIsABreakBetweenWords(string asked, string sent)
        {
            await Forum().SearchAsync(asked, 5);

            Assert.Contains(
                $"GET /api/discussions?filter[q]={sent}&include=firstPost&page[limit]=50",
                _site.Requests);
        }

        [Fact]
        public async Task ASearchHitSaysWhenItsPostWentUp()
        {
            Posted(102456, "An Author - A Book (2025)");

            var hit = Assert.Single((await Forum().SearchAsync("An Author", 5)).Candidates);

            Assert.Equal(new DateTime(2026, 12, 5, 15, 14, 44, DateTimeKind.Utc), hit.PostedAt);
        }

        [Fact]
        public async Task AnEmptyAnswerFromASessionTheForumHasForgottenIsNotBelieved()
        {
            Posted(102456, "An Author - A Book (2025)");
            Assert.Equal(1, (await Forum().SearchAsync("An Author", 5)).HitCount);

            // An hour unused and the forum drops the session without a word: the same
            // search now comes back empty, with a 200 on it.
            _site.ForgetEverySession();
            _clock.Now = Now.AddHours(2);

            var later = await Forum().SearchAsync("An Author", 5);

            Assert.True(later.Succeeded);
            Assert.Equal(1, later.HitCount);
            Assert.Equal(2, _site.SignIns);
            Assert.Contains("GET /api/abook/recent-releases?limit=1", _site.Requests);
        }

        [Fact]
        public async Task AnEmptyAnswerFromALiveSessionIsAnAnswer()
        {
            Posted(102456, "An Author - A Book (2025)");
            await Forum().SearchAsync("An Author", 5);
            _clock.Now = Now.AddMinutes(20);

            var nothing = await Forum().SearchAsync("Nobody Wrote This", 5);

            // Checked, found to be signed in still, and so taken at its word - without
            // signing in a second time.
            Assert.True(nothing.Succeeded);
            Assert.Equal(0, nothing.HitCount);
            Assert.Equal(1, _site.SignIns);
            Assert.Contains("GET /api/abook/recent-releases?limit=1", _site.Requests);
        }

        [Fact]
        public async Task ATopicThatIsNotThereIsSaidToBeMissing_NotMistakenForBeingSignedOut()
        {
            var missing = await Forum().GetTopicAsync(115056);

            Assert.False(missing.Succeeded);
            Assert.Contains("nothing at that address", missing.Reason);
            Assert.Equal(1, _site.SignIns);
        }

        [Fact]
        public async Task ARefusedSignInIsNotRepeated_BecauseWrongPasswordsLockTheLogin()
        {
            _site.Password = "something-else";
            Posted(102456, "An Author - A Book (2025)");

            var first = await Forum().SearchAsync("An Author", 5);
            var second = await Forum().GetTopicAsync(102456);
            var boards = await Forum().ListBoardsAsync();

            Assert.False(first.Succeeded);
            Assert.False(second.Succeeded);
            Assert.False(boards.Succeeded);
            Assert.Contains("did not accept the username and password", first.Reason);
            Assert.Contains("19:00 UTC", first.Reason);

            // Three questions, one sign-in: the forum locks a login after five wrong
            // passwords in a minute, and a queue of books would get there in a second.
            Assert.Equal(1, _site.SignIns);

            // Past the hour it is tried once more, in case the password was put right
            // on the forum's side.
            _clock.Now = Now.AddMinutes(61);
            await Forum().SearchAsync("An Author", 5);
            Assert.Equal(2, _site.SignIns);
        }

        [Fact]
        public async Task ANewPasswordIsTriedAtOnce_WithoutWaitingOutTheRefusal()
        {
            _site.Password = "the-new-forums-own";
            Posted(102456, "An Author - A Book (2025)");

            Assert.False((await Forum().SearchAsync("An Author", 5)).Succeeded);

            var corrected = await Forum(
                """{"abook_username":"reader","abook_password":"right","abook_new_password":"the-new-forums-own"}""")
                .SearchAsync("An Author", 5);

            Assert.True(corrected.Succeeded);
            Assert.Equal(2, _site.SignIns);
        }

        [Fact]
        public async Task WithNoAccountStored_NothingIsAskedOfTheForum()
        {
            var result = await Forum("""{"abook_session_cookie":"PHPSESSID=old-forum-only"}""").SearchAsync("dune", 5);

            Assert.False(result.Succeeded);
            Assert.Equal(FlarumAbookClient.NotConfigured, result.Reason);
            Assert.Empty(_site.Requests);
        }

        [Fact]
        public async Task ABoardIsKnownByTheNumberItHadOnTheOldForum()
        {
            var boards = await Forum().ListBoardsAsync();

            Assert.True(boards.Succeeded);
            Assert.Equal(
                ["announcements", "7", "42", "8"],
                boards.Items.Select(board => board.Id));
            Assert.Equal("Steampunk", boards.Items.Single(board => board.Id == "42").Name);
            Assert.Equal(12443, boards.Items.Single(board => board.Id == "7").Topics);
        }

        [Fact]
        public async Task ABoardsNewestPostsAreAskedForByItsTag_APageAtATime()
        {
            Posted(112481, "An Author - A Book (2026)");
            Posted(112470, "An Author - In Another Board (2026)", board: "horror-8");

            var first = await Forum().BoardTopicsAsync("7", 1);
            await Forum().BoardTopicsAsync("7", 3);

            Assert.True(first.Succeeded);
            var topic = Assert.Single(first.Items);
            Assert.Equal(112481, topic.TopicId);
            Assert.Equal("An Author - A Book (2026)", topic.Subject);
            Assert.Equal("7", topic.BoardId);
            Assert.Equal("Science Fiction", topic.BoardName);
            Assert.Equal(2, topic.Replies);
            Assert.Equal(new DateTime(2026, 12, 5, 15, 14, 44, DateTimeKind.Utc), topic.PostedAt);

            Assert.Contains(
                "GET /api/discussions?filter[tag]=science-fiction-7&sort=-createdAt&page[limit]=20&page[offset]=0",
                _site.Requests);
            Assert.Contains(
                "GET /api/discussions?filter[tag]=science-fiction-7&sort=-createdAt&page[limit]=20&page[offset]=40",
                _site.Requests);

            // The board list was read once for both pages.
            Assert.Equal(1, _site.Requests.Count(request => request == "GET /api/abook/boards"));
        }

        [Fact]
        public async Task ABoardTheForumDoesNotHaveIsSaidSo()
        {
            var listing = await Forum().BoardTopicsAsync("999", 1);

            Assert.False(listing.Succeeded);
            Assert.Contains("no board known as 999", listing.Reason);
        }

        [Theory]
        // Two boards ending in the same number: neither can be known by it.
        [InlineData("top-10", "classics-10", "top-10", "classics-10")]
        [InlineData("classics-10", "horror-8", "10", "8")]
        public void ANumberSharedByTwoBoardsNamesNeither(string one, string other, string firstId, string secondId)
        {
            var byId = FlarumForumJson.ById([new FlarumBoard(one, "One", 1), new FlarumBoard(other, "Other", 2)]);

            Assert.Equal("One", byId[firstId].Name);
            Assert.Equal("Other", byId[secondId].Name);
        }

        [Fact]
        public void AShutBoxSaysNothingThePostParserReads()
        {
            var shut = new FakeDiscussion { Id = 1, FirstPostId = 2, Title = "An Author - A Book (2025)" };
            var html = FakeNewForum.Html(shut);

            var text = FlarumPostHtml.ToText(html);
            var post = AbookPostParser.Parse(text, shut.Title);

            Assert.True(FlarumPostHtml.IsLocked(html));
            Assert.DoesNotContain("Hidden until thanked", text);
            Assert.False(post.CanGrab);
            Assert.Equal("An Author", post.Author);
        }

        [Fact]
        public void AnOpenBoxReadsAsTheOldForumsHiddenContent_SearchStringAndPassword()
        {
            const string html =
                "<p><strong>General Information</strong><br>===================<br>Title: A Book<br>Author: An Author</p>"
                + "<div class=\"bbcode-hide-content bbcode-hide-content--like abook-gate abook-gate-open\">"
                + "<div class=\"abook-gate-lbl\"><span class=\"abook-gate-badge abook-gate-badge--open\">Unlocked</span></div>"
                + "<div class=\"abook-gate-body\"><p><span class=\"abook-color-ink\">Search:</span></p>"
                + "<pre><code>0a1b2c3d4e5f6071</code></pre>"
                + "<p><span class=\"abook-color-ink\">Password:</span></p><pre><code>s3cr&amp;t</code></pre></div></div>";

            var post = AbookPostParser.Parse(FlarumPostHtml.ToText(html), "An Author - A Book (2025)");

            Assert.False(FlarumPostHtml.IsLocked(html));
            Assert.Equal("0a1b2c3d4e5f6071", post.SearchString);
            Assert.Equal("s3cr&t", post.Password);
        }

        [Theory]
        [InlineData("""{"data":[],"included":[],"meta":{"page":{"total":0,"offset":0,"limit":1}},"links":[]}""", true)]
        [InlineData("""{"data":[{"type":"discussions","id":"1","attributes":{"title":"x"}}]}""", false)]
        [InlineData("""{"data":{"type":"discussions","id":"1"}}""", false)]
        [InlineData("""{"errors":[{"status":"403","code":"permission_denied"}]}""", false)]
        [InlineData("not json", false)]
        public void OnlyAListWithNothingInItIsEmpty(string json, bool empty) =>
            Assert.Equal(empty, FlarumForumJson.IsEmptyList(json));
    }
}
