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

namespace Listenarr.Application.Downloads.Queue
{
    internal static class DownloadQueueMetadataMatcher
    {
        public static Download? FindBestMatchingDownload(
            QueueItem queueItem,
            DownloadClientConfiguration client,
            IEnumerable<Download> candidateDownloads,
            ILogger logger)
        {
            if (queueItem == null || client == null || candidateDownloads == null)
            {
                return null;
            }

            var ofThisClient = candidateDownloads
                .Where(download => download.DownloadClientId == client.Id)
                .ToList();

            // Identity first, and on its own. A score of 3 or better is one of the three id
            // equalities at the top of GetMatchScore; everything below that reduces both
            // titles through seven regexes. Scoring the whole list to find the one row that
            // already carries this job's id made the poll quadratic: 6,134 items the client
            // reported against 5,078 downloads on record, every few seconds, which saturated
            // the thread pool and left the acquisition runners' continuations unscheduled
            // for ten minutes at a time.
            //
            // Nothing is decided differently. An id match always outranked a title match in
            // the ordering below, so finding one here returns what the full sort returned.
            var byIdentity = MatchByIdentity(queueItem, ofThisClient);
            if (byIdentity != null)
            {
                return byIdentity;
            }

            var matches = ofThisClient
                .Select(download => new
                {
                    Download = download,
                    Score = queueItem.GetMatchScore(download)
                })
                .Where(x => x.Score > 0)
                .Where(x => !IsAnotherJobOfTheSameName(queueItem, x.Download, x.Score))
                .OrderByDescending(x => x.Score)
                .ThenByDescending(x => x.Download.StartedAt)
                .ToList();

            if (matches.Count == 0)
            {
                return null;
            }

            var bestMatch = matches[0];
            if (bestMatch.Score == 1 && matches.Skip(1).Any(x => x.Score == bestMatch.Score))
            {
                logger.LogDebug(
                    "Queue item {QueueId} '{QueueTitle}' had ambiguous title-only matches on client {ClientId}; leaving unmatched",
                    queueItem.Id,
                    queueItem.Title,
                    client.Id);
                return null;
            }

            return bestMatch.Download;
        }

        /// <summary>
        /// The download this client job belongs to, decided by id alone.
        ///
        /// <para>
        /// The newest wins where more than one row carries the id, which is the order the
        /// full scoring used. Null means no row claims it and the titles have to be read.
        /// </para>
        /// </summary>
        private static Download? MatchByIdentity(QueueItem queueItem, List<Download> candidates)
        {
            const int IdentityScore = 3;

            Download? best = null;
            foreach (var download in candidates)
            {
                if (queueItem.GetIdentityMatchScore(download) < IdentityScore)
                {
                    continue;
                }

                if (best is null || download.StartedAt > best.StartedAt)
                {
                    best = download;
                }
            }

            return best;
        }

        /// <summary>
        /// True for a title-only match against a download already bound to a different
        /// client job.
        ///
        /// Title matching is how a download whose client id is not yet known finds its job.
        /// Once the id is known, the job is identified by it, and another job carrying the
        /// same name is a different job - typically an earlier failed attempt still in the
        /// client's history. Matching it anyway rebound a re-grab of The Truth and Other
        /// Stories to its predecessor's DELETED/COPY entry, failing a download that had
        /// just unpacked.
        /// </summary>
        private static bool IsAnotherJobOfTheSameName(QueueItem queueItem, Download download, int score)
        {
            const int IdMatchScore = 3;
            if (score >= IdMatchScore || string.IsNullOrWhiteSpace(queueItem.Id))
            {
                return false;
            }

            var knownIds = GetKnownClientItemIds(download.Metadata)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .ToList();

            return knownIds.Count > 0
                && !knownIds.Contains(queueItem.Id, StringComparer.OrdinalIgnoreCase);
        }

        public static IEnumerable<string> GetKnownClientItemIds(Dictionary<string, object>? metadata)
        {
            var clientDownloadId = GetMetadataString(metadata, "ClientDownloadId");
            if (!string.IsNullOrWhiteSpace(clientDownloadId))
            {
                yield return clientDownloadId;
            }

            var torrentHash = GetMetadataString(metadata, "TorrentHash");
            if (!string.IsNullOrWhiteSpace(torrentHash))
            {
                yield return torrentHash;
            }
        }

        public static string? GetMetadataString(Dictionary<string, object>? metadata, string key)
        {
            if (metadata == null || !metadata.TryGetValue(key, out var value) || value == null)
            {
                return null;
            }

            if (value is JsonElement element)
            {
                return element.ValueKind switch
                {
                    JsonValueKind.Null => null,
                    JsonValueKind.Undefined => null,
                    _ => element.ToString()
                };
            }

            return value.ToString();
        }
    }
}
