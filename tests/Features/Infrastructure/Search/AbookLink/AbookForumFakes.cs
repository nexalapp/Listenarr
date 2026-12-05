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
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Listenarr.Application.Search.AbookLink;
using Listenarr.Application.Search.Guards;
using Listenarr.Infrastructure.HostedServices;
using Listenarr.Infrastructure.Search.AbookLink;
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Infrastructure.Search.AbookLink
{
    /// <summary>Routing that says what it was told to.</summary>
    internal sealed record FixedRouting(AbookSite Search = AbookSite.Old, AbookSite Boards = AbookSite.Old)
        : IAbookSiteRouting;

    /// <summary>The gates a test supplies, handed out by forum.</summary>
    internal sealed class FixedGates(params IAbookReleaseGate[] gates) : IAbookReleaseGates
    {
        public IAbookReleaseGate For(AbookSite site) => gates.Single(gate => gate.Site == site);
    }

    /// <summary>A clock a test moves by hand.</summary>
    internal sealed class HandClock(DateTime start) : TimeProvider
    {
        public DateTime Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    /// <summary>One discussion on the stand-in forum.</summary>
    internal sealed class FakeDiscussion
    {
        public required int Id { get; init; }
        public required int FirstPostId { get; init; }
        public required string Title { get; init; }
        public string Board { get; init; } = "science-fiction-7";
        public DateTime CreatedAt { get; init; } = new(2026, 12, 5, 15, 14, 44, DateTimeKind.Utc);
        public DateTime? EditedAt { get; init; }
        public int Comments { get; init; } = 3;
        public string SearchString { get; init; } = "0a1b2c3d4e5f60718293a4b5c6d7e8f9";

        /// <summary>Whether the account has yet to thank it, which is what keeps the details shut.</summary>
        public bool Locked { get; set; } = true;
    }

    /// <summary>
    /// The new forum, as much of it as is talked to, answering as the real one was
    /// seen to on 2026-12-05.
    ///
    /// <para>
    /// The part worth having a stand-in for is how it treats a caller it does not
    /// know: no error, just a guest's answers - 403 on its own routes, 404 for a
    /// discussion, and for a listing or a search a 200 with an empty list.
    /// </para>
    /// </summary>
    internal sealed partial class FakeNewForum
    {
        [GeneratedRegex(@"^/api/discussions/(\d+)$")]
        private static partial Regex OneDiscussion();

        [GeneratedRegex(@"^/api/posts/(\d+)$")]
        private static partial Regex OnePost();

        [GeneratedRegex(@"filter\[(q|tag)\]=([^&]*)")]
        private static partial Regex Filter();

        [GeneratedRegex(@"page\[offset\]=(\d+)")]
        private static partial Regex Offset();

        private int _issued;

        /// <summary>What the forum takes as the account's password.</summary>
        public string Password { get; set; } = "right";

        public HashSet<string> LiveTokens { get; } = [];

        public List<FakeDiscussion> Discussions { get; } = [];

        /// <summary>Every request, as "METHOD path-and-query".</summary>
        public List<string> Requests { get; } = [];

        /// <summary>The body of each write, in order.</summary>
        public List<string> Written { get; } = [];

        public string Boards { get; set; } = """
            {"categories":[
              {"key":"site","title":"Site","boards":[
                {"id":2,"name":"Announcements","slug":"announcements","topics":14,"children":[]}]},
              {"key":"books","title":"Book Posts","boards":[
                {"id":6,"name":"Science Fiction","slug":"science-fiction-7","topics":12443,"children":[
                  {"id":31,"name":"Steampunk","slug":"steampunk-42","topics":310,"children":[]}]},
                {"id":7,"name":"Horror","slug":"horror-8","topics":6120,"children":[]}]}],
             "requestsSlug":"requests-21"}
            """;

        public int SignIns => Requests.Count(request => request == "POST /api/token");

        public int Thanks => Requests.Count(request => request.StartsWith("PATCH /api/posts/", StringComparison.Ordinal));

        /// <summary>Ends every session, as the forum does to one left idle for an hour.</summary>
        public void ForgetEverySession() => LiveTokens.Clear();

        public FlarumAbookClient Client(
            FlarumSession session,
            TimeProvider clock,
            string settings = """{"abook_username":"reader","abook_password":"right"}""")
        {
            var indexers = new Mock<IIndexerRepository>();
            indexers.Setup(repository => repository.GetAllAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync([
                    new Indexer { Id = 1, Name = "Abook.link", Implementation = "AbookLink", AdditionalSettings = settings }
                ]);

            var secrets = new Mock<ISecretProtector>();
            secrets.Setup(protector => protector.Unprotect(It.IsAny<string>())).Returns<string>(value => value);

            return new FlarumAbookClient(
                new HttpClient(new DelegatingHandlerMock(HandleAsync)),
                session,
                indexers.Object,
                secrets.Object,
                new LaneRegistry(),
                new NewAbookForumAvailability(
                    new NewAbookForumOutage(), Mock.Of<IToastService>(), clock,
                    NullLogger<NewAbookForumAvailability>.Instance),
                clock,
                NullLogger<FlarumAbookClient>.Instance);
        }

        private async Task<HttpResponseMessage> HandleAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            var path = uri.AbsolutePath;
            var query = Uri.UnescapeDataString(uri.Query);
            Requests.Add($"{request.Method} {path}{query}");

            Assert.Equal("abook.link", uri.Host);

            if (request.Method == HttpMethod.Post && path == "/api/token")
            {
                using var sent = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                if (sent.RootElement.GetProperty("password").GetString() != Password)
                {
                    return Error(HttpStatusCode.Unauthorized, "not_authenticated");
                }

                var token = $"token-{++_issued}";
                LiveTokens.Add(token);
                return Json(new { token, userId = "12" });
            }

            var member = request.Headers.TryGetValues("Authorization", out var values)
                && values.Single() is { } header
                && header.StartsWith("Token ", StringComparison.Ordinal)
                && LiveTokens.Contains(header["Token ".Length..]);

            if (path.StartsWith("/api/abook/", StringComparison.Ordinal))
            {
                if (!member)
                {
                    return Error(HttpStatusCode.Forbidden, "permission_denied");
                }

                return path == "/api/abook/boards"
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Boards) }
                    : Json(new { items = new[] { new { id = 1, title = "Something recent" } } });
            }

            if (OnePost().Match(path) is { Success: true } post && request.Method == HttpMethod.Patch)
            {
                Written.Add(await request.Content!.ReadAsStringAsync(ct));
                if (!member)
                {
                    return Error(HttpStatusCode.Forbidden, "permission_denied");
                }

                var postId = int.Parse(post.Groups[1].Value);
                if (Discussions.FirstOrDefault(candidate => candidate.FirstPostId == postId) is not { } liked)
                {
                    return Error(HttpStatusCode.NotFound, "not_found");
                }

                liked.Locked = false;
                return Json(new { data = PostOf(liked) });
            }

            if (OneDiscussion().Match(path) is { Success: true } one)
            {
                var id = int.Parse(one.Groups[1].Value);
                return member && Discussions.FirstOrDefault(candidate => candidate.Id == id) is { } found
                    ? Json(new { data = DataOf(found), included = new[] { PostOf(found) } })
                    : Error(HttpStatusCode.NotFound, "not_found");
            }

            if (path == "/api/discussions")
            {
                var shown = member ? Discussions.AsEnumerable() : [];
                if (Filter().Match(query) is { Success: true } filter)
                {
                    var value = filter.Groups[2].Value;
                    shown = filter.Groups[1].Value == "tag"
                        ? shown.Where(discussion => discussion.Board == value)
                        : shown.Where(discussion =>
                            value.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word =>
                                discussion.Title.Contains(word, StringComparison.OrdinalIgnoreCase)));
                }

                if (Offset().Match(query) is { Success: true } offset)
                {
                    shown = shown.Skip(int.Parse(offset.Groups[1].Value));
                }

                var page = shown.ToList();
                return Json(new
                {
                    data = page.Select(DataOf).ToArray(),
                    included = query.Contains("include=firstPost", StringComparison.Ordinal)
                        ? page.Select(PostOf).ToArray()
                        : [],
                    meta = new { page = new { total = page.Count, offset = 0, limit = 50 } }
                });
            }

            return Error(HttpStatusCode.NotFound, "not_found");
        }

        private static object DataOf(FakeDiscussion discussion) => new
        {
            type = "discussions",
            id = discussion.Id.ToString(),
            attributes = new
            {
                title = discussion.Title,
                slug = "a-slug",
                commentCount = discussion.Comments,
                createdAt = discussion.CreatedAt.ToString("yyyy-MM-ddTHH:mm:ss+00:00"),
                isSticky = false
            },
            relationships = new
            {
                firstPost = new { data = new { type = "posts", id = discussion.FirstPostId.ToString() } }
            }
        };

        private static object PostOf(FakeDiscussion discussion) => new
        {
            type = "posts",
            id = discussion.FirstPostId.ToString(),
            attributes = new
            {
                number = 1,
                createdAt = discussion.CreatedAt.ToString("yyyy-MM-ddTHH:mm:ss+00:00"),
                contentType = "comment",
                contentHtml = Html(discussion),
                editedAt = discussion.EditedAt?.ToString("yyyy-MM-ddTHH:mm:ss+00:00"),
                canLike = true,
                likesCount = 3
            }
        };

        /// <summary>
        /// A release as the forum renders it: the NFO as it always read, and the box
        /// that is shut until the post is thanked.
        /// </summary>
        public static string Html(FakeDiscussion discussion) =>
            "<p><strong>General Information</strong><br>===================<br>Title: A Book<br>"
            + "Author: An Author<br>Read By: A Reader</p>"
            + (discussion.Locked
                ? "<div class=\"bbcode-hide-content bbcode-hide-content--like abook-gate abook-gate-locked\">"
                  + "<div class=\"abook-gate-lbl\"><span class=\"abook-gate-badge\">Hidden until thanked</span> "
                  + "Say thanks on this post to reveal the release details.</div></div>"
                : "<div class=\"bbcode-hide-content bbcode-hide-content--like abook-gate abook-gate-open\">"
                  + "<div class=\"abook-gate-lbl\"><span class=\"abook-gate-badge abook-gate-badge--open\">Unlocked</span></div>"
                  + "<div class=\"abook-gate-body\"><p><span class=\"abook-color-ink\">Search:</span></p>"
                  + $"<pre><code>{discussion.SearchString}</code></pre></div></div>");

        private static HttpResponseMessage Json(object body) =>
            new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(body)) };

        private static HttpResponseMessage Error(HttpStatusCode status, string code) =>
            new(status)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new { errors = new[] { new { status = ((int)status).ToString(), code } } }))
            };
    }
}
