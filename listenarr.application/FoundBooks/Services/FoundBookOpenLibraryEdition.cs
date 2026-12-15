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

using System.Text.Json;

namespace Listenarr.Application.FoundBooks.Services
{
    /// <summary>The Open Library edition kept on a found row, as it is stored and read back.</summary>
    public static class FoundBookOpenLibraryEdition
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        public static string Serialize(OpenLibraryAudioEdition edition) => JsonSerializer.Serialize(edition, Json);

        /// <summary>The edition on the row, or null when there is none or it is not what was written.</summary>
        public static OpenLibraryAudioEdition? Read(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            try
            {
                return JsonSerializer.Deserialize<OpenLibraryAudioEdition>(json, Json);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>
        /// Put the recording's publication facts on the record being made: the edition the
        /// catalogue sells was published by somebody else, in another year, under another ISBN.
        /// </summary>
        public static void Describe(AudibleBookMetadata metadata, OpenLibraryAudioEdition edition)
        {
            ArgumentNullException.ThrowIfNull(metadata);
            ArgumentNullException.ThrowIfNull(edition);
            if (!string.IsNullOrWhiteSpace(edition.Publisher))
            {
                metadata.Publisher = edition.Publisher;
            }

            var year = System.Text.RegularExpressions.Regex.Match(edition.PublishDate ?? string.Empty, @"\b(1[89]|20)\d\d\b");
            if (year.Success)
            {
                metadata.PublishYear = year.Value;
                metadata.PublishedDate = null;
            }

            if (!string.IsNullOrWhiteSpace(edition.Isbn))
            {
                metadata.Isbn = [edition.Isbn];
            }
        }
    }
}
