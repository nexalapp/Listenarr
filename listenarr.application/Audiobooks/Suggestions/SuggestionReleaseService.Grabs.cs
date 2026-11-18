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
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Listenarr.Application.Audiobooks.Suggestions
{
    /// <summary>
    /// Sending the release a check already found.
    ///
    /// <para>
    /// Its own file because the main one is at the size the architecture test allows, and
    /// because this is a separable idea: finding a release and sending one answer to
    /// different questions.
    /// </para>
    /// </summary>
    public sealed partial class SuggestionReleaseService
    {
        public async Task<bool> GrabStoredAsync(
            Audiobook audiobook,
            CancellationToken cancellationToken = default,
            bool automatic = false,
            string? releaseKey = null)
        {
            ArgumentNullException.ThrowIfNull(audiobook);

            // The key the answer was filed under: the caller's where it has one, the
            // book's ASIN otherwise. Without this a book with no ASIN was added, monitored,
            // and never sent - the release had been found and stored under a derived key
            // that nothing here knew to ask for.
            var key = string.IsNullOrWhiteSpace(releaseKey)
                ? audiobook.Asin?.Trim()
                : releaseKey.Trim();
            if (string.IsNullOrWhiteSpace(key))
            {
                return false;
            }

            var stored = await store.GetAsync(key, cancellationToken);
            if (stored is not { Status: SuggestionReleaseStatus.Found, ProtectedResult: { Length: > 0 } protectedResult })
            {
                // Returning a bare false here is how a book came to be added, monitored
                // and silently never downloaded: the caller discarded the answer and the
                // run reported itself clean.
                logger.LogInformation(
                    "No stored release to grab for '{Title}' ({Asin}): {Reason}",
                    audiobook.Title,
                    audiobook.Asin,
                    stored is null ? "it has never been checked"
                        : stored.Status != SuggestionReleaseStatus.Found
                            ? $"its last check said {stored.Status}"
                            : "the check found one but kept no payload");
                return false;
            }

            var result = JsonSerializer.Deserialize<IndexerSearchResult>(secrets.Unprotect(protectedResult))
                ?? throw new InvalidOperationException("The stored release could not be read.");

            // Prepared ahead of time: the NZB is already in hand, so this is a send and
            // nothing more. The download path still resolves the forum reference itself
            // when nothing was prepared, which is what used to happen every time.
            if (stored.Preparation == ReleasePreparationState.Ready
                && stored.ProtectedNzbUrl is { Length: > 0 } preparedUrl)
            {
                result.NzbUrl = secrets.Unprotect(preparedUrl);
            }

            var candidate = TrustedDownloadCandidateFactory.Create(SearchResultConverters.ToSearchResult(result));

            var downloadId = await downloads.SendToDownloadClientAsync(
                candidate,
                null,
                audiobook.Id,
                allowBlockedRelease: false,
                automatic);
            if (string.IsNullOrEmpty(downloadId))
            {
                logger.LogWarning(
                    "The download client accepted nothing for '{Title}' ({Asin}) from {Indexer}: {Release}",
                    audiobook.Title, audiobook.Asin, stored.IndexerName, stored.ReleaseTitle);
                return false;
            }

            logger.LogInformation(
                "Grabbed the release found for suggested book '{Title}' ({Asin}) from {Indexer}: {Release} -> download {DownloadId}",
                audiobook.Title, audiobook.Asin, stored.IndexerName, stored.ReleaseTitle, downloadId);
            return true;
        }
    }
}
