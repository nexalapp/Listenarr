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
using Listenarr.Application.Common.Contracts;
using Listenarr.Infrastructure.Library.Suggestions.Workers;
using Microsoft.AspNetCore.Mvc;

namespace Listenarr.Api.Features.Library
{
    /// <summary>
    /// What the acquisition pipeline is doing, and why it is or is not doing it.
    ///
    /// <para>
    /// The page this serves exists because "Checking indexers…" on a card said only that
    /// no verdict had been recorded - true of the book being asked about this second and
    /// of the sixteen hundredth in the queue alike. Nothing could tell them apart, and
    /// nothing could say that the queue had stopped because an hourly thank allowance was
    /// spent. Both facts existed; neither was anywhere a person could see.
    /// </para>
    /// </summary>
    [ApiController]
    [Route("api/v{version:apiVersion}/autograb/queue")]
    [Tags("AutoGrab")]
    public sealed class AcquisitionQueueController(
        ISuggestionReleaseRepository checks,
        IAbookThankBudget thanks,
        INzbKingTokenBudget tokens,
        ILaneRegistry lanes,
        IConfigurationService configuration,
        // Absent when the background loops are switched off, which is a real state and
        // not an error: nothing is being checked, so the honest answer is an empty queue
        // rather than a failed request.
        ISuggestionReleaseCheckProcessor? checker = null) : ControllerBase
    {
        [HttpGet]
        public async Task<ActionResult<object>> Get(CancellationToken cancellationToken)
        {
            var settings = await configuration.GetApplicationSettingsAsync();
            var order = AutoGrabSettingsJson.Read(settings.AutoGrabSettingsJson);

            var thankDecision = await thanks.CheckAsync(cancellationToken);
            var (thanksHour, thanksDay) = await thanks.CountsAsync(cancellationToken);

            var pool = await tokens.GetConfiguredPoolStatusAsync(cancellationToken);
            var live = pool.Where(key => !key.KeyDeleted).ToList();

            var all = await checks.GetAllAsync(cancellationToken);
            var now = DateTime.UtcNow;
            var hour = now.AddHours(-1);
            var checkedLastHour = all.Values.Count(r => r.CheckedAt > hour);
            var foundLastHour = all.Values.Count(r => r.CheckedAt > hour && r.Status == SuggestionReleaseStatus.Found);

            return Ok(new
            {
                // What is happening this second.
                checking = checker is not null,
                inFlight = (checker?.InFlight ?? []).Select(x => new
                {
                    asin = x.Asin,
                    title = x.Title,
                    sourceKey = x.SourceKey
                }),
                queued = checker?.Queued ?? 0,

                // What is holding it back, if anything. Each budget pauses only the books
                // that need it: a run of NZBgeek books is not stopped by a spent thank
                // allowance, so "blocked" is per-constraint and never global.
                budgets = new
                {
                    abookThanks = new
                    {
                        usedThisHour = thanksHour,
                        usedToday = thanksDay,
                        perHour = ThankCeiling(settings),
                        allowed = thankDecision.Allowed,
                        reason = thankDecision.Reason,
                        nextAllowedAt = thankDecision.NextAllowedAt
                    },
                    nzbKing = new
                    {
                        keys = live.Count,
                        tokens = live.Sum(key => key.EstimatedBalance),
                        // One token returns per key per hour, so this is the sustained rate.
                        perHour = live.Count,
                        nextRefillAt = live.Count == 0
                            ? (DateTime?)null
                            : live.Min(key => key.NextRefillAt)
                    },
                    lanes = (await lanes.SnapshotAsync(cancellationToken)).Select(lane => new
                    {
                        key = lane.Definition.Key,
                        label = lane.Definition.Label,
                        limit = lane.Definition.Limit,
                        running = lane.Running,
                        waiting = lane.Waiting,
                        note = lane.Note
                    })
                },

                // How fast it is going, for the header and for each section.
                rates = new
                {
                    checkedLastHour,
                    foundLastHour
                },

                // The sections in the order the grab-order modal sets, which is now the
                // order they are checked in as well.
                sections = order.Sources.Select((source, index) => new
                {
                    key = string.IsNullOrWhiteSpace(source.SectionId)
                        ? source.Kind
                        : $"{source.Kind}:{source.SectionId}",
                    kind = source.Kind,
                    sectionId = source.SectionId,
                    position = index + 1,
                    enabled = source.Enabled
                })
            });
        }

        /// <summary>The thank ceiling as the settings ask for it, defaulted the same way the budget does.</summary>
        private static int ThankCeiling(ApplicationSettings settings) =>
            settings.AbookThanksPerHour is > 0 ? settings.AbookThanksPerHour : 60;
    }
}
