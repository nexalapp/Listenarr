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
using Listenarr.Application.Audiobooks.Suggestions;
using Listenarr.Application.Audiobooks.AutoGrab;
using Microsoft.AspNetCore.Mvc;

namespace Listenarr.Api.Features.Library
{
    /// <summary>
    /// Auto-grab: which of the Suggested page's lists are added from without being
    /// asked, in what order, and how many at a time.
    ///
    /// <para>
    /// The preview is the important endpoint. "Grab everything I follow" is not a
    /// sentence anyone should take on trust, so the page can always ask what a run
    /// would do before the switch is thrown.
    /// </para>
    /// </summary>
    [ApiController]
    [Route("api/v{version:apiVersion}/autograb")]
    [Tags("Library")]
    public sealed class AutoGrabController(
        IAutoGrabService autoGrab,
        IAutoGrabBackfillService backfill,
        IAbookThankBudget thanks,
        IWorkerScheduleRegistry schedules,
        ISearchService search,
        IIndexerRepository indexers,
        IConfigurationService configuration) : ControllerBase
    {
        [HttpGet("settings")]
        public async Task<ActionResult<AutoGrabSettings>> GetSettings() =>
            Ok(AutoGrabSettingsJson.Read((await configuration.GetApplicationSettingsAsync()).AutoGrabSettingsJson));

        [HttpPut("settings")]
        public async Task<ActionResult<AutoGrabSettings>> SaveSettings(
            [FromBody] AutoGrabSettings request)
        {
            if (request == null)
            {
                return BadRequest(new { message = "Settings are required." });
            }

            var clean = AutoGrabSettingsJson.Sanitize(request);
            var settings = await configuration.GetApplicationSettingsAsync();
            settings.AutoGrabSettingsJson = AutoGrabSettingsJson.Write(clean);
            await configuration.SaveApplicationSettingsAsync(settings);

            // Changing what is followed is a person asking for something to happen. The
            // queue is what makes it happen - it checks and grabs in one pass - so there
            // is only one worker to wake, and one more to fetch what a newly followed
            // list holds.
            schedules.Wake("SuggestionReleaseCheckBackgroundService");
            schedules.Wake("DiscoverBackgroundService");

            return Ok(clean);
        }

        /// <summary>What a run would add right now. Adds nothing.</summary>
        [HttpGet("preview")]
        public async Task<ActionResult<AutoGrabPlan>> Preview(CancellationToken cancellationToken = default) =>
            Ok(await autoGrab.PreviewAsync(cancellationToken));

        /// <summary>
        /// Reports what a candidate matching rule would do, against what the rule in
        /// force does, for one book. Reads abook.link without opening any topic and
        /// without thanking anything; adds nothing, grabs nothing, stores nothing.
        ///
        /// It exists so a change to the matcher can be measured on this library before
        /// it is switched on, rather than after a wrong book is in the library.
        /// </summary>
        [HttpGet("match-trial")]
        public async Task<ActionResult<object>> MatchTrial(
            [FromQuery] string title,
            [FromQuery] string author,
            [FromQuery] string? asin = null,
            [FromQuery] string? seriesNumber = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(author))
            {
                return BadRequest(new { message = "A title and an author are required." });
            }

            var abook = (await indexers.GetEnabledAsync(isAutomaticSearch: false, cancellationToken))
                .FirstOrDefault(indexer =>
                    string.Equals(indexer.Implementation, "AbookLink", StringComparison.OrdinalIgnoreCase));
            if (abook is null)
            {
                return BadRequest(new { message = "No abook.link indexer is enabled." });
            }

            var query = SuggestionReleaseMatch.QueryFor(title, [author]);
            var results = await search.SearchIndexerResultsAsync(
                abook.Id.ToString(), query, null,
                new SearchRequest { Query = query, IncludeEnrichment = false });

            var rows = results.Select(result => new
            {
                postTitle = result.Album,
                postAuthor = result.Artist,
                postSeries = result.SeriesName,
                postPosition = result.SeriesPosition,
                inForce = SuggestionReleaseMatch.AbookPostMatches(
                    result.Asin, result.Album, result.Artist, asin, title, [author],
                    result.SeriesName, result.SeriesPosition, seriesNumber),
                candidate = SuggestionReleaseMatch.AbookPostMatchesAllowingBranding(
                    result.Asin, result.Album, result.Artist, result.SeriesName,
                    result.SeriesPosition, asin, title, [author], seriesNumber)
            }).ToList();

            return Ok(new
            {
                query,
                hits = rows.Count,
                matchedInForce = rows.Count(r => r.inForce),
                matchedByCandidate = rows.Count(r => r.candidate),
                newlyMatched = rows.Where(r => r.candidate && !r.inForce).ToList(),
                lostByCandidate = rows.Where(r => r.inForce && !r.candidate).ToList()
            });
        }

