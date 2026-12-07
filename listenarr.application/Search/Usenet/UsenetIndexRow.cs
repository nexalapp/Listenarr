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
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Listenarr.Application.Search.Usenet
{
    /// <summary>
    /// The own index as a row of the indexer list.
    ///
    /// <para>
    /// It began beside the list, its login in a file of its own, on the reasoning that
    /// it was nobody's service to add. But it is entered where indexers are entered,
    /// switched on and off as they are and searched as they are, and a thing that is an
    /// indexer everywhere a person meets it and something else in storage has to be
    /// explained at each of those places. So it is a row of this implementation, and
    /// what a row has no column for - the login, the group, whether the group is being
    /// read - is in its settings, the way abook.link's login is.
    /// </para>
    /// </summary>
    public static partial class UsenetIndexRow
    {
        public const string Implementation = "UsenetIndex";
        public const string DefaultName = "Own index";

        public const string HostProperty = "news_host";
        public const string PortProperty = "news_port";
        public const string TlsProperty = "news_tls";
        public const string UsernameProperty = "news_username";

        /// <summary>
        /// Held in its protected form, and sent to nobody in any form - see
        /// <see cref="Shown"/>. The name is also one <c>ApiResponseRedactor.IsSensitiveKey</c>
        /// matches, so the general redaction hides it too.
        /// </summary>
        public const string PasswordProperty = "news_password";
        public const string GroupProperty = "news_group";

        /// <summary>Whether the group is being read. Changed by the switch on the card and by nothing else.</summary>
        public const string ReadingProperty = "news_reading";

        [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.-]{0,252}$")]
        private static partial Regex HostName();

        [GeneratedRegex(@"^[a-z0-9][a-z0-9.+_-]{1,127}$")]
        private static partial Regex GroupName();

        public static bool Is(Indexer? indexer) =>
            string.Equals(indexer?.Implementation, Implementation, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// A row as it starts out. Searched when a person searches, and not on the
        /// application's own initiative until they say so: what it answers with is
        /// matched on a subject line alone, and nothing has yet shown how often that
        /// names the right book.
        /// </summary>
        public static Indexer New() =>
            new()
            {
                Name = DefaultName,
                Implementation = Implementation,
                Type = "Usenet",
                IsEnabled = true,
                EnableRss = false,
                EnableAutomaticSearch = false,
                EnableInteractiveSearch = true,
            };

        public static NewsServerSettings Read(Indexer indexer)
        {
            ArgumentNullException.ThrowIfNull(indexer);
            return Read(indexer.AdditionalSettings);
        }

        /// <summary>
        /// Reads the settings as they are written. The password is whatever the blob
        /// holds - the protected form in a stored row, and possibly not in one a browser
        /// has just sent, which <see cref="Seal"/> is for.
        /// </summary>
        public static NewsServerSettings Read(string? additionalSettings)
        {
            if (string.IsNullOrWhiteSpace(additionalSettings))
            {
                return NewsServerSettings.Empty;
            }

            try
            {
                using var document = JsonDocument.Parse(additionalSettings);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    return NewsServerSettings.Empty;
                }

                var host = Text(root, HostProperty);
                var password = Text(root, PasswordProperty);
                var group = Text(root, GroupProperty).ToLowerInvariant();
                return new NewsServerSettings(
                    host,
                    Number(root, PortProperty) ?? NewsServerSettings.DefaultTlsPort,
                    Flag(root, TlsProperty) ?? true,
                    Text(root, UsernameProperty),
                    password.Length == 0 ? null : password,
                    group.Length == 0 ? NewsServerSettings.DefaultGroup : group,
                    (Flag(root, ReadingProperty) ?? false) && host.Length > 0);
            }
            catch (JsonException)
            {
                // Settings that cannot be read are no settings, which is also what
                // switches the reading off: nothing is contacted on a damaged row.
                return NewsServerSettings.Empty;
            }
        }

        /// <summary>Writes the settings into the row, leaving anything else it holds alone.</summary>
        public static void Write(Indexer indexer, NewsServerSettings settings)
        {
            ArgumentNullException.ThrowIfNull(indexer);
            ArgumentNullException.ThrowIfNull(settings);

            var root = Parse(indexer.AdditionalSettings) ?? [];
            root[HostProperty] = settings.Host;
            root[PortProperty] = settings.Port;
            root[TlsProperty] = settings.UseTls;
            root[UsernameProperty] = settings.Username;
            root[PasswordProperty] = settings.ProtectedPassword ?? string.Empty;
            root[GroupProperty] = settings.Group;
            root[ReadingProperty] = settings.Indexing;

            indexer.AdditionalSettings = root.ToJsonString();
            indexer.Type = "Usenet";

            // The address column is what the list shows. It is written from the settings
            // every time they are, so it cannot come to say something else.
            indexer.Url = settings.HasServer
                ? $"{(settings.UseTls ? "nntps" : "nntp")}://{settings.Host}:{settings.Port}"
                : string.Empty;
        }

        /// <summary>
        /// The row as any caller may be given it: the placeholder where the password is.
        ///
        /// <para>
        /// Indexer settings are redacted only for a caller who is neither on the local
        /// network nor an administrator, because the others are the ones who entered
        /// the keys and may need to read them back. That is not so of this password: it
        /// is only ever replaced, never read, and while the index had an endpoint of its
        /// own nothing returned it to anyone. Making it a row must not be what starts
        /// handing it out, even encrypted - so it is taken out here whoever asks, and a
        /// save that sends the placeholder back keeps the password held.
        /// </para>
        /// </summary>
        public static Indexer Shown(Indexer indexer)
        {
            ArgumentNullException.ThrowIfNull(indexer);
            if (!Is(indexer)
                || Parse(indexer.AdditionalSettings) is not { } root
                || root[PasswordProperty] is not JsonValue value
                || !value.TryGetValue<string>(out var held)
                || string.IsNullOrEmpty(held))
            {
                return indexer;
            }

            // A copy: the row handed in may be the one the database is tracking.
            var shown = JsonSerializer.Deserialize<Indexer>(JsonSerializer.Serialize(indexer))!;
            root[PasswordProperty] = ApiResponseRedactor.RedactedValue;
            shown.AdditionalSettings = root.ToJsonString();
            return shown;
        }

        /// <summary>Why these cannot be a news server to read, or null when they can.</summary>
        public static string? Problem(NewsServerSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            if (!settings.HasServer)
            {
                return "Enter the news server's name.";
            }

            if (!HostName().IsMatch(settings.Host))
            {
                return "That is not a server name: give the host alone, without a scheme or a port.";
            }

            if (settings.Port is < 1 or > 65535)
            {
                return "The port must be between 1 and 65535.";
            }

            return GroupName().IsMatch(settings.Group) ? null : "That is not a newsgroup name.";
        }

        /// <summary>
        /// Makes a row a browser sent fit to store, against the one already stored.
        ///
        /// <para>
        /// Three things are not the form's to decide. A password field left empty means
        /// the one already held, not none. The group is whatever it was unless the form
        /// names another. And whether the group is being read is never taken from the
        /// form at all: it would be the value from whenever the page was loaded, and
        /// saving a rename would switch back on a read that had been stopped since.
        /// </para>
        /// </summary>
        public static void Seal(
            Indexer indexer, string? storedSettings, Func<string, string> protect, Func<string, string> unprotect)
        {
            ArgumentNullException.ThrowIfNull(indexer);
            ArgumentNullException.ThrowIfNull(protect);
            ArgumentNullException.ThrowIfNull(unprotect);

            var given = Read(indexer.AdditionalSettings);
            var stored = Read(storedSettings);
            var password = given.ProtectedPassword is { Length: > 0 } entered && entered != ApiResponseRedactor.RedactedValue
                ? (IsProtected(entered, unprotect) ? entered : protect(entered))
                : stored.ProtectedPassword;

            Write(indexer, given with
            {
                ProtectedPassword = password,
                Group = Names(indexer.AdditionalSettings, GroupProperty) ? given.Group : stored.Group,
                Indexing = stored.Indexing && given.HasServer,
            });
        }

        private static bool IsProtected(string value, Func<string, string> unprotect)
        {
            try
            {
                unprotect(value);
                return true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return false;
            }
        }

        private static bool Names(string? additionalSettings, string property) =>
            Parse(additionalSettings) is { } root && root[property] is JsonValue value
            && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text);

        private static JsonObject? Parse(string? additionalSettings)
        {
            if (string.IsNullOrWhiteSpace(additionalSettings))
            {
                return null;
            }

            try
            {
                return JsonNode.Parse(additionalSettings) as JsonObject;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static string Text(JsonElement root, string property) =>
            root.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()?.Trim() ?? string.Empty
                : string.Empty;

        // A form sends a number as a number or as the text that was typed, and a
        // checkbox likewise; both are read.
        private static int? Number(JsonElement root, string property) =>
            root.TryGetProperty(property, out var value)
                ? value.ValueKind switch
                {
                    JsonValueKind.Number when value.TryGetInt32(out var number) => number,
                    JsonValueKind.String when int.TryParse(value.GetString(), out var number) => number,
                    _ => null,
                }
                : null;

        private static bool? Flag(JsonElement root, string property) =>
            root.TryGetProperty(property, out var value)
                ? value.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.String when bool.TryParse(value.GetString(), out var flag) => flag,
                    _ => null,
                }
                : null;
    }
}
