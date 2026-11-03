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

namespace Listenarr.Application.Common.Contracts
{
    public interface IWorkerCycleRunner
    {
        /// <param name="workerName">The worker's registered name, as the tasks page keys it.</param>
        /// <param name="initialDelay">How long to wait before the first cycle, if at all.</param>
        /// <param name="intervalProvider">Read before each wait, so a setting change takes effect.</param>
        /// <param name="runCycle">One cycle of the worker's work.</param>
        /// <param name="cancellationToken">Stops the loop.</param>
        /// <param name="priority">
        /// Why this worker's cycles happen, which decides who gets a contended place
        /// first. <see cref="LanePriority.Finishing"/> is the default and is right for
        /// anything that completes work already started; a worker that goes looking for
        /// books nobody has asked for yet declares itself
        /// <see cref="LanePriority.Exploring"/> so it queues behind that work. The runner
        /// applies it around the cycle, so everything the cycle calls inherits it.
        /// </param>
        Task RunPeriodicAsync(
            string workerName,
            TimeSpan? initialDelay,
            Func<TimeSpan> intervalProvider,
            Func<CancellationToken, Task> runCycle,
            CancellationToken cancellationToken,
            LanePriority priority = LanePriority.Finishing);
    }
}
