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
using Listenarr.Application.Search.Usenet;
using Microsoft.AspNetCore.Mvc;

namespace Listenarr.Api.Features.Indexers
{
    /// <summary>
    /// What the indexer endpoints do differently for the own index's row: there is one
    /// of it, its address is a news server and not a URL, and testing it means signing
    /// in to that server rather than fetching a page.
    /// </summary>
    public partial class IndexersController
    {
        /// <summary>Why this cannot be saved as the own index, or null when it can or is something else.</summary>
        private async Task<string?> OwnIndexProblemAsync(Indexer incoming, int? id)
        {
            if (!UsenetIndexRow.Is(incoming))
            {
                return null;
            }

            // One group, read from one provider, into one index: a second row would be a
            // second claim on the same thing, and each would be reading the other's.
            if ((await _indexerRepository.GetAllAsync()).Any(other => UsenetIndexRow.Is(other) && other.Id != id))
            {
                return "There is already an own index: it reads one newsgroup from one provider. Edit that one.";
            }

            return UsenetIndexRow.Problem(UsenetIndexRow.Read(incoming));
        }

        private void SealOwnIndex(Indexer row, string? storedSettings)
        {
            if (UsenetIndexRow.Is(row))
            {
                UsenetIndexRow.Seal(row, storedSettings, _secretProtector.Protect, _secretProtector.Unprotect);
            }
        }

        private async Task<IActionResult> TestOwnIndex(Indexer indexer, bool persist)
        {
            if (_ownIndexProbe is null)
            {
                return BadRequest(new { success = false, message = "The own index is not available here." });
            }

            // Tested as it would be saved - a password field left empty meaning the one
            // already held - and on a copy, so that testing a form changes no row.
            var stored = indexer.Id != 0 ? await _indexerRepository.GetByIdAsync(indexer.Id) : null;
            var draft = new Indexer { Implementation = indexer.Implementation, AdditionalSettings = indexer.AdditionalSettings };
            UsenetIndexRow.Seal(draft, stored?.AdditionalSettings, _secretProtector.Protect, _secretProtector.Unprotect);
            var settings = UsenetIndexRow.Read(draft);

            var problem = UsenetIndexRow.Problem(settings);
            var probe = problem is null ? await _ownIndexProbe.RunAsync(settings, HttpContext?.RequestAborted ?? default) : null;
            if (probe is { Reached: false })
            {
                problem = probe.Problem ?? "The news server could not be reached.";
            }

            await SaveTestResultAsync(indexer, persist, problem is null, problem);
            if (problem is not null || probe is null)
            {
                return BadRequest(new { success = false, message = problem, indexer = RedactIndexerForCaller(indexer) });
            }

            var message = string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"Signed in. {probe.Group} lists about {probe.Articles:N0} articles.");
            return Ok(new { success = true, message, indexer = RedactIndexerForCaller(indexer) });
        }
    }
}
