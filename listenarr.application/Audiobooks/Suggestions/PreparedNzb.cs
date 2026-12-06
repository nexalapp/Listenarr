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

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Listenarr.Application.Audiobooks.Suggestions
{
    /// <summary>
    /// What preparation leaves for the send: where the NZB is, and the password its
    /// archives need where the post gave one.
    ///
    /// <para>
    /// The two belong together. A forum post that gives a password is describing an
    /// archive nothing can unpack without it, and the post is the only place it is
    /// written. When a prepared release began to be sent from its stored address alone,
    /// without going back to the post, the password stopped arriving: measured
    /// 2026-12-02, the first day of it, 115 downloads were sent and not one carried a
    /// password, and 47 of them came back from NZBGet as WARNING/PASSWORD. Each was
    /// then blocked as a bad release, which it was not.
    /// </para>
    ///
    /// <para>
    /// Kept in the column that held the address alone, so that nothing about the
    /// database changes: an address by itself is what was stored before, and it reads
    /// as a release whose password was never recorded - which is not the same as one
    /// that needs none, and is why <see cref="PasswordKnown"/> exists.
    /// </para>
    /// </summary>
    public readonly record struct PreparedNzb(string Url, string? Password, bool PasswordKnown = true)
    {
        /// <summary>The stored form. Protect it: it holds the password.</summary>
        public string Pack() =>
            JsonSerializer.Serialize(new Envelope(Url, string.IsNullOrEmpty(Password) ? null : Password));

        /// <summary>
        /// Reads the stored form, or an address stored by itself before the password
        /// was kept with it.
        /// </summary>
        public static PreparedNzb Unpack(string? stored)
        {
            var value = (stored ?? string.Empty).Trim();
            if (value.StartsWith('{'))
            {
                try
                {
                    if (JsonSerializer.Deserialize<Envelope>(value) is { Url.Length: > 0 } envelope)
                    {
                        return new PreparedNzb(envelope.Url, envelope.Password);
                    }
                }
                catch (JsonException)
                {
                    // Not ours. Left as it was found, to fail where an address is used.
                }
            }

            return new PreparedNzb(value, null, PasswordKnown: false);
        }

        // A record prints every member it has, and one of these is a secret.
        public override string ToString() =>
            $"PreparedNzb {{ Password = {(Password is { Length: > 0 } ? "(set)" : "(none)")}, PasswordKnown = {PasswordKnown} }}";

        private sealed record Envelope(
            [property: JsonPropertyName("url")] string Url,
            [property: JsonPropertyName("password")] string? Password);
    }
}
