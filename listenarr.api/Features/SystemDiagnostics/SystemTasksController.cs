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
using Listenarr.Application.Common;
using Microsoft.AspNetCore.Mvc;

namespace Listenarr.Api.Features.SystemDiagnostics
{
    /// <summary>
    /// What every background worker is doing and when it will next do it.
    ///
    /// <para>
    /// Listenarr runs twenty-three loops on staggered delays, and until now the only way
    /// to know whether one was working or merely waiting was to read the container log.
    /// "I ticked it and nothing happened" was the same sentence whether a switch was off,
    /// a five-minute startup delay was running, or an hourly interval had sixty minutes
    /// left on it. This endpoint is so the page can tell them apart.
    /// </para>
    /// </summary>
    [ApiController]
    [Route("api/v{version:apiVersion}/system/tasks")]
    [Tags("System")]
    public sealed class SystemTasksController(
        IWorkerScheduleRegistry schedules,
        ILaneRegistry lanes,
        IConfigurationService configuration) : ControllerBase
    {
        /// <summary>
        /// The jobs in the order a contended place is offered to them, most important
        /// first, with what each one contends for beside it.
        ///
        /// <para>
        /// The lanes matter as much as the position: two jobs race only where they want
        /// the same thing, so moving one above another that shares no lane with it changes
        /// nothing, and the page says so rather than letting someone believe otherwise.
        /// </para>
        /// </summary>
        [HttpGet("order")]
        public async Task<ActionResult<object>> Order(CancellationToken cancellationToken)
        {
            var settings = await configuration.GetApplicationSettingsAsync();
            var order = JobPriorityOrder.Resolve(settings.JobPriorityOrderJson);
            var known = schedules.Snapshot().ToDictionary(task => task.Name, StringComparer.OrdinalIgnoreCase);

            return Ok(new
            {
                customised = JobPriorityOrder.Read(settings.JobPriorityOrderJson).Count > 0,
                jobs = order.Select((name, index) =>
                {
                    var described = WorkerTaskCatalogue.Describe(name);
                    return new
                    {
                        name,
                        label = described.Label,
                        description = described.Description,
                        lanes = described.LaneKeys,
                        position = index + 1,
                        // A job in the order that has not registered this run is still
                        // shown: it is a job this build has, merely not one that has
                        // started its loop yet, and hiding it would lose its place.
                        registered = known.ContainsKey(name),
                        running = known.TryGetValue(name, out var task) && task.Running
                    };
                })
            });
        }

        /// <summary>Stores a new order. An empty list restores the one the build ships.</summary>
        [HttpPut("order")]
        public async Task<ActionResult<object>> SetOrder(
            [FromBody] SystemTaskOrderRequest request,
            CancellationToken cancellationToken)
        {
            if (request?.Jobs is null)
            {
                return BadRequest(new { message = "A list of job names is required." });
            }

            var settings = await configuration.GetApplicationSettingsAsync();
            settings.JobPriorityOrderJson = JobPriorityOrder.Write(request.Jobs);
            await configuration.SaveApplicationSettingsAsync(settings);

            return Ok(new
            {
                saved = true,
                // Every loop reads its place at the start of each cycle, so there is
                // nothing to restart and nothing to wake.
                jobs = JobPriorityOrder.Resolve(settings.JobPriorityOrderJson)
            });
        }
        [HttpGet]
        public ActionResult<object> Get() =>
            Ok(schedules.Snapshot().Select(task =>
            {
                var described = WorkerTaskCatalogue.Describe(task.Name);
                return new
                {
                    name = task.Name,
                    label = described.Label,
                    description = described.Description,
                    lanes = described.LaneKeys,
                    priority = task.Priority.ToString().ToLowerInvariant(),
                    intervalSeconds = (int)task.Interval.TotalSeconds,
                    lastStartedAt = task.LastStartedAt,
                    lastDurationSeconds = task.LastDuration?.TotalSeconds,
                    lastOutcome = task.LastOutcome.ToString(),
                    nextDueAt = task.NextDueAt,
                    running = task.Running
                };
            }));

        /// <summary>
        /// What the background work is queuing behind.
        ///
        /// <para>
        /// A task can be running and still appear to do nothing, because it is waiting for
        /// a place: for one of two reads of abook.link, for one of four indexer queries,
        /// for the card the repair wants. Until this existed there was no way to see that
        /// from outside - the task said "running" and the log said nothing.
        /// </para>
        /// </summary>
        [HttpGet("lanes")]
        public async Task<ActionResult<object>> Lanes(CancellationToken cancellationToken)
        {
            var tasks = schedules.Snapshot();
            var states = await lanes.SnapshotAsync(cancellationToken);

            return Ok(states.Select(state => new
            {
                key = state.Definition.Key,
                label = state.Definition.Label,
                limit = state.Definition.Limit,
                control = state.Definition.Control.ToString().ToLowerInvariant(),
                detail = state.Definition.Detail,
                running = state.Running,
                waiting = state.Waiting,
                waitingToFinish = state.WaitingToFinish,
                note = state.Note,
                tasks = tasks
                    .Where(task => WorkerTaskCatalogue.Describe(task.Name).LaneKeys
                        .Contains(state.Definition.Key, StringComparer.OrdinalIgnoreCase))
                    .Select(task => new
                    {
                        name = task.Name,
                        label = WorkerTaskCatalogue.Describe(task.Name).Label,
                        running = task.Running,
                        priority = task.Priority.ToString().ToLowerInvariant()
                    })
                    .OrderBy(task => task.label, StringComparer.OrdinalIgnoreCase)
            }));
        }

        /// <summary>
        /// Wakes a sleeping worker so its next cycle starts now.
        ///
        /// It wakes the loop and nothing more. A worker that keeps an interval of its own
        /// - auto-grab counts an hour between runs whoever asked - will wake, consult its
        /// own clock and go back to sleep. Those carry a run-now endpoint of their own,
        /// and the page points at it.
        /// </summary>
        [HttpPost("{name}/run")]
        public ActionResult<object> Run(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return BadRequest(new { message = "A task name is required." });
            }

            return schedules.Wake(name)
                ? Ok(new { woken = true, name })
                : NotFound(new { message = $"No worker called '{name}' has registered this run." });
        }
    }
}
