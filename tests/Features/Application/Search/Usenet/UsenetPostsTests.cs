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

using Listenarr.Application.Search.Usenet;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Application.Search.Usenet
{
    /// <summary>
    /// Telling one post from the next with nothing to search for.
    ///
    /// <para>
    /// The subjects here are made up, in the shapes measured on the kept NZBs: a
    /// heading in front of the quoted file name with a bare "3/7" for the file's place;
    /// a bracketed place and a name shared by a set of archives; and a name chosen to
    /// say nothing. No real post is quoted.
    /// </para>
    /// </summary>
    [Trait("Name", "UsenetPostsTests")]
    [Trait("Category", "UsenetIndex")]
    public sealed class UsenetPostsTests : BaseTests
    {
        private const string Uploader = "uploader@example.test";

        private static IndexedFile File(long first, string subject, string poster = Uploader, int parts = 10) =>
            new($"{subject} yEnc (1/{parts})", poster, new DateTime(2026, 11, 1, 9, 0, 0, DateTimeKind.Utc),
                first, first + parts - 1, parts, parts, 7_000_000);

        [Fact]
        public void OnePostersBooksPostedBackToBackAreToldApartByTheirHeading()
        {
            var posts = UsenetPosts.Gather(
            [
                File(100, "Jane Roe - The Long Night (Unabridged 2019) 1/3 \"The Long Night.mp3\""),
                File(110, "Jane Roe - The Long Night (Unabridged 2019) 2/3 \"The Long Night.par2\""),
                File(120, "Jane Roe - The Long Night (Unabridged 2019) 3/3 \"tln-repair.vol00+01.par2\""),
                File(130, "Sam Poe - Glass Harbor (2021) 1/2 \"Glass Harbor.m4b\""),
                File(140, "Sam Poe - Glass Harbor (2021) 2/2 \"Glass Harbor.par2\""),
            ]);

            Assert.Equal(
                ["Jane Roe - The Long Night (Unabridged 2019)", "Sam Poe - Glass Harbor (2021)"],
                posts.Select(post => post.Name).Order());

            // Whole, repair set included, though that one's file name shares nothing with the book's.
            Assert.Equal(3, posts.Single(post => post.Name.StartsWith("Jane", StringComparison.Ordinal)).Release.Files.Count);
        }

        [Fact]
        public void ASetOfArchivesWithNothingInFrontOfTheirNamesIsOnePost_NamedByWhatTheNamesShare()
        {
            var post = Assert.Single(UsenetPosts.Gather(
            [
                File(100, "[01/04] - \"Jane Roe - The Long Night.part01.rar\""),
                File(110, "[02/04] - \"Jane Roe - The Long Night.part02.rar\""),
                File(120, "[03/04] - \"Jane Roe - The Long Night.par2\""),
                File(130, "[04/04] - \"Jane Roe - The Long Night.vol00+02.par2\""),
            ]));

            Assert.Equal("Jane Roe - The Long Night", post.Name);
            Assert.Equal(4, post.Release.Files.Count);
        }

        [Fact]
        public void APostNamedToSayNothingIsNotListed()
        {
            Assert.Empty(UsenetPosts.Gather(
            [
                File(100, "[1/3] - \"q8f3k29dk2l0s9d8f7x.part1.rar\""),
                File(110, "[2/3] - \"q8f3k29dk2l0s9d8f7x.part2.rar\""),
                File(120, "[3/3] - \"q8f3k29dk2l0s9d8f7x.par2\""),
            ]));
        }

        [Fact]
        public void ARepairSetThatMatchedNothingIsNotAReleaseOfItsOwn()
        {
            var post = Assert.Single(UsenetPosts.Gather(
            [
                File(100, "\"Jane Roe - The Long Night.mp3\""),
                File(110, "\"Long Night repair blocks.par2\""),
                File(120, "\"Long Night repair blocks.vol00+01.par2\""),
            ]));

            Assert.Equal("Jane Roe - The Long Night", post.Name);
        }

        [Fact]
        public void TheSameNameFarApartInTheGroupIsTheBookPostedTwice()
        {
            var posts = UsenetPosts.Gather(
            [
                File(100, "Jane Roe - The Long Night (2019) 1/1 \"The Long Night.mp3\""),
                File(900_000, "Jane Roe - The Long Night (2019) 1/1 \"The Long Night.mp3 \""),
            ]);

            Assert.Equal(2, posts.Count);
        }

        [Fact]
        public void TwoPeoplePostingTheSameNameAreTwoPosts()
        {
            var posts = UsenetPosts.Gather(
            [
                File(100, "\"Jane Roe - The Long Night.m4b\""),
                File(110, "\"Jane Roe - The Long Night.m4b\"", poster: "another@example.test"),
            ]);

            Assert.Equal(2, posts.Count);
        }

        [Theory]
        [InlineData("Jane Roe - The Long Night", true)]
        [InlineData("Jane.Roe-The.Long.Night-2019-AUDiOBOOK", true)]
        [InlineData("q8f3k29dk2l0s9d8f7x", false)]
        [InlineData("Audiobooks", false)]
        [InlineData("4f9a 22b1 77c0 0d3e", false)]
        [InlineData("xkcd bnmp wrts qqzz", false)]
        [InlineData("Jane Roe - Night Watch 03 - The Long Night (2019) 64k", true)]
        [InlineData("Ann McRoe - The Long Night", true)]
        // What the group is made of: the shapes of 99.8% of its posts, each a
        // generated run such as a forum post gives out as its search string. Three
        // letters in a row turn up in any of them, which is all the first rule asked.
        [InlineData("[kR7mWqa2ZxoLp9TbeY4]", false)]
        [InlineData("aBe3dEfo9GhIujK2LmiNo", false)]
        [InlineData("TocXwaQbZerLimNopKud", false)]
        [InlineData("abook.sfi-gHa1jKe2mNo3pQu", false)]
        public void ANameIsListedOnlyWhenItWasWrittenToBeRead(string name, bool expected) =>
            Assert.Equal(expected, UsenetPosts.ReadsAsWords(name));

        [Fact]
        public void ANameWrittenAsTheForumWritesItsTopicsGivesItsAuthorAndTitle()
        {
            var named = UsenetPostTitle.Parse("Jane Roe - The Long Night (2019)");

            Assert.Equal(("Jane Roe", "The Long Night", 2019), (named.Author, named.Title, named.Year));
        }

        [Fact]
        public void ANameRunTogetherWithDotsAndDashesIsReadUpToWhereItStopsBeingAboutTheBook()
        {
            var named = UsenetPostTitle.Parse("Jane.Roe-The.Long.Night-2019-AUDiOBOOK-MP3-GRP");

            Assert.Equal(("Jane Roe", "The Long Night", 2019), (named.Author, named.Title, named.Year));
        }

        [Theory]
        [InlineData("The Long Night", "The Long Night")]
        [InlineData("The_Long.Night", "The Long Night")]
        public void ANameWithNoAuthorInItIsTakenWholeAsTheTitle(string name, string title)
        {
            var named = UsenetPostTitle.Parse(name);

            Assert.Equal((title, null), (named.Title, named.Author));
        }
    }
}
