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

using System.Globalization;
using System.Text;
using Listenarr.Application.Search.Usenet;

namespace Listenarr.Infrastructure.Search.Usenet
{
    /// <summary>
    /// Reads one line of an overview listing: number, subject, poster, date,
    /// message-id, references, bytes, lines - tab between each (RFC 3977, 8.3).
    /// </summary>
    internal static class OverviewLineParser
    {
        private static readonly UTF8Encoding StrictUtf8 = new(false, throwOnInvalidBytes: true);

        public static bool TryParse(string line, out OverviewLine article)
        {
            article = default;

            // A leading dot is doubled on the wire so that a line of one dot can end the listing.
            var text = line.StartsWith("..", StringComparison.Ordinal) ? line.AsSpan(1) : line.AsSpan();

            Span<Range> fields = stackalloc Range[8];
            var count = text.Split(fields, '\t');
            if (count < 7
                || !long.TryParse(text[fields[0]], NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                return false;
            }

            var messageId = text[fields[4]].Trim();
            if (messageId.IsEmpty)
            {
                return false;
            }

            _ = long.TryParse(text[fields[6]].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var bytes);
            article = new OverviewLine(
                number,
                Text(text[fields[1]]),
                Text(text[fields[2]]),
                Date(text[fields[3]]),
                messageId.ToString(),
                bytes);
            return true;
        }

        /// <summary>
        /// The line was read a byte to a character. Most subjects are plain ASCII and
        /// are already right; one that is valid UTF-8 is read as that; anything else is
        /// left as the bytes it was.
        /// </summary>
        private static string Text(ReadOnlySpan<char> raw)
        {
            raw = raw.Trim();
            if (raw.IndexOfAnyInRange('\u0080', 'ÿ') < 0)
            {
                return raw.ToString();
            }

            try
            {
                return StrictUtf8.GetString(Encoding.Latin1.GetBytes(raw.ToString()));
            }
            catch (DecoderFallbackException)
            {
                return raw.ToString();
            }
        }

        private static DateTime? Date(ReadOnlySpan<char> raw)
        {
            // "Tue, 03 Dec 2024 10:11:12 +0000 (UTC)": the bracketed zone name is a comment.
            var comment = raw.IndexOf('(');
            var text = (comment >= 0 ? raw[..comment] : raw).Trim();
            return DateTimeOffset.TryParse(
                text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowWhiteSpaces, out var parsed)
                ? parsed.UtcDateTime
                : null;
        }
    }
}
