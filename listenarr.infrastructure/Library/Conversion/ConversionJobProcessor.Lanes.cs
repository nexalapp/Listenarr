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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.Library.Conversion
{
    /// <summary>
    /// How many books convert at once, and the claim loop each lane runs.
    ///
    /// <para>
    /// Its own file because the main one is at the size the architecture test allows,
    /// and because this is a separable idea: the queue, the lease and the encode do not
    /// change when there are two of them rather than one.
    /// </para>
    /// </summary>
    public sealed partial class ConversionJobProcessor
    {
        /// <summary>
        /// Claims and runs jobs until the queue has none left for this lane.
        /// </summary>
        private async Task ClaimAndRunAsync(
            IConversionQueueService queue, string leaseOwner, CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                // Before every claim, not once per cycle. A cycle runs until the queue is
                // empty, so a whole library's worth of work is one cycle lasting hours -
                // and a job stranded inside it would wait out the entire queue before
                // anything looked at it. Checking per job bounds that to one job's
                // duration. It is an indexed update that usually matches nothing, against
                // an encode measured in minutes.
                await queue.RecoverAbandonedJobsAsync(cancellationToken);

                var job = await queue.ClaimNextAsync(leaseOwner, ConversionJobKind.Convert, cancellationToken);
                if (job == null)
                {
                    return;
                }

                await RunJobAsync(job, leaseOwner, cancellationToken);
            }
        }

        /// <summary>
        /// How many lanes to run, or one if the setting cannot be read. A settings row
        /// briefly unavailable is not a reason to stop converting, and one lane is what
        /// the queue did before the setting existed.
        /// </summary>
        private async Task<int> LanesAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            try
            {
                return LanesFrom(await services
                    .GetRequiredService<IConfigurationService>()
                    .GetApplicationSettingsAsync());
            }
            catch (Exception ex) when (ex is not OperationCanceledException
                && ex is not OutOfMemoryException && ex is not StackOverflowException)
            {
                logger.LogDebug(ex, "Could not read the conversion lane count; running one");
                return 1;
            }
        }

        /// <summary>
        /// How many books may convert at once, clamped. Zero or a negative is somebody
        /// turning it off by mistake rather than asking for no conversions at all, and
        /// the ceiling is disk: each lane reads dozens of files and writes a gigabyte.
        /// </summary>
        internal static int LanesFrom(ApplicationSettings? settings) =>
            Math.Clamp(settings?.ConversionLanes ?? 1, 1, 4);
    }
}
