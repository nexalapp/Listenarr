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
using System.Text.RegularExpressions;
using Listenarr.Application.Search.AbookLink;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.Search.AbookLink
{
    /// <summary>
    /// The new forum at abook.link, read through its API.
    ///
    /// <para>
    /// Its numbers are its own. It was built from the old forum's posts and gave each
    /// a new one, so a topic number from here means nothing on the old forum and the
    /// other way about; everything this returns is marked as the new forum's by
    /// whoever carries it on (<see cref="AbookTopicRef"/>).
    /// </para>
    /// </summary>
    public sealed partial class FlarumAbookForum(
        FlarumAbookClient client,
        TimeProvider time,
        ILogger<FlarumAbookForum> logger) : IAbookForum
    {
        [GeneratedRegex(@"[^\p{L}\p{N}\p{M}_]+")]
        private static partial Regex NotAWord();

        /// <summary>How many discussions a board page is asked for, which is what the old forum shows.</summary>
        private const int TopicsPerBoardPage = 20;

        /// <summary>The most a search may ask for, and the most the forum gives.</summary>
        private const int SearchLimit = 50;

        /// <summary>How long the board list is kept: boards are made a few times a year.</summary>
        private static readonly TimeSpan BoardsKeptFor = TimeSpan.FromHours(6);

        public AbookSite Site => AbookSite.New;

        public async Task<AbookListingResult<AbookBoard>> ListBoardsAsync(CancellationToken ct = default)
        {
            var (boards, reason) = await BoardsAsync(ct);
            if (boards is null)
            {
                return AbookListingResult<AbookBoard>.Failed(reason ?? "abook.link's board list could not be read.");
            }

            return new AbookListingResult<AbookBoard>(
                true,
                boards.Select(pair => new AbookBoard(pair.Key, pair.Value.Name, pair.Value.Topics)).ToList(),
                null);
        }

        public async Task<AbookListingResult<AbookTopicListing>> BoardTopicsAsync(
            string boardId,
            int page,
            CancellationToken ct = default)
        {
            var (boards, reason) = await BoardsAsync(ct);
            if (boards is null)
            {
                return AbookListingResult<AbookTopicListing>.Failed(
                    reason ?? "abook.link's board list could not be read.");
            }

            if (!boards.TryGetValue(boardId, out var board))
            {
                return AbookListingResult<AbookTopicListing>.Failed(
                    $"abook.link's new forum has no board known as {boardId}.");
            }

            var offset = Math.Max(0, page - 1) * TopicsPerBoardPage;
            var response = await client.GetAsync(
                $"api/discussions?filter[tag]={Uri.EscapeDataString(board.Slug)}&sort=-createdAt"
                + $"&page[limit]={TopicsPerBoardPage}&page[offset]={offset}",
                ct);

            if (!response.Succeeded)
            {
                return AbookListingResult<AbookTopicListing>.Failed(
                    response.Reason ?? $"abook.link board {boardId} could not be read.");
            }

            var topics = FlarumForumJson.Discussions(response.Body)
                .Select(discussion => new AbookTopicListing(
                    discussion.Id, discussion.Title, boardId, board.Name, discussion.Replies, discussion.CreatedAt))
                .ToList();

            return new AbookListingResult<AbookTopicListing>(true, topics, null);
        }

        public async Task<AbookBrowseResult> SearchAsync(string query, int inspect, CancellationToken ct = default)
        {
            // The forum's search is a full-text one, in which a hyphen, a quote or a
            // plus sign is an instruction and not a character: "Sci-Fi" asks for "Sci"
            // without "Fi". Only the words are sent.
            //
            // An apostrophe is not part of a word either, and leaving one in finds
            // nothing at all. Measured 2026-12-05: "A Lich's Love Michael Chatfield" and
            // "Things They Carried O'Brien" each returned no hits, where "Lich s Love"
            // and "O Brien" returned the post first. Every title with a possessive in
            // it would have read as a book nobody had posted.
            var words = NotAWord().Replace(query ?? string.Empty, " ").Trim();
            if (words.Length == 0)
            {
                return Failed("There is nothing in that search to look for.");
            }

            // One request answers with every hit's first post inside it, so each is
            // read in full: there is no opening the first few and judging the rest by
            // their titles, which is what the old forum's search costs.
            var response = await client.GetAsync(
                $"api/discussions?filter[q]={Uri.EscapeDataString(words)}"
                + $"&include=firstPost&page[limit]={SearchLimit}",
                ct);

            if (!response.Succeeded)
            {
                return Failed(response.Reason ?? "abook.link search failed.");
            }

            var report = new AbookParseReport();
            var candidates = new List<AbookCandidate>();
            foreach (var discussion in FlarumForumJson.Discussions(response.Body))
            {
                var post = FlarumReleaseGate.Parse(discussion);
                report.Add(discussion.Id.ToString(CultureInfo.InvariantCulture), post);
                candidates.Add(new AbookCandidate(discussion.Id, discussion.Title, post)
                {
                    PostedAt = FlarumReleaseGate.PostedAt(discussion),
                });
            }

            return new AbookBrowseResult(true, candidates.Count, candidates, report, null);
        }

        public async Task<AbookBrowseResult> GetTopicAsync(int topicId, CancellationToken ct = default)
        {
            var response = await client.GetAsync(FlarumReleaseGate.DiscussionPath(topicId), ct);
            if (!response.Succeeded)
            {
                return Failed(response.Reason ?? "abook.link topic could not be read.");
            }

            if (FlarumForumJson.Discussion(response.Body) is not { } discussion)
            {
                logger.LogWarning("abook.link's new forum answered for discussion {TopicId} with nothing readable", topicId);
                return Failed("abook.link's new forum answered with something that is not a discussion.");
            }

            var post = FlarumReleaseGate.Parse(discussion);
            var report = new AbookParseReport();
            report.Add(topicId.ToString(CultureInfo.InvariantCulture), post);

            var candidate = new AbookCandidate(topicId, discussion.Title, post)
            {
                PostedAt = FlarumReleaseGate.PostedAt(discussion),
            };
            return new AbookBrowseResult(true, 1, [candidate], report, null);
        }

        /// <summary>The boards by what they are known as here, read at most every few hours.</summary>
        private async Task<(IReadOnlyDictionary<string, FlarumBoard>? Boards, string? Reason)> BoardsAsync(
            CancellationToken ct)
        {
            var session = client.Session;
            var now = time.GetUtcNow().UtcDateTime;
            if (session.Boards is { } kept && now - session.BoardsReadAt < BoardsKeptFor)
            {
                return (FlarumForumJson.ById(kept), null);
            }

            var response = await client.GetAsync("api/abook/boards", ct);
            if (!response.Succeeded)
            {
                return (null, response.Reason);
            }

            var boards = FlarumForumJson.Boards(response.Body);
            if (boards.Count == 0)
            {
                return (null, "abook.link's new forum listed no boards.");
            }

            session.Boards = boards;
            session.BoardsReadAt = now;
            return (FlarumForumJson.ById(boards), null);
        }

        private static AbookBrowseResult Failed(string reason) =>
            new(false, 0, [], new AbookParseReport(), reason);
    }

    /// <summary>
    /// Opens a release on the new forum: reads its first post, and presses thank -
    /// which this forum keeps as a like - to see the search string.
    /// </summary>
    public sealed class FlarumReleaseGate(FlarumAbookClient client) : IAbookReleaseGate
    {
        // The first post's number is not the discussion's, and it is the post a thank
        // is pressed on. Kept from the read so the press does not have to ask again.
        private readonly Dictionary<int, int> _firstPosts = [];

        public AbookSite Site => AbookSite.New;

        internal static string DiscussionPath(int topicId) =>
            $"api/discussions/{topicId.ToString(CultureInfo.InvariantCulture)}?include=firstPost";

        internal static AbookPost Parse(FlarumDiscussion discussion)
        {
            var post = AbookPostParser.Parse(FlarumPostHtml.ToText(discussion.ContentHtml), discussion.Title);
            post.CoverUrl = AbookPostCover.Find(discussion.ContentHtml);
            return post;
        }

        /// <summary>
        /// When the release was last put up: the later of the post and its last edit.
        ///
        /// <para>
        /// A post carried over from the old forum arrived without its edit date, so
        /// one that was put up again years after it was first posted reads here as
        /// its first posting. The old forum still has that date.
        /// </para>
        /// </summary>
        internal static DateTime? PostedAt(FlarumDiscussion discussion) =>
            discussion.EditedAt is { } edited && (discussion.CreatedAt is not { } created || edited > created)
                ? edited
                : discussion.CreatedAt;

        public async Task<AbookGateReading> ReadAsync(int topicId, CancellationToken ct = default)
        {
            var response = await client.GetAsync(DiscussionPath(topicId), ct);
            if (!response.Succeeded)
            {
                return AbookGateReading.Failed(StageOf(response.Failure), response.Reason ?? "Could not read the topic.");
            }

            if (FlarumForumJson.Discussion(response.Body) is not { } discussion)
            {
                return AbookGateReading.Failed(
                    AbookGrabStages.ReadTopic, "abook.link's new forum answered with something that is not a discussion.");
            }

            if (discussion.FirstPostId is { } postId)
            {
                _firstPosts[topicId] = postId;
            }

            return new AbookGateReading(true, null, null, Parse(discussion), PostedAt(discussion));
        }

        public async Task<AbookGateReading> ThankAsync(int topicId, CancellationToken ct = default)
        {
            if (!_firstPosts.TryGetValue(topicId, out var postId))
            {
                var before = await ReadAsync(topicId, ct);
                if (!before.Succeeded)
                {
                    return before;
                }

                if (!_firstPosts.TryGetValue(topicId, out postId))
                {
                    return AbookGateReading.Failed(
                        AbookGrabStages.SayThanks, "The topic's first post could not be found, so there was nothing to thank.");
                }
            }

            var liked = await client.LikeAsync(postId, ct);
            if (!liked.Succeeded)
            {
                return AbookGateReading.Failed(
                    AbookGrabStages.SayThanks,
                    liked.Reason ?? "Could not thank the post, so its payload stays hidden.");
            }

            // Read again rather than trusting what the press answered with: what
            // matters is what the post shows this account now.
            var after = await ReadAsync(topicId, ct);
            return after.Succeeded
                ? after
                : AbookGateReading.Failed(
                    AbookGrabStages.SayThanks,
                    $"The post was thanked but could not be read again: {after.Reason}");
        }

        private static string StageOf(FlarumFailure failure) => failure switch
        {
            FlarumFailure.NotConfigured => AbookGrabStages.NotConfigured,
            FlarumFailure.SignIn => AbookGrabStages.SignIn,
            _ => AbookGrabStages.ReadTopic
        };
    }

    /// <summary>
    /// Opens a release on the old forum: reads the topic's page, and follows its
    /// thank link to see the search string.
    /// </summary>
    public sealed class SmfReleaseGate(
        AbookLinkClient client,
        AbookLinkSession session,
        IIndexerRepository indexers,
        ISecretProtector secrets,
        TimeProvider time,
        ILogger<SmfReleaseGate> logger) : IAbookReleaseGate
    {
        /// <summary>Set once the layout of an undated page has been written to the log.</summary>
        private static int _undatedLayoutLogged;

        public AbookSite Site => AbookSite.Old;

        public async Task<AbookGateReading> ReadAsync(int topicId, CancellationToken ct = default)
        {
            var (cookie, refusal) = await CookieAsync(ct);
            if (cookie is null)
            {
                return refusal!;
            }

            var page = await client.GetTopicAsync(cookie, topicId, ct);
            return page.Succeeded
                ? new AbookGateReading(true, null, null, Parse(page.Body), PostedAt(page.Body, topicId))
                : AbookGateReading.Failed(AbookGrabStages.ReadTopic, page.Reason ?? "Could not read the topic.");
        }

        public async Task<AbookGateReading> ThankAsync(int topicId, CancellationToken ct = default)
        {
            var (cookie, refusal) = await CookieAsync(ct);
            if (cookie is null)
            {
                return refusal!;
            }

            var revealed = await client.ThankAsync(cookie, topicId, ct);
            return revealed.Succeeded
                ? new AbookGateReading(true, null, null, Parse(revealed.Body), PostedAt(revealed.Body, topicId))
                : AbookGateReading.Failed(
                    AbookGrabStages.SayThanks,
                    revealed.Reason ?? "Could not thank the post, so its payload stays hidden.");
        }

        private async Task<(string? Cookie, AbookGateReading? Refusal)> CookieAsync(CancellationToken ct)
        {
            AbookCredentials? credentials = null;
            foreach (var indexer in await indexers.GetAllAsync(ct))
            {
                var found = AbookLinkSettings.Read(indexer.AdditionalSettings, secrets.Unprotect);
                if (found.HasAnything)
                {
                    credentials = found;
                    break;
                }
            }

            if (credentials is null)
            {
                return (null, AbookGateReading.Failed(
                    AbookGrabStages.NotConfigured,
                    "No abook.link source is configured. Add a username and password in its settings."));
            }

            var signIn = await session.GetCookieAsync(credentials, forceRefresh: false, ct);
            return signIn.Succeeded && signIn.Cookie is not null
                ? (signIn.Cookie, null)
                : (null, AbookGateReading.Failed(
                    AbookGrabStages.SignIn, signIn.Reason ?? "Could not sign in to abook.link."));
        }

        /// <summary>
        /// When the post was put up, or null where the page does not say so in a form
        /// that is recognised - which is taken as "age unknown", and every index asked.
        ///
        /// <para>
        /// A page that will not give up its date is said so once, with the stretch of
        /// it that was read: if the forum changes how it prints the date, nothing here
        /// fails, the age check simply stops doing anything, and that needs to be seen.
        /// </para>
        /// </summary>
        private DateTime? PostedAt(string? html, int topicId)
        {
            var postedAt = AbookPostDate.LastPutUp(html, time.GetUtcNow().UtcDateTime);
            if (postedAt is null
                && AbookPostDate.WhereTheDateWasLookedFor(html) is { } layout
                && Interlocked.Exchange(ref _undatedLayoutLogged, 1) == 0)
            {
                logger.LogWarning(
                    "abook.link topic {TopicId} carries no date this reader recognises, so its age is unknown "
                    + "and every index is asked about it. Said once; where the date was looked for: {Layout}",
                    topicId, layout);
            }
            else if (postedAt is { } put)
            {
                logger.LogDebug("abook.link topic {TopicId} was put up {PostedAt:yyyy-MM-dd}", topicId, put);
            }

            return postedAt;
        }

        private static AbookPost Parse(string? html)
        {
            var firstPost = AbookPostHtml.FirstPost(html);
            var post = AbookPostParser.Parse(AbookPostHtml.ToText(firstPost), TopicTitleOf(html));
            post.CoverUrl = AbookPostCover.Find(firstPost);
            return post;
        }

        private static string? TopicTitleOf(string? body)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                return null;
            }

            const string open = "<title>";
            const string close = "</title>";
            var start = body.IndexOf(open, StringComparison.OrdinalIgnoreCase);
            if (start < 0)
            {
                return null;
            }

            start += open.Length;
            var end = body.IndexOf(close, start, StringComparison.OrdinalIgnoreCase);
            if (end < 0)
            {
                return null;
            }

            var title = System.Net.WebUtility.HtmlDecode(body[start..end]).Trim();
            var separator = title.IndexOf(" - ", StringComparison.Ordinal);
            return separator >= 0 ? title[(separator + 3)..] : title;
        }
    }

    /// <summary>Hands out a forum by which one it is.</summary>
    public sealed class AbookForums(IServiceProvider services) : IAbookForums
    {
        public IAbookForum For(AbookSite site) => services.GetRequiredKeyedService<IAbookForum>(site);
    }

    /// <summary>Hands out the gate for whichever forum a topic is on.</summary>
    public sealed class AbookReleaseGates(IServiceProvider services) : IAbookReleaseGates
    {
        public IAbookReleaseGate For(AbookSite site) => services.GetRequiredKeyedService<IAbookReleaseGate>(site);
    }

    /// <summary>
    /// Which forum each kind of question goes to: an <c>AbookRouting</c> section in
    /// <c>config/appsettings/appsettings.json</c>, with <c>Search</c> and
    /// <c>Boards</c> each set to <c>Old</c> or <c>New</c>.
    ///
    /// <para>
    /// Read from the configuration each time it is asked, so a change to the file
    /// takes effect without a restart. The old forum is the answer wherever nothing,
    /// or nothing recognisable, is set: it is what every stored topic number refers
    /// to, and it goes on working if the new one will not sign in.
    /// </para>
    /// </summary>
    public sealed class AbookSiteRouting(IConfiguration? configuration = null) : IAbookSiteRouting
    {
        /// <summary>The configuration section the routing is read from.</summary>
        public const string Section = "AbookRouting";

        public AbookSite Search => Configured(nameof(Search));

        public AbookSite Boards => Configured(nameof(Boards));

        private AbookSite Configured(string question) =>
            configuration?[$"{Section}:{question}"] is { Length: > 0 } named
            && Enum.TryParse<AbookSite>(named.Trim(), ignoreCase: true, out var site)
            && Enum.IsDefined(site)
                ? site
                : AbookSite.Old;
    }
}
