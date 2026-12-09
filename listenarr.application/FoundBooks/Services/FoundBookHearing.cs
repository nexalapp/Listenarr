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
using Listenarr.Domain.Audiobooks.Audit;
using Listenarr.Domain.FoundBooks;

namespace Listenarr.Application.FoundBooks.Services
{
    /// <summary>
    /// What a found row was listened to, and whether it needs listening to again.
    ///
    /// <para>
    /// The identity is the audit's own (<see cref="AudioAuditFileIdentity"/>): the lengths
    /// of the two files heard, the model, the listening version, and how far in the
    /// credits were found. Sharing it is what lets a transcript taken here stand for the
    /// record the row becomes, and what makes a better model or a better way of listening
    /// re-open every row without anything having to remember to.
    /// </para>
    /// </summary>
    public static class FoundBookHearing
    {
        /// <summary>The row's audio in the order it plays.</summary>
        public static IReadOnlyList<FoundBookFileEntry> Files(FoundBook row) =>
            FoundBookFilesJson.Deserialize(row.FilesJson).Where(file => file.IsAudio).ToList();

        /// <summary>What listening to these files with this model is called; null when a length was never measured.</summary>
        public static string? IdentityOf(IReadOnlyList<FoundBookFileEntry> audio, string? model, TimeSpan creditsFoundAt)
        {
            if (audio.Count == 0)
            {
                return null;
            }

            var heard = audio.Count == 1 ? new[] { audio[0] } : [audio[0], audio[^1]];
            if (heard.Any(file => file.Probe is not { Succeeded: true, DurationSeconds: > 0 }))
            {
                return null;
            }

            return AudioAuditFileIdentity.Of(
                heard.Select(file => TimeSpan.FromSeconds(file.Probe!.DurationSeconds)),
                model,
                creditsFoundAt.TotalSeconds);
        }

        /// <summary>
        /// Whether the row has yet to be heard as it now is. A row whose files cannot be
        /// measured is not asked for: there is nothing to listen to that could be judged.
        /// </summary>
        public static bool NeedsListening(FoundBook row, string? model)
        {
            var current = IdentityOf(Files(row), model, AudioAuditFileIdentity.OpeningSkipOf(row.HeardIdentity));
            return current != null && !AudioAuditFileIdentity.Matches(row.HeardIdentity, current);
        }
    }
}
