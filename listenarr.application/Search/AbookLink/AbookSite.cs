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
namespace Listenarr.Application.Search.AbookLink
{
    /// <summary>Which of abook.link's two forums a request is for.</summary>
    public enum AbookSite
    {
        /// <summary>
        /// The forum the releases were posted to until 2026-12-05, which its operators
        /// have kept at old.abook.link. Every topic number stored before that day, and
        /// every thank ever pressed, belongs to this one.
        /// </summary>
        Old,

        /// <summary>
        /// The forum that replaced it at abook.link itself: a different program with its
        /// own numbering, open by invitation only.
        /// </summary>
        New
    }

    /// <summary>
    /// A topic, and the forum that numbers it.
    ///
    /// <para>
    /// The new forum was built from the old one's posts and renumbered every one of
    /// them: the old forum's topic 107230 is the new forum's 94704, and the new
    /// forum's 107230 is a different book. A number without its forum is therefore
    /// not a reference to anything.
    /// </para>
    /// </summary>
    public readonly record struct AbookTopicRef(AbookSite Site, int Id)
    {
        private const string NewPrefix = "new:";

        public static AbookTopicRef Old(int id) => new(AbookSite.Old, id);

        public static AbookTopicRef New(int id) => new(AbookSite.New, id);

        /// <summary>What a result carries for whoever fetches it later.</summary>
        public string Reference => AbookSites.Reference(Site, Id);

        /// <summary>
        /// What the thank ledger files it under. The ledger has one column for the
        /// topic and the two forums' numbers overlap, so the new forum's are kept
        /// below zero where an old one can never be.
        /// </summary>
        public int LedgerKey => Site == AbookSite.New ? -Id : Id;

        /// <summary>
        /// Reads a stored reference: a bare number is the old forum's, which is what
        /// every reference written before the new forum existed is; the new forum's
        /// says so. Null for anything else.
        /// </summary>
        public static AbookTopicRef? Parse(string? reference)
        {
            if (string.IsNullOrWhiteSpace(reference))
            {
                return null;
            }

            var text = reference.Trim();
            if (text.StartsWith(NewPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return int.TryParse(text[NewPrefix.Length..], out var newId) && newId > 0 ? New(newId) : null;
            }

            return int.TryParse(text, out var oldId) && oldId > 0 ? Old(oldId) : null;
        }

        /// <summary>
        /// The topic an address is for, or null when it is not a topic's address. Both
        /// of the old forum's roots are read - a book listed before the move still
        /// carries the address it had then - and anything else, a catalogue's page
        /// included, names no topic.
        /// </summary>
        public static AbookTopicRef? FromUrl(string? url)
        {
            var text = AbookSites.Current(url?.Trim());
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }

            const string oldTopic = AbookSites.OldRoot + "index.php?topic=";
            const string newTopic = AbookSites.NewRoot + "d/";
            if (text.StartsWith(oldTopic, StringComparison.OrdinalIgnoreCase))
            {
                return Number(text[oldTopic.Length..]) is { } oldId ? Old(oldId) : null;
            }

            return text.StartsWith(newTopic, StringComparison.OrdinalIgnoreCase) && Number(text[newTopic.Length..]) is { } newId
                ? New(newId)
                : null;
        }

        /// <summary>The digits an address's topic number starts with; a forum appends ".0", "-a-title" or "#msg".</summary>
        private static int? Number(string rest)
        {
            var digits = new string([.. rest.TakeWhile(char.IsAsciiDigit)]);
            return int.TryParse(digits, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) && id > 0
                ? id
                : null;
        }
    }

    /// <summary>
    /// Where each forum lives.
    ///
    /// <para>
    /// The addresses were written out wherever a request was built, which is why the
    /// day the old forum moved to another host every one of them was wrong at once and
    /// none could be corrected without finding them all. They are here and nowhere else.
    /// </para>
    /// </summary>
    public static class AbookSites
    {
        /// <summary>The old forum's root, ending in a slash.</summary>
        public const string OldRoot = "https://old.abook.link/book/";

        /// <summary>The new forum's root, ending in a slash.</summary>
        public const string NewRoot = "https://abook.link/";

        /// <summary>Where the old forum was until it moved, which stored links still say.</summary>
        private const string OldRootBeforeTheMove = "https://abook.link/book/";

        /// <summary>The page a person would open to read a topic.</summary>
        public static string TopicUrl(AbookSite site, int topicId) => site switch
        {
            AbookSite.New => $"{NewRoot}d/{topicId}",
            _ => $"{OldRoot}index.php?topic={topicId}"
        };

        /// <summary>
        /// What a search result for a topic is called. A topic number means nothing
        /// without its forum - the two number their posts independently - so a result
        /// from the new one says so, and the plain form stays the old forum's because
        /// that is what every stored result already is.
        /// </summary>
        public static string ResultId(AbookSite site, int topicId) => site switch
        {
            AbookSite.New => $"abook:new:{topicId}",
            _ => $"abook:{topicId}"
        };

        /// <summary>
        /// What a result carries for whoever fetches it later. The old forum's is the
        /// bare topic number, which is what every stored result holds and what the
        /// fetching path reads; the new forum's is deliberately not a number, so that
        /// path cannot take it for one of its own and fetch a different book.
        /// </summary>
        public static string Reference(AbookSite site, int topicId) => site switch
        {
            AbookSite.New => $"new:{topicId}",
            _ => topicId.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };

        /// <summary>
        /// An address as it is now. One saved before the old forum moved is rewritten to
        /// where the same page is; anything else comes back unchanged.
        /// </summary>
        public static string? Current(string? url) =>
            url is not null && url.StartsWith(OldRootBeforeTheMove, StringComparison.OrdinalIgnoreCase)
                ? string.Concat(OldRoot, url.AsSpan(OldRootBeforeTheMove.Length))
                : url;
    }
}