        /// <summary>
        /// Sends the release already found for books that were added but never
        /// downloaded - the backlog left by an add whose grab failed quietly.
        ///
        /// Costs the forum nothing it has not already paid: those posts have been
        /// thanked, so their payload is visible and the resolver does not press the
        /// button again. Capped per call, and the thank budget still applies to any
        /// post that turns out never to have been thanked.
        /// </summary>
        [HttpPost("backfill")]
        public async Task<ActionResult<AutoGrabBackfillReport>> Backfill(
            [FromQuery] int limit = 25,
            CancellationToken cancellationToken = default) =>
            Ok(await backfill.RunAsync(limit, cancellationToken));

        /// <summary>
        /// What the abook.link thank budget has left. A grab from that source has to
        /// press thank, so this is the ceiling on grabs from it - and the page saying so
        /// is the difference between "waiting" and "broken", which has not always been
        /// obvious from the outside.
        /// </summary>
        /// <summary>
        /// Changes the thank allowance, and nothing else.
        ///
        /// <para>
        /// Its own endpoint rather than the settings page's: that one takes the whole
        /// settings object and writes it back, so a page sending one field would have to
        /// hold every other field correct meanwhile. This is the number the queue is
        /// paced by, so it is changed from where the pacing is watched.
        /// </para>
        /// </summary>
        [HttpPut("thanks")]
        public async Task<ActionResult<object>> SetThankCeiling(
            [FromBody] ThankCeilingRequest request,
            CancellationToken cancellationToken = default)
        {
            if (request is null || request.PerHour < 1 || request.PerHour > 1000)
            {
                return BadRequest(new { message = "An allowance is between 1 and 1000 thanks an hour." });
            }

            var settings = await configuration.GetApplicationSettingsAsync();
            settings.AbookThanksPerHour = request.PerHour;
            await configuration.SaveApplicationSettingsAsync(settings);

            return await Thanks(cancellationToken);
        }

        /// <param name="PerHour">How many abook.link posts may be thanked in any sixty minutes.</param>
        public sealed record ThankCeilingRequest(int PerHour);

        /// <summary>Whether NZBKing may be sent anything at all.</summary>
        [HttpGet("nzbking")]
        public async Task<ActionResult<object>> NzbKing() =>
            Ok(new { enabled = (await configuration.GetApplicationSettingsAsync()).NzbKingEnabled });

        /// <summary>
        /// Switches NZBKing off, or back on, and nothing else. Off means no request of
        /// any kind reaches it - a search for a grab made by hand, the daily touch that
        /// keeps a key alive, the fetch of an NZB it resolved earlier - which is a
        /// different thing from the setting that keeps background work from spending its
        /// tokens: that one never stopped a person's own grab from asking.
        /// </summary>
        [HttpPut("nzbking")]
        public async Task<ActionResult<object>> SetNzbKing([FromBody] NzbKingSwitchRequest request)
        {
            if (request is null)
            {
                return BadRequest(new { message = "Say whether NZBKing is enabled." });
            }

            var settings = await configuration.GetApplicationSettingsAsync();
            settings.NzbKingEnabled = request.Enabled;
            await configuration.SaveApplicationSettingsAsync(settings);

            return await NzbKing();
        }

        /// <param name="Enabled">False to stop every request to NZBKing.</param>
        public sealed record NzbKingSwitchRequest(bool Enabled);

        [HttpGet("thanks")]
        public async Task<ActionResult<object>> Thanks(CancellationToken cancellationToken = default)
        {
            var (hour, day) = await thanks.CountsAsync(cancellationToken);
            var decision = await thanks.CheckAsync(cancellationToken);
            var settings = await configuration.GetApplicationSettingsAsync();

            return Ok(new
            {
                thisHour = hour,
                today = day,
                perHour = settings.AbookThanksPerHour,
                allowed = decision.Allowed,
                reason = decision.Reason,
                nextAllowedAt = decision.NextAllowedAt
            });
        }

        /// <summary>
        /// Starts the queue on its list again, now.
        ///
        /// <para>
        /// There is no run to start any more: the runners take the next book the moment
        /// they are free, and a grab is the last step of serving one. What a person
        /// pressing this wants is for a list they have just changed to be looked at
        /// without waiting for the current list to be worked through, which is what
        /// waking the worker does - it rebuilds from what is followed now.
        /// </para>
        /// </summary>
        [HttpPost("run")]
        public ActionResult<object> Run() =>
            Ok(new
            {
                woken = schedules.Wake("SuggestionReleaseCheckBackgroundService"),
                message = "The queue is working through its list; it will pick up anything new on its next pass."
            });
    }
}
