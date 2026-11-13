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

using Listenarr.Application.Audiobooks.AutoGrab;
using Listenarr.Application.Audiobooks.Suggestions;
using Microsoft.Extensions.DependencyInjection;

namespace Listenarr.Infrastructure.Library.Suggestions.Workers
{
    /// <summary>
    /// The second half of serving a book: sending what the first half found.
    ///
    /// <para>
    /// Kept beside the queue rather than in a worker of its own, because a runner holds
    /// a book until there is nothing left to do to it. It is a separate file only
    /// because the one next door is as long as it should be.
    /// </para>
    /// </summary>
    public partial class SuggestionReleaseCheckProcessor
    {
        /// <summary>
        /// Sends what was found, by whichever of the two routes this book needs.
        ///
        /// <para>
        /// A book the library already holds is monitored and empty and only wants its
        /// release sent. A book from a followed list is not in the library at all, so it
        /// is added - and adding it with Monitored and AutoSearch both on is what sends
        /// the release. Two routes, one step in the queue's eyes.
        /// </para>
        ///
        /// <para>
        /// A book held back for want of a thank is not retried here. It stays found and
        /// un-grabbed, which is exactly the state the work list calls due, so the queue
        /// offers it again when the allowance has come round - and everything that needs
        /// no allowance carries on being served meanwhile.
        /// </para>
        /// </summary>
        private async Task GrabAsync(
            IServiceScope scope,
            AvailabilityCheckTarget next,
            CancellationToken cancellationToken)
        {
            if (next.AudiobookId is { } audiobookId)
            {
                await scope.ServiceProvider
                    .GetRequiredService<IAutoGrabBackfillService>()
                    .SendForAsync(audiobookId, cancellationToken);
                return;
            }

            if (next.Book is not { } book)
            {
                // A target with neither a library row nor a book cannot be grabbed by
                // either route. It can still be checked, which is what it was here for.
                return;
            }

            var release = await scope.ServiceProvider
                .GetRequiredService<ISuggestionReleaseRepository>()
                .GetAsync(next.Asin, cancellationToken);

            await scope.ServiceProvider
                .GetRequiredService<IAutoGrabService>()
                .GrabAsync(
                    new AutoGrabCandidate(
                        next.Asin,
                        book,
                        SourceKindOf(next.SourceKey),
                        LabelOf(next.SourceKey),
                        release?.ReleaseTitle,
                        release?.IndexerName,
                        release?.SizeBytes),
                    cancellationToken);
        }

        /// <summary>The kind half of a source key, which is all the grab outcome names.</summary>
        private static string SourceKindOf(string? sourceKey) =>
            string.IsNullOrWhiteSpace(sourceKey)
                ? AutoGrabSources.Authors
                : sourceKey.Split(':')[0];

        /// <summary>The key itself, which is what the page already labels lists by.</summary>
        private static string LabelOf(string? sourceKey) =>
            string.IsNullOrWhiteSpace(sourceKey) ? "Your library" : sourceKey;
    }
}
