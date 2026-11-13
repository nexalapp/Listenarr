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
using Listenarr.Infrastructure.Library.AutoGrab;
using Listenarr.Infrastructure.Library.Suggestions.Workers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;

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
        IAutoGrabService autoGrab,
        IMemoryCache cache,
        IAutoGrabRate grabRate,
        ISuggestionReleaseCheckProcessor? checker = null,
        ICheckProgress? progress = null,
        IAutoGrabProcessor? grabber = null) : ControllerBase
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

            var steps = progress?.Snapshot() ?? [];
            var plan = await PlanAsync(cancellationToken);
            var etas = EtasFor(plan, settings, thanksHour);

            var all = await checks.GetAllAsync(cancellationToken);
            var now = DateTime.UtcNow;
            var hour = now.AddHours(-1);
            var checkedLastHour = all.Values.Count(r => r.CheckedAt > hour);
            var foundLastHour = all.Values.Count(r => r.CheckedAt > hour && r.Status == SuggestionReleaseStatus.Found);

            return Ok(new
            {
                // Grabbing is what this page is about; checking is how books reach it.
                enabled = plan.Enabled,
                available = plan.Available,
                unavailable = plan.Unavailable,

                // What is being looked at this second, with the step each one is on.
                checking = checker is not null,
                inFlight = (checker?.InFlight ?? []).Select(x =>
                {
                    var step = steps.FirstOrDefault(entry =>
                        string.Equals(entry.Asin, x.Asin, StringComparison.OrdinalIgnoreCase));
                    return new
                    {
                        asin = x.Asin,
                        title = x.Title,
                        sourceKey = x.SourceKey,
                        step = step?.Step ?? CheckSteps.Starting,
                        detail = step?.Detail,
                        startedAt = step?.StartedAt,
                        stepAt = step?.StepAt,
                        indexersAsked = step?.IndexersAsked ?? 0,
                        indexersTotal = step?.IndexersTotal ?? 0
                    };
                }),
                concurrency = Math.Clamp(settings.SuggestionReleaseCheckConcurrency, 1, 16),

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

                // What the pipeline is really managing, which is what the ETAs are
                // projected from rather than from what a run could do in principle.
                rates = new
                {
                    checkedLastHour,
                    foundLastHour,
                    grabbedLastHour = grabRate.PerHour
                },

                // When the queue next moves: the run already walking it, or the next one.
                nextRunAt = plan.Enabled ? grabber?.NextRunAt : null,
                runningSince = plan.Enabled ? grabber?.RunningSince : null,

                // One entry per followed list, in grab order, with the first page of the
                // books it has ready. The count is the list's real total.
                sections = plan.BySource.Select((source, index) => new
                {
                    key = KeyOf(source.Kind, source.SectionId),
                    kind = source.Kind,
                    sectionId = source.SectionId,
                    label = source.Label,
                    position = index + 1,
                    ready = source.Available,
                    next = plan.Candidates
                        .Select((candidate, order) => (candidate, order))
                        .Where(x => string.Equals(
                            KeyOf(x.candidate.SourceKind, SectionOf(x.candidate, plan)),
                            KeyOf(source.Kind, source.SectionId),
                            StringComparison.OrdinalIgnoreCase))
                        .Take(UpcomingPerSection)
                        .Select(x => Row(x.candidate, x.order, etas[x.order]))
                })
            });
        }

        /// <summary>
        /// The plan, recomputed at most every few seconds.
        ///
        /// <para>
        /// Building it walks every followed list and every cached catalogue and measured
        /// eight seconds against this library. The page polls every five, so uncached it
        /// asked for a second plan before the first had arrived and the queue read
        /// "Reading the queue…" indefinitely. The contents change as fast as books are
        /// found - about three an hour - so a few seconds of staleness costs nothing.
        /// </para>
        /// </summary>
        private async Task<AutoGrabPlan> PlanAsync(CancellationToken cancellationToken)
        {
            if (cache.TryGetValue(PlanCacheKey, out AutoGrabPlan? cached) && cached is not null)
            {
                return cached;
            }

            await PlanGate.WaitAsync(cancellationToken);
            try
            {
                // Checked again inside the gate: several polls can arrive together, and
                // without this they would each build their own plan behind one another.
                if (cache.TryGetValue(PlanCacheKey, out AutoGrabPlan? waited) && waited is not null)
                {
                    return waited;
                }

                var plan = await autoGrab.PreviewAsync(cancellationToken);
                cache.Set(PlanCacheKey, plan, PlanLifetime);
                return plan;
            }
            finally
            {
                PlanGate.Release();
            }
        }

        private const string PlanCacheKey = "acquisition-queue-plan";

        private static readonly TimeSpan PlanLifetime = TimeSpan.FromSeconds(20);

        private static readonly SemaphoreSlim PlanGate = new(1, 1);

        /// <summary>A list's key, as the grab order writes it.</summary>
        private static string KeyOf(string kind, string? sectionId) =>
            string.IsNullOrWhiteSpace(sectionId) ? kind : $"{kind}:{sectionId}";

        /// <summary>
        /// The section a candidate came from. The candidate carries its kind and the
        /// label it was given, not the id, so the id is recovered from the counts by
        /// matching that label - the pairing PreviewAsync built them from.
        /// </summary>
        private static string? SectionOf(AutoGrabCandidate candidate, AutoGrabPlan plan) =>
            plan.BySource.FirstOrDefault(source =>
                string.Equals(source.Kind, candidate.SourceKind, StringComparison.OrdinalIgnoreCase)
                && string.Equals(source.Label, candidate.SourceLabel, StringComparison.Ordinal))?.SectionId;

        /// <summary>One book as the queue shows it: what will be sent, from where, and when.</summary>
        private static object Row(AutoGrabCandidate candidate, int order, DateTime? etaAt) => new
        {
            asin = candidate.Asin,
            title = candidate.Title,
            author = candidate.Author,
            releaseTitle = candidate.ReleaseTitle,
            indexer = candidate.IndexerName,
            sizeBytes = candidate.SizeBytes,
            position = order + 1,
            etaAt
        };

        /// <summary>
        /// When each candidate is expected to be sent, against the two things that pace a
        /// run: when the next one starts, and how much of the thank allowance is left.
        /// </summary>
        private IReadOnlyList<DateTime?> EtasFor(AutoGrabPlan plan, ApplicationSettings settings, int usedThisHour)
        {
            var perHour = ThankCeiling(settings);
            return AutoGrabEta.Project(
                plan.Candidates,
                plan.Enabled ? grabber?.RunningSince : null,
                plan.Enabled ? grabber?.NextRunAt : null,
                DateTime.UtcNow,
                grabRate.PerHour,
                perHour - usedThisHour,
                perHour);
        }

        /// <summary>
        /// One page of a list's books that are ready to grab, so a list of hundreds can
        /// be scrolled rather than truncated.
        /// </summary>
        [HttpGet("books")]
        public async Task<ActionResult<object>> Books(
            [FromQuery] string section,
            [FromQuery] int skip = 0,
            [FromQuery] int take = 50,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(section))
            {
                return BadRequest(new { message = "A list is named by its key." });
            }

            var plan = await PlanAsync(cancellationToken);
            var settings = await configuration.GetApplicationSettingsAsync();
            var (thanksHour, _) = await thanks.CountsAsync(cancellationToken);
            var etas = EtasFor(plan, settings, thanksHour);
            var rows = plan.Candidates
                .Select((candidate, order) => (candidate, order))
                .Where(x => string.Equals(
                    KeyOf(x.candidate.SourceKind, SectionOf(x.candidate, plan)),
                    section,
                    StringComparison.OrdinalIgnoreCase))
                .ToList();

            var from = Math.Max(0, skip);
            var count = Math.Clamp(take, 1, MaxPageSize);
            return Ok(new
            {
                section,
                total = rows.Count,
                skip = from,
                books = rows.Skip(from).Take(count).Select(x => Row(x.candidate, x.order, etas[x.order]))
            });
        }

        /// <summary>How many of a list's ready books travel with the queue; the rest page in.</summary>
        private const int UpcomingPerSection = 20;

        /// <summary>The largest page <c>GET queue/books</c> will return.</summary>
        private const int MaxPageSize = 200;

        /// <summary>The thank ceiling as the settings ask for it, defaulted the same way the budget does.</summary>
        private static int ThankCeiling(ApplicationSettings settings) =>
            settings.AbookThanksPerHour is > 0 ? settings.AbookThanksPerHour : 60;
    }
}
