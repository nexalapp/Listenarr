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
using Listenarr.Application.Search.Nzb;

namespace Listenarr.Application.Search.Contracts
{
    /// <summary>The stages a grab can fail at, named so a caller can tell them apart.</summary>
    public static class AbookGrabStages
    {
        /// <summary>
        /// The thank budget had nothing left. It refills every hour, so this says the book
        /// has not been asked for yet - never that nobody holds it.
        /// </summary>
        public const string SayThanks = "Say thanks";

        /// <summary>
        /// The post was read and its search string taken to the indexes, and none of them
        /// produced an NZB. Whatever went wrong, it went wrong at an index.
        /// </summary>
        public const string ResolveNzb = "Resolve NZB";

        /// <summary>
        /// The post is older than every index that would be asked keeps anything, so
        /// it was not thanked and nobody was asked. What is left is whichever index
        /// was not allowed to be asked.
        /// </summary>
        public const string TooOld = "Too old for the indexes";

        /// <summary>No abook.link account is configured, so nothing could be opened.</summary>
        public const string NotConfigured = "Not configured";

        /// <summary>The topic is not a release: a request, a reading order, a notice.</summary>
        public const string Classify = "Classify";

        /// <summary>The post was opened, thanked where it had to be, and still shows no search string.</summary>
        public const string ReadPayload = "Read payload";

        /// <summary>Signing in failed, so the post was never opened.</summary>
        public const string SignIn = "Sign in";

        /// <summary>The post would not open: the forum was down, resting or refused the read.</summary>
        public const string ReadTopic = "Read topic";

        /// <summary>
        /// Whether a grab stopped before it had the post in hand. Whatever stopped it is
        /// a fact about the forum or the account, and says nothing about the release.
        /// </summary>
        public static bool NeverOpenedThePost(string? stage) =>
            string.Equals(stage, NotConfigured, StringComparison.Ordinal)
            || string.Equals(stage, SignIn, StringComparison.Ordinal)
            || string.Equals(stage, ReadTopic, StringComparison.Ordinal);
    }

    /// <summary>
    /// Everything that happened while turning a topic into a downloadable NZB.
    ///
    /// Recorded whether or not it worked. A stalled grab is only actionable if it says
    /// which stage stopped and what it saw, and each stage that can fail leaves the one
    /// input a person could supply to get past it.
    /// </summary>
    /// <param name="TopicId">The topic that was grabbed.</param>
    /// <param name="Succeeded">Whether an NZB was obtained.</param>
    /// <param name="Stage">Where it got to, named for a person rather than a state machine.</param>
    /// <param name="Detail">What happened, in words that suggest what to do next.</param>
    /// <param name="Thanked">Whether a thanks was posted during this grab.</param>
    /// <param name="Post">What the post yielded.</param>
    /// <param name="Resolution">Every index asked, and its answer.</param>
    /// <param name="NzbUrl">Where to fetch the NZB.</param>
    /// <param name="Password">Archive password, when the post carried one.</param>
    public sealed record AbookGrabResult(
        int TopicId,
        bool Succeeded,
        string Stage,
        string Detail,
        bool Thanked,
        AbookPost? Post,
        NzbResolution? Resolution,
        string? NzbUrl,
        string? Password);

    /// <summary>
    /// Resolves a topic to a downloadable NZB.
    ///
    /// This is the only path that posts a thanks, which is publicly attributed to the
    /// configured account, so it runs on explicit request and never during a search.
    /// </summary>
    public interface IAbookGrabResolver
    {
        /// <param name="topicId"></param>
        /// <param name="meteredAllowed">
        /// False leaves a metered index unasked, for work done on a schedule rather than
        /// at somebody's request. Thanking and the free indexes happen either way.
        /// </param>
        /// <param name="ct"></param>
        Task<AbookGrabResult> ResolveAsync(
            int topicId,
            bool meteredAllowed = true,
            CancellationToken ct = default);

        /// <summary>
        /// The same, for a topic on whichever forum numbers it. The plain number above
        /// is the old forum's, which is what every stored reference written before the
        /// new forum existed holds.
        /// </summary>
        Task<AbookGrabResult> ResolveAsync(
            AbookTopicRef topic,
            bool meteredAllowed,
            CancellationToken ct);
    }

    /// <summary>What happened when a resolved release was handed to a download client.</summary>
    public sealed record AbookSendResult(
        AbookGrabResult Grab,
        bool Sent,
        string? ClientName,
        string? DownloadId,
        bool PasswordSent,
        string? SendDetail);

    /// <summary>
    /// Resolves a topic and queues it on a download client.
    /// </summary>
    public interface IAbookGrabDispatcher
    {
        Task<AbookSendResult> GrabAsync(int topicId, CancellationToken ct = default);

        /// <summary>The same, for a topic on whichever forum numbers it.</summary>
        Task<AbookSendResult> GrabAsync(AbookTopicRef topic, CancellationToken ct);
    }
}
