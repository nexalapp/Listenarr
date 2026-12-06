/*
 * Listenarr - Audiobook Management System
 * Copyright (C) 2024-2025 Robbie Davis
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
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.Library.Suggestions.Workers
{
    /// <summary>
    /// Bringing back releases an index has never been asked about, at a pace the forum
    /// can ignore.
    /// </summary>
    public partial class SuggestionReleaseCheckProcessor
    {
        /// <summary>How often written-off releases are looked through for an unasked index.</summary>
        internal static readonly TimeSpan ReopenEvery = TimeSpan.FromMinutes(30);

        /// <summary>
        /// How many are put back each time. Resolving one reads its post at the forum,
        /// so this is forty requests an hour there at most - and the first time it runs
        /// there are some three thousand releases written off before any record was
        /// kept, which at this rate take three to four days and not an afternoon.
        /// </summary>
        internal const int ReopenBatch = 20;

        private DateTime? _reopenedAt;

        /// <summary>
        /// Run where the work list is rebuilt, just before the stored answers are read,
        /// so whatever is put back is in the list being built.
        /// </summary>
        private async Task ReopenUnaskedAsync(
            IServiceProvider services,
            DateTime now,
            CancellationToken cancellationToken)
        {
            if (_reopenedAt is { } last && now - last < ReopenEvery)
            {
                return;
            }

            _reopenedAt = now;
            try
            {
                await services
                    .GetRequiredService<IReleasePreparationService>()
                    .ReopenUnaskedAsync(ReopenBatch, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException and not StackOverflowException)
            {
                // The list is still built without them; they are looked for again next time.
                logger.LogWarning(ex, "Could not look for releases an index has never been asked about");
            }
        }
    }
}
