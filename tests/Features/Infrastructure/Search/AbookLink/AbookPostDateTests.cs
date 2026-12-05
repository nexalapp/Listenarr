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
using Listenarr.Infrastructure.Search.AbookLink;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Infrastructure.Search.AbookLink
{
    /// <summary>
    /// Reading when a post was put up, from the page it is on.
    ///
    /// <para>
    /// The markup here is SMF 2.0's stock topic template, which is what the forum's
    /// other pages are built from. No topic page from the forum itself is in the
    /// repository - they are members-only - so what these pin is the reader against
    /// that template, and that it answers "unknown" for anything else.
    /// </para>
    /// </summary>
    [Trait("Name", "AbookPostDateTests")]
    [Trait("Category", "AbookLink")]
    public sealed class AbookPostDateTests : BaseTests
    {
        private static readonly DateTime Now = new(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

        private static string Post(int message, string on, string body = "Title: A Book", string edit = "") => $"""
            <div class="keyinfo">
              <h5 id="subject_{message}"><a href="https://old.abook.link/book/index.php?topic=71604.msg{message}#msg{message}" rel="nofollow">A Book</a></h5>
              <div class="smalltext">&#171; <strong>{on}</strong> &#187;</div>
              <div id="msg_{message}_quick_mod"></div>
            </div>
            <div class="post"><div class="inner" id="msg_{message}">{body}</div></div>
            <div class="moderatorbar">
              <div class="smalltext modified" id="modified_{message}">{edit}</div>
              <div class="smalltext reportlinks"><a href="#">Report to moderator</a></div>
            </div>
            """;

        [Fact]
        public void TheDateAboveTheFirstPostIsWhenItWasPosted()
        {
            var page = Post(900, " on:</strong> October 28, 2025, 03:37:30 AM<strong>");

            Assert.Equal(new DateTime(2025, 10, 28, 3, 37, 30), AbookPostDate.LastPutUp(page, Now));
        }

        [Fact]
        public void AnEditIsWhenItWasLastPutUp()
        {
            // A corrected copy is uploaded and the search string edited in place, so the
            // post describes an upload as new as its edit.
            var page = Post(900, " on:</strong> October 28, 2025, 03:37:30 AM<strong>",
                edit: "&#171; <em>Last Edit: October 29, 2025, 03:50:57 AM by Chev</em> &#187;");

            Assert.Equal(new DateTime(2025, 10, 29, 3, 50, 57), AbookPostDate.LastPutUp(page, Now));
        }

        [Fact]
        public void TodayIsReadAgainstTheClock()
        {
            var page = Post(900, " on:</strong> <strong>Today</strong> at 04:34:53 PM<strong>");

            Assert.Equal(new DateTime(2026, 12, 5, 16, 34, 53), AbookPostDate.LastPutUp(page, Now));
        }

        [Fact]
        public void AReplyDoesNotMakeAnOldPostNew()
        {
            // Somebody saying thank you last week has uploaded nothing. Neither their
            // post's date nor its edit is the release's.
            var page =
                Post(900, " on:</strong> March 02, 2022, 09:15:00 AM<strong>")
                + Post(901, "Reply #1 on:</strong> November 30, 2026, 10:11:12 AM<strong>",
                    body: "Thanks!",
                    edit: "&#171; <em>Last Edit: December 01, 2026, 08:00:00 AM by reader</em> &#187;");

            Assert.Equal(new DateTime(2022, 3, 2, 9, 15, 0), AbookPostDate.LastPutUp(page, Now));
        }

        [Theory]
        [InlineData("")]
        [InlineData("<html><body>Nothing that is a post.</body></html>")]
        [InlineData("""<div class="postinfo">28.10.2025</div><div class="inner" id="msg_900">Title: A Book</div>""")]
        public void APageThatDoesNotSayIsUnknown_NeverOld(string page) =>
            Assert.Null(AbookPostDate.LastPutUp(page, Now));

        [Fact]
        public void WhatWasReadCanBeShown_WhenItHeldNoDate()
        {
            var page = """<div class="postinfo">28.10.2025</div><div class="inner" id="msg_900">Title: A Book</div>""";

            var looked = AbookPostDate.WhereTheDateWasLookedFor(page);

            Assert.Contains("28.10.2025", looked);
            Assert.DoesNotContain("Title: A Book", looked);
        }

        [Theory]
        [InlineData("")]
        [InlineData("<html><body>The topic or board you are looking for appears to be missing.</body></html>")]
        public void APageWithNoPostOnItShowsNothing_BecauseItSaysNothingAboutTheLayout(string page) =>
            Assert.Null(AbookPostDate.WhereTheDateWasLookedFor(page));
    }
}
