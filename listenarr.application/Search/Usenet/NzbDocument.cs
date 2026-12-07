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
using System.Xml;

namespace Listenarr.Application.Search.Usenet
{
    /// <summary>One article of a file: which part it is, how to ask for it, how big it is.</summary>
    public readonly record struct NzbSegment(int Number, string MessageId, long Bytes);

    /// <summary>One file of a release, with the articles that make it up.</summary>
    public sealed record NzbFile(string Subject, string Poster, DateTime PostedUtc, IReadOnlyList<NzbSegment> Segments);

    /// <summary>
    /// Writes an NZB: the list of articles a download client fetches to rebuild a
    /// release. The format is the one every index hands out, so what is written here
    /// goes to the client down the same road as one fetched from an index.
    /// </summary>
    public static class NzbDocument
    {
        private const string Namespace = "http://www.newzbin.com/DTD/2003/nzb";

        public static byte[] Write(string group, IReadOnlyList<NzbFile> files)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(group);
            ArgumentNullException.ThrowIfNull(files);

            using var buffer = new MemoryStream();
            var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true };
            using (var xml = XmlWriter.Create(buffer, settings))
            {
                xml.WriteStartDocument();
                xml.WriteDocType("nzb", "-//newzBin//DTD NZB 1.1//EN", "http://www.newzbin.com/DTD/nzb/nzb-1.1.dtd", null);
                xml.WriteStartElement("nzb", Namespace);
                foreach (var file in files.Where(file => file.Segments.Count > 0))
                {
                    xml.WriteStartElement("file", Namespace);
                    xml.WriteAttributeString("poster", Clean(file.Poster));
                    xml.WriteAttributeString(
                        "date",
                        new DateTimeOffset(DateTime.SpecifyKind(file.PostedUtc, DateTimeKind.Utc))
                            .ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
                    xml.WriteAttributeString("subject", Clean(file.Subject));

                    xml.WriteStartElement("groups", Namespace);
                    xml.WriteElementString("group", Namespace, group);
                    xml.WriteEndElement();

                    xml.WriteStartElement("segments", Namespace);
                    foreach (var segment in file.Segments.OrderBy(segment => segment.Number))
                    {
                        xml.WriteStartElement("segment", Namespace);
                        xml.WriteAttributeString("bytes", segment.Bytes.ToString(CultureInfo.InvariantCulture));
                        xml.WriteAttributeString("number", segment.Number.ToString(CultureInfo.InvariantCulture));
                        xml.WriteString(Clean(segment.MessageId.Trim().TrimStart('<').TrimEnd('>')));
                        xml.WriteEndElement();
                    }

                    xml.WriteEndElement();
                    xml.WriteEndElement();
                }

                xml.WriteEndElement();
                xml.WriteEndDocument();
            }

            return buffer.ToArray();
        }

        /// <summary>
        /// A subject is whatever bytes the poster sent, and XML will not hold all of
        /// them. A control character is no part of a name, so it is dropped rather than
        /// allowed to make the whole document unwritable.
        /// </summary>
        private static string Clean(string value) =>
            value.All(XmlConvert.IsXmlChar) ? value : new string([.. value.Where(XmlConvert.IsXmlChar)]);
    }
}
