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
using Listenarr.Application.Search.Guards;
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.Search.AbookLink
{
    /// <summary>
    /// Whether one of abook.link's forums is worth asking, for everything that asks it.
    ///
    /// <para>
    /// Reads and signing in each have their own connection, and a limit on one of them
    /// is not a limit: after a restart there is no session, so every search begins by
    /// signing in and never reaches the reader at all. Both report here, to the one
    /// circuit. Each forum has its own, because they are different servers.
    /// </para>
    /// </summary>
    public abstract class AbookForumAvailability(
        ServiceOutageCircuit outage,
        string name,
        IToastService toasts,
        TimeProvider time,
        ILogger logger)
    {
        /// <summary>Whether a request may be made now, and if not, why and until when.</summary>
        public OutageVerdict Check() => outage.Check(time.GetUtcNow().UtcDateTime);

        /// <summary>Records a request the forum failed, and says so if that stops the asking.</summary>
        /// <param name="what">What came back, in a few words: "HTTP 404", "no response".</param>
        public async Task DidNotAnswerAsync(string what)
        {
            var now = time.GetUtcNow().UtcDateTime;
            var transition = outage.RecordFailure(now, what);
            if (transition == OutageTransition.None)
            {
                return;
            }

            var next = outage.Check(now).RestingUntil;
            logger.LogWarning(
                "{Forum} is not answering ({What}); not asking again until {Until:u}", name, what, next);

            // Said when the asking stops and not at each look afterwards.
            if (transition == OutageTransition.Opened)
            {
                await NotifyAsync(
                    $"{name} is not answering",
                    $"Its last answers were all errors ({what}), so it is being left alone and tried again at "
                    + $"{next:HH:mm} UTC, then less and less often. Nothing is searched for, read or thanked "
                    + "there meanwhile. If the forum has moved or changed, this will not mend by waiting.");
            }
        }

        /// <summary>Records that the forum answered, and says so if it had not been.</summary>
        public async Task AnsweredAsync()
        {
            if (!outage.RecordAnswer())
            {
                return;
            }

            logger.LogInformation("{Forum} is answering again", name);
            await NotifyAsync($"{name} is answering again", "It was not answering and now is.");
        }

        private async Task NotifyAsync(string title, string message)
        {
            try
            {
                await toasts.PublishNotificationAsync(title, message);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Could not publish the {Forum} notification", name);
            }
        }
    }

    /// <summary>The old forum's, at old.abook.link.</summary>
    public sealed class AbookLinkAvailability(
        AbookLinkOutage outage,
        IToastService toasts,
        TimeProvider time,
        ILogger<AbookLinkAvailability> logger)
        : AbookForumAvailability(outage, "abook.link", toasts, time, logger);

    /// <summary>The new forum's, at abook.link itself.</summary>
    public sealed class NewAbookForumAvailability(
        NewAbookForumOutage outage,
        IToastService toasts,
        TimeProvider time,
        ILogger<NewAbookForumAvailability> logger)
        : AbookForumAvailability(outage, "abook.link's new forum", toasts, time, logger);
}
