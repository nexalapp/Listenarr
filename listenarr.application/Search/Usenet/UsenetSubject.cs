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

using System.Text.RegularExpressions;

namespace Listenarr.Application.Search.Usenet
{
    /// <summary>
    /// What an article's subject says about where it belongs: which file, and which
    /// part of it.
    ///
    /// <para>
    /// A binary is posted as a run of articles sharing one subject but for a counter,
    /// "(17/70)". Everything else in the subject - the file's place in the post, its
    /// name, its size - stays the same from part to part, so the subject with the
    /// counter set to its first value names the file. Measured 2026-12-06 on 197,225
    /// file subjects from kept NZBs: 97% end in such a counter and 96% carry the file
    /// name in quotes.
    /// </para>
    ///
    /// <para>
    /// It is the <em>last</em> counter that counts parts. A subject may carry an earlier
    /// one for the file's place in the post - "[03/12]", or less helpfully "(03/12)" -
    /// and that one is part of the file's name here.
    /// </para>
    /// </summary>
    public readonly partial record struct UsenetSubject(string FileSubject, int Part, int Parts)
    {
        [GeneratedRegex(@"\((\d{1,6})/(\d{1,6})\)", RegexOptions.RightToLeft)]
        private static partial Regex PartCounter();

        [GeneratedRegex(@"\s+")]
        private static partial Regex Whitespace();

        public static UsenetSubject Parse(string? subject)
        {
            var text = Whitespace().Replace(subject ?? string.Empty, " ").Trim();
            var counter = PartCounter().Match(text);
            if (!counter.Success
                || !int.TryParse(counter.Groups[1].ValueSpan, out var part)
                || !int.TryParse(counter.Groups[2].ValueSpan, out var parts)
                || parts < 1
                || part > parts)
            {
                // No counter is a file posted whole in one article.
                return new UsenetSubject(text, 1, 1);
            }

            // A zeroth part is how some posters number a file's first: kept as it comes,
            // because all that is asked of the number is that it tells parts apart.
            var file = string.Concat(
                text.AsSpan(0, counter.Index), $"(1/{parts})", text.AsSpan(counter.Index + counter.Length));
            return new UsenetSubject(file, part, parts);
        }
    }
}
