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

namespace Listenarr.Application.Search.Models
{
    /// <summary>
    /// One audio edition of a book as Open Library lists it: who reads it, who published
    /// it and when, and whether it is abridged. Open Library keeps no running time, which
    /// is why this can name a recording without saying how long it is.
    /// </summary>
    /// <param name="Key">Open Library's key for the edition, "/books/OL...M".</param>
    /// <param name="Title">The edition's title as listed.</param>
    /// <param name="Narrators">Who reads it, from the listing's "(Narrator)" credits.</param>
    /// <param name="Publisher">The first publisher listed.</param>
    /// <param name="PublishDate">The date as Open Library writes it, e.g. "April 1998".</param>
    /// <param name="Isbn">An ISBN-13 when listed, else an ISBN-10.</param>
    /// <param name="Format">The physical format: "Audio cassette", "Audio CD".</param>
    /// <param name="Unabridged">True or false when the listing says, null when it does not.</param>
    public sealed record OpenLibraryAudioEdition(
        string Key,
        string? Title,
        IReadOnlyList<string> Narrators,
        string? Publisher,
        string? PublishDate,
        string? Isbn,
        string? Format,
        bool? Unabridged);
}
