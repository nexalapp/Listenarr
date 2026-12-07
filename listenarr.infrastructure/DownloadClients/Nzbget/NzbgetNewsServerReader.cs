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
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Listenarr.Infrastructure.DownloadClients.Nzbget
{
    /// <summary>One of the news servers in NZBGet's configuration.</summary>
    internal sealed record NzbgetNewsServer(
        int Number,
        bool Active,
        int Level,
        string Host,
        int Port,
        bool Encrypted,
        string Username,
        string Password,
        int Connections)
    {
        /// <summary>Written out by hand: the generated text would carry the password into any log line.</summary>
        public override string ToString() => $"Server{Number} ({Host}:{Port})";
    }

    /// <summary>
    /// Reads the news servers out of NZBGet's loaded configuration, which its <c>config</c>
    /// call returns as a flat list of names and values: <c>Server1.Host</c>,
    /// <c>Server1.Port</c> and so on.
    /// </summary>
    internal sealed partial class NzbgetNewsServerReader(NzbgetXmlRpcClient xmlRpcClient)
    {
        [GeneratedRegex(@"^Server(\d+)\.(\w+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex ServerOption();

        public async Task<IReadOnlyList<NzbgetNewsServer>> ReadAsync(
            DownloadClientConfiguration client, CancellationToken cancellationToken)
        {
            var result = await xmlRpcClient.CallAsync(
                new NzbgetXmlRpcRequest { Client = client, MethodName = "config" },
                cancellationToken);
            return Parse(result);
        }

        internal static IReadOnlyList<NzbgetNewsServer> Parse(XElement result)
        {
            var data = result.Element("array")?.Element("data")
                ?? throw new InvalidOperationException("Invalid NZBGet config response: expected array/data.");

            var servers = new SortedDictionary<int, Dictionary<string, string>>();
            foreach (var entry in data.Elements("value").Select(value => value.Element("struct")).OfType<XElement>())
            {
                var members = entry.Elements("member").ToDictionary(
                    member => member.Element("name")?.Value ?? string.Empty,
                    member => Scalar(member.Element("value")),
                    StringComparer.Ordinal);
                if (!members.TryGetValue("Name", out var name)
                    || ServerOption().Match(name) is not { Success: true } option
                    || !int.TryParse(option.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                {
                    continue;
                }

                if (!servers.TryGetValue(number, out var options))
                {
                    servers[number] = options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                }

                options[option.Groups[2].Value] = members.GetValueOrDefault("Value", string.Empty);
            }

            return
            [
                .. servers.Select(pair => new NzbgetNewsServer(
                    pair.Key,
                    // Absent means a version from before the option existed, where every server was in use.
                    !pair.Value.TryGetValue("Active", out var active) || Yes(active),
                    Number(pair.Value, "Level", 0),
                    pair.Value.GetValueOrDefault("Host", string.Empty).Trim(),
                    Number(pair.Value, "Port", 119),
                    Yes(pair.Value.GetValueOrDefault("Encryption", string.Empty)),
                    pair.Value.GetValueOrDefault("Username", string.Empty).Trim(),
                    pair.Value.GetValueOrDefault("Password", string.Empty),
                    Number(pair.Value, "Connections", 0))),
            ];
        }

        private static string Scalar(XElement? value) =>
            value is null ? string.Empty : value.Elements().FirstOrDefault()?.Value ?? value.Value;

        private static bool Yes(string value) =>
            value.Trim() is var text
            && (text.Equals("yes", StringComparison.OrdinalIgnoreCase) || text.Equals("true", StringComparison.OrdinalIgnoreCase) || text == "1");

        private static int Number(Dictionary<string, string> options, string name, int otherwise) =>
            options.TryGetValue(name, out var text)
            && int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                ? number
                : otherwise;
    }
}
