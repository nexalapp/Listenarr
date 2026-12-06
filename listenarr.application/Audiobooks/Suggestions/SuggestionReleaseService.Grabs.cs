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
using Listenarr.Application.Search.AbookLink;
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
            string? archivePassword = null;
            if (stored.Preparation == ReleasePreparationState.Ready
                && stored.ProtectedNzbUrl is { Length: > 0 } preparedUrl)
            {
                var prepared = PreparedNzb.Unpack(secrets.Unprotect(preparedUrl));
                if (!prepared.PasswordKnown)
                {
                    if (await WithItsPasswordAsync(stored, result, prepared, cancellationToken) is not { } known)
                    {
                        return false;
                    }

                    prepared = known;
                }

                result.NzbUrl = prepared.Url;
                archivePassword = prepared.Password;
            }

            var candidate = TrustedDownloadCandidateFactory.Create(SearchResultConverters.ToSearchResult(result));
            if (archivePassword is { Length: > 0 })
            {
                // Sent from the stored address, so nothing downstream opens the post:
                // the password it gave has to go along from here.
                candidate = candidate with
                {
                    SourceDescriptor = candidate.SourceDescriptor with { ArchivePassword = archivePassword }
                };
            }

            // Asked here rather than only at the moment of sending, because the send is
            // the end of a chain that has already cost something: the post was thanked and
            // an NZBKing token was spent to prepare a release the blocklist was always
            // going to refuse. Worse, nothing recorded the refusal, so the release stayed
            // Ready and came round again on the next pass - measured 2026-11-23, 650
            // blocked releases were re-offered 24,089 times in a day while 5,028 Ready
            // releases waited behind them and one download started in six hours.
            if (releaseBlocklist is not null)
            {
                // Matched on exactly what the send will match on. Asking with the stored
                // title and size instead looked equivalent and was not: the candidate is
                // built from the unprotected result and carries the indexer's own id,
                // so the guard never fired and the release went on being offered and
                // refused - 5,131 of them, re-served about four thousand times an hour.
                var blocklist = new ReleaseBlocklist(
                    await releaseBlocklist.GetForAudiobookAsync(audiobook.Id, cancellationToken));
                if (blocklist.Find(candidate.Title, candidate.Id, candidate.Size) is { } blocked)
                {
                    logger.LogInformation(
                        "Not offering '{Release}' for '{Title}': blocked on {When} after a {Reason} failure. "
                        + "Recorded so it is not prepared or offered again.",
                        stored.ReleaseTitle, audiobook.Title, blocked.BlockedAt, blocked.Reason);

                    stored.Preparation = ReleasePreparationState.Unresolvable;
                    stored.PreparationDetail =
                        $"Blocked on {blocked.BlockedAt:yyyy-MM-dd} after a {blocked.Reason} failure. "
                        + "Unblock it to try this release again.";
                    await store.SaveAsync(stored, cancellationToken);
                    return false;
                }
            }

            var downloadId = await downloads.SendToDownloadClientAsync(
                candidate,
                null,
                audiobook.Id,
                allowBlockedRelease: false,
                automatic);
            if (string.IsNullOrEmpty(downloadId))
            {
                // Deliberately not recorded as terminal: a client that is down, full or
                // briefly unreachable is a reason to try later, not a verdict on the
                // release. Only the blocklist above speaks for the release itself.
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

        /// <summary>
        /// The password for a release that was prepared before passwords were kept with
        /// the address, or null when it cannot be had now and the release is not to be
        /// sent.
        ///
        /// <para>
        /// Sending such a release as it stands is a coin toss that costs the release:
        /// about four in ten forum posts give a password, the download fails at the
        /// unpack, and the release is blocked as bad. So the post is read once more -
        /// a read and no more, since a post that was thanked to prepare it is still
        /// open - and what it says is stored, so this happens once per release.
        /// </para>
        /// </summary>
        private async Task<PreparedNzb?> WithItsPasswordAsync(
            SuggestionRelease stored,
            IndexerSearchResult result,
            PreparedNzb prepared,
            CancellationToken cancellationToken)
        {
            // Only a forum post gives one. An indexer's own NZB needs none, and there
            // is nothing to read that would say otherwise.
            var fromTheForum = result.Id?.StartsWith("abook:", StringComparison.OrdinalIgnoreCase) == true;
            if (gates is null || !fromTheForum || AbookTopicRef.Parse(result.DownloadReference) is not { } topic)
            {
                return prepared with { PasswordKnown = true };
            }

            var reading = await gates.For(topic.Site).ReadAsync(topic.Id, cancellationToken);
            if (!reading.Succeeded || reading.Post is null)
            {
                // The forum's trouble, not the release's. It waits and nothing is
                // written against it.
                logger.LogInformation(
                    "Not sending '{Release}' yet: it was prepared before its password was kept, and the post "
                    + "could not be read to find out whether it has one ({Reason})",
                    stored.ReleaseTitle, reading.Reason);
                return null;
            }

            if (!reading.Post.CanGrab)
            {
                // Shut to this account again, so the post says nothing about a
                // password. Preparing it afresh is what opens it, within the thank
                // allowance, and that stores the password with the address.
                stored.Preparation = ReleasePreparationState.NotPrepared;
                stored.PreparationDetail =
                    "Prepared before its password was kept, and the post is shut again, so it is prepared afresh.";
                await store.SaveAsync(stored, cancellationToken);
                logger.LogInformation(
                    "'{Release}' is prepared again: its post is shut, so its password cannot be read", stored.ReleaseTitle);
                return null;
            }

            var known = new PreparedNzb(prepared.Url, reading.Post.Password);
            stored.ProtectedNzbUrl = secrets.Protect(known.Pack());
            await store.SaveAsync(stored, cancellationToken);
            return known;
        }
    }
}
