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
using Listenarr.Application.Audiobooks.Repair;
using Listenarr.Infrastructure.Search.NzbKing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.HostedServices
{
    /// <summary>
    /// Teaches the lane registry where to read the observed lanes from.
    ///
    /// <para>
    /// An observed lane is one somebody else already limits - the GPU by the enhancer
    /// broker, thanks by their hourly budget, NZBKing by its token ledger. Re-limiting
    /// those in the registry would be a second, disagreeing opinion, but a page asking
    /// "what is the GPU doing" still has to get an answer, so each of them lends the
    /// registry a way to ask.
    /// </para>
    /// <para>
    /// A hosted service because two of the three are scoped: the budgets are rows, and a
    /// probe for them needs a scope per read. Nothing here runs on a timer - it installs
    /// the probes and stops.
    /// </para>
    /// </summary>
    public sealed class LaneObservers(
        ILaneRegistry lanes,
        IEnhancerWorkerBroker enhancers,
        IServiceScopeFactory scopes,
        ILogger<LaneObservers> logger) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            lanes.Observe("gpu", _ =>
            {
                var (onACard, offered) = enhancers.Occupancy;
                var workers = enhancers.Workers;
                var alive = workers.Count(worker => worker.Alive);
                var ready = workers.Count(worker => worker is { Alive: true, Ready: true });
                var note = alive == 0
                    ? "No GPU worker is there; the local model is doing the work."
                    : $"{ready} of {alive} card{(alive == 1 ? string.Empty : "s")} free.";

                return Task.FromResult(new LaneOccupancy(onACard, offered, note));
            });

            lanes.Observe("abook:thank", async ct =>
            {
                using var scope = scopes.CreateScope();
                var budget = scope.ServiceProvider.GetRequiredService<IAbookThankBudget>();
                var decision = await budget.CheckAsync(ct);
                var (hour, day) = await budget.CountsAsync(ct);

                // A rate is not an occupancy: nothing is "in" this lane, it is open or it
                // is shut. Reported as one place taken when it is shut, which is what the
                // page needs to show a full bar.
                return new LaneOccupancy(
                    decision.Allowed ? 0 : 1,
                    0,
                    decision.Allowed
                        ? $"{hour} in the last hour, {day} today."
                        : decision.Reason ?? "Closed.");
            });

            lanes.Observe("nzbking", async ct =>
            {
                using var scope = scopes.CreateScope();
                var provider = scope.ServiceProvider;
                var keys = await NzbKingConfiguredKeys.CollectAsync(
                    provider.GetRequiredService<IIndexerRepository>(), ct);
                if (keys.Count == 0)
                {
                    return new LaneOccupancy(0, 0, "No NZBKing key is configured.");
                }

                var pool = await provider.GetRequiredService<INzbKingTokenBudget>()
                    .GetPoolStatusAsync(keys, ct);
                var live = pool.Where(key => !key.KeyDeleted).ToList();
                var tokens = live.Sum(key => key.EstimatedBalance);

                return new LaneOccupancy(
                    0,
                    0,
                    $"{tokens} token{(tokens == 1 ? string.Empty : "s")} across "
                    + $"{live.Count} key{(live.Count == 1 ? string.Empty : "s")}.");
            });

            logger.LogDebug("The observed lanes know where to read their occupancy from");
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
