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
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Listenarr.Infrastructure.Search.AbookLink
{
    /// <summary>One discussion as the new forum's API gives it.</summary>
    /// <param name="Id">The discussion's number, which is what its address carries.</param>
    /// <param name="Title"></param>
    /// <param name="CreatedAt">When it was posted, in UTC.</param>
    /// <param name="Replies">Posts after the first, where the answer counts them.</param>
    /// <param name="FirstPostId">
    /// The first post's own number, which is not the discussion's and is what a thank
    /// is pressed on.
    /// </param>
    /// <param name="ContentHtml">The first post, rendered, when the answer carried it.</param>
    /// <param name="EditedAt">When the first post was last changed, in UTC.</param>
    public sealed record FlarumDiscussion(
        int Id,
        string Title,
        DateTime? CreatedAt,
        int? Replies,
        int? FirstPostId,
        string? ContentHtml,
        DateTime? EditedAt);

    /// <summary>One board, which the new forum keeps as a tag.</summary>
    /// <param name="Slug">What a listing is asked for by.</param>
    /// <param name="Name"></param>
    /// <param name="Topics"></param>
    public sealed record FlarumBoard(string Slug, string Name, int? Topics);

    /// <summary>
    /// Reads the new forum's JSON. Kept apart from the requests so each shape can be
    /// tested against what the forum really sent.
    /// </summary>
    public static partial class FlarumForumJson
    {
        [GeneratedRegex(@"-(\d+)$")]
        private static partial Regex TrailingNumber();

        /// <summary>The token a sign-in answered with, or null.</summary>
        public static string? Token(string? json)
        {
            using var document = Root(json);
            return document is not null
                && document.RootElement.TryGetProperty("token", out var token)
                && token.ValueKind == JsonValueKind.String
                ? token.GetString()
                : null;
        }

        /// <summary>
        /// Whether a listing came back with nothing in it. That is also exactly what
        /// the forum sends a caller who is not signed in, so by itself it is not an
        /// answer.
        /// </summary>
        public static bool IsEmptyList(string? json)
        {
            using var document = Root(json);
            return document is not null
                && document.RootElement.TryGetProperty("data", out var data)
                && data.ValueKind == JsonValueKind.Array
                && data.GetArrayLength() == 0;
        }

        /// <summary>A listing or a search: every discussion, with its first post where included.</summary>
        public static IReadOnlyList<FlarumDiscussion> Discussions(string? json)
        {
            using var document = Root(json);
            if (document is null
                || !document.RootElement.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var posts = Posts(document.RootElement);
            var found = new List<FlarumDiscussion>();
            foreach (var item in data.EnumerateArray())
            {
                if (Discussion(item, posts) is { } discussion)
                {
                    found.Add(discussion);
                }
            }

            return found;
        }

        /// <summary>One discussion, asked for by number.</summary>
        public static FlarumDiscussion? Discussion(string? json)
        {
            using var document = Root(json);
            if (document is null
                || !document.RootElement.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            return Discussion(data, Posts(document.RootElement));
        }

        /// <summary>
        /// The boards, children beside their parents: a child is a board to follow
        /// like any other.
        /// </summary>
        public static IReadOnlyList<FlarumBoard> Boards(string? json)
        {
            using var document = Root(json);
            if (document is null
                || !document.RootElement.TryGetProperty("categories", out var categories)
                || categories.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var found = new List<FlarumBoard>();
            foreach (var category in categories.EnumerateArray())
            {
                if (category.TryGetProperty("boards", out var boards))
                {
                    AddBoards(boards, found);
                }
            }

            return found;
        }

        /// <summary>
        /// What each board is known by here.
        ///
        /// <para>
        /// The forum was built from the old one, and a board carried across kept the
        /// old board's number at the end of its slug: <c>science-fiction-7</c> is the
        /// old forum's board 7. That number is used wherever it names one board and
        /// only one, so the boards somebody follows are the same boards whichever
        /// forum is read. A board made since has no number and goes by its slug.
        /// </para>
        /// </summary>
        public static IReadOnlyDictionary<string, FlarumBoard> ById(IReadOnlyList<FlarumBoard> boards)
        {
            ArgumentNullException.ThrowIfNull(boards);

            var numbers = boards
                .Select(board => (board, number: OldNumber(board.Slug)))
                .ToList();
            var shared = numbers
                .Where(pair => pair.number is not null)
                .GroupBy(pair => pair.number!, StringComparer.Ordinal)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .ToHashSet(StringComparer.Ordinal);

            var byId = new Dictionary<string, FlarumBoard>(StringComparer.OrdinalIgnoreCase);
            foreach (var (board, number) in numbers)
            {
                var id = number is not null && !shared.Contains(number) ? number : board.Slug;
                byId.TryAdd(id, board);
            }

            return byId;
        }

        private static string? OldNumber(string slug) =>
            TrailingNumber().Match(slug) is { Success: true } match ? match.Groups[1].Value : null;

        private static void AddBoards(JsonElement boards, List<FlarumBoard> found)
        {
            if (boards.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var board in boards.EnumerateArray())
            {
                if (Text(board, "slug") is { Length: > 0 } slug && Text(board, "name") is { Length: > 0 } name)
                {
                    found.Add(new FlarumBoard(slug, name, Number(board, "topics")));
                }

                if (board.TryGetProperty("children", out var children))
                {
                    AddBoards(children, found);
                }
            }
        }

        private static FlarumDiscussion? Discussion(JsonElement item, Dictionary<string, JsonElement> posts)
        {
            if (Text(item, "id") is not { } idText
                || !int.TryParse(idText, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                || !item.TryGetProperty("attributes", out var attributes)
                || Text(attributes, "title") is not { Length: > 0 } title)
            {
                return null;
            }

            int? firstPostId = null;
            string? html = null;
            DateTime? editedAt = null;

            if (item.TryGetProperty("relationships", out var relationships)
                && relationships.TryGetProperty("firstPost", out var firstPost)
                && firstPost.TryGetProperty("data", out var reference)
                && reference.ValueKind == JsonValueKind.Object
                && Text(reference, "id") is { } postIdText)
            {
                if (int.TryParse(postIdText, NumberStyles.None, CultureInfo.InvariantCulture, out var postId))
                {
                    firstPostId = postId;
                }

                if (posts.TryGetValue(postIdText, out var post))
                {
                    html = Text(post, "contentHtml");
                    editedAt = Time(post, "editedAt");
                }
            }

            // The comment count includes the first post; a board listing shows replies.
            var comments = Number(attributes, "commentCount");
            return new FlarumDiscussion(
                id,
                title.Trim(),
                Time(attributes, "createdAt"),
                comments is { } count ? Math.Max(0, count - 1) : null,
                firstPostId,
                html,
                editedAt);
        }

        private static Dictionary<string, JsonElement> Posts(JsonElement root)
        {
            var posts = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            if (!root.TryGetProperty("included", out var included) || included.ValueKind != JsonValueKind.Array)
            {
                return posts;
            }

            foreach (var item in included.EnumerateArray())
            {
                if (Text(item, "type") == "posts"
                    && Text(item, "id") is { } id
                    && item.TryGetProperty("attributes", out var attributes))
                {
                    posts[id] = attributes;
                }
            }

            return posts;
        }

        private static JsonDocument? Root(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            try
            {
                var document = JsonDocument.Parse(json);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    return document;
                }

                document.Dispose();
                return null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static string? Text(JsonElement element, string property) =>
            element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(property, out var value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        private static int? Number(JsonElement element, string property) =>
            element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(property, out var value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out var number)
                ? number
                : null;

        private static DateTime? Time(JsonElement element, string property) =>
            Text(element, property) is { } text
            && DateTimeOffset.TryParse(
                text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
                ? parsed.UtcDateTime
                : null;
    }

    /// <summary>
    /// Turns a post from the new forum into the text the post parser already reads.
    ///
    /// <para>
    /// The post is the same NFO the old forum showed, and only the part hidden until
    /// thanked is marked up differently: a box that says "Hidden until thanked" while
    /// shut and, once open, holds the labels with each value in a code block. The old
    /// forum's page reads "Hidden content:" and "Code:" at those places, which is what
    /// the parser looks for, so the box is put into those words and nothing about the
    /// parser has to know there are two forums.
    /// </para>
    /// </summary>
    public static partial class FlarumPostHtml
    {
        [GeneratedRegex(
            @"<div class=""[^""]*\babook-gate-(?<state>open|locked)\b[^""]*"">\s*<div class=""abook-gate-lbl"">.*?</div>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline)]
        private static partial Regex GateLabel();

        [GeneratedRegex(@"<pre[^>]*>\s*<code[^>]*>", RegexOptions.IgnoreCase)]
        private static partial Regex CodeOpen();

        [GeneratedRegex(@"</code>\s*</pre>", RegexOptions.IgnoreCase)]
        private static partial Regex CodeClose();

        /// <summary>Whether the post still hides its release details from this account.</summary>
        public static bool IsLocked(string? contentHtml) =>
            contentHtml is not null
            && GateLabel().Matches(contentHtml).Any(match =>
                match.Groups["state"].Value.Equals("locked", StringComparison.OrdinalIgnoreCase));

        public static string ToText(string? contentHtml)
        {
            if (string.IsNullOrWhiteSpace(contentHtml))
            {
                return string.Empty;
            }

            // A shut box says nothing the parser should read; an open one starts the
            // payload.
            var html = GateLabel().Replace(contentHtml, match =>
                match.Groups["state"].Value.Equals("open", StringComparison.OrdinalIgnoreCase)
                    ? "<div>\nHidden content:\n"
                    : "<div>");

            html = CodeOpen().Replace(html, "\nCode:\n");
            html = CodeClose().Replace(html, "\n");

            return AbookPostHtml.ToText(html);
        }
    }
}
