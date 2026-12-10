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
using Listenarr.Domain.Audiobooks.Audit;

namespace Listenarr.Domain.FoundBooks
{
    /// <summary>One way of asking the catalogue what a found book is.</summary>
    /// <param name="Title">The title to ask for.</param>
    /// <param name="Author">The author to ask for, or null to ask by title alone.</param>
    /// <param name="FromCredits">Whether this is what the recording said rather than what the tags say.</param>
    public sealed record FoundBookSearchTerm(string Title, string? Author, bool FromCredits = false);

    /// <summary>
    /// The questions to put to the catalogue for one found book, most literal first.
    ///
    /// <para>
    /// A tag is written by whoever ripped the book, for their own shelves: "DW07 -
    /// Pyramids", "Jack Reacher #18.5 - Not a Drill (2014)", "The Lost Power [MP3]",
    /// with "Read by Dick Hill" where the author should be. Asked for word for word, the
    /// catalogue has none of those - on 2026-12-09 the automatic match considered 122
    /// rows and matched none, and had been matching none or one of sixty for days - and
    /// asked for "Pyramids" by Terry Pratchett it has the book at once.
    /// </para>
    /// <para>
    /// So the tag is asked for as it stands, then with what is plainly not the title
    /// taken off it, a piece at a time. Nothing here decides what the book <em>is</em>:
    /// a shorter question only finds more candidates, and whether one of them is the
    /// book is still settled by its title, its author, its length and what was heard.
    /// That is why "Fahrenheit 451 - A Novel" is safe: asking for "A Novel" finds
    /// nothing that agrees, and the first question already found the book.
    /// </para>
    /// </summary>
    public static partial class FoundBookSearchTerms
    {
        /// <summary>The most questions asked about one book. Each is a catalogue search, and some take half a minute to say no.</summary>
        public const int Most = 6;

        // "[MP3]", "[Unabridged]", "(2014)", "(Unabridged)", and "{Marc Vietor}" - the
        // narrators this library's own naming writes into a name in braces.
        [GeneratedRegex(@"\s*\[[^\]]*\]|\s*\{[^}]*\}|\s*\((?:19|20)\d\d\)|\s*\((?:un)?abridged\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex Notes();

        // "DW07 - ", "SF-06: ", "Jack Reacher #18.5 - ", "Empire of Man 3 - ", "Evan Smoak 02 - ", "Mercer 2 - "
        [GeneratedRegex(
            @"^(?:[^\-–:]{1,40}?\s+(?:book\s+|bk\.?\s*|vol\.?\s*|#\s*)?\d{1,3}(?:\.\d)?|[A-Za-z]{1,6}-?\d{1,3})\s*[-–:]\s+(?<rest>\S.*)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex LabelThenTitle();

        // "SF-06 The Doomsday Key": a shelf code with no separator. The nought is what
        // tells a code from a title that opens on a number - "MI5 and Me", "B52 Bomber".
        [GeneratedRegex(@"^[A-Z]{2,6}-?0\d\s+(?<rest>[A-Z].*)$", RegexOptions.CultureInvariant)]
        private static partial Regex CodeThenTitle();

        // "Read by Dick Hill", "Narrated by Meghan Kelly": the reader, in the author's place.
        [GeneratedRegex(@"^\s*(?:read|narrated|performed)\s+by\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex ReaderCredit();

        [GeneratedRegex(@"\s*(?:&|;|,|\band\b)\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex BetweenNames();

        // A publisher's ident or half a sentence is what the credits parser sometimes
        // returns for a title; neither is worth a search.
        [GeneratedRegex(@"\b(?:audio|audible|presents?|production|division|recorded books|book (?:one|two|three|\d+) of)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
        private static partial Regex NotATitle();

        public static IReadOnlyList<FoundBookSearchTerm> For(
            string? title,
            string? author,
            string? heardTitle = null,
            string? heardAuthor = null,
            string? heardNarrator = null)
        {
            // The author tag is the reader's as often as not, and not always labelled:
            // "Read by Dick Hill" says so, "Kerry Shale" on a Lee Child story does not.
            // When the tag names the narrator the recording credits, it is the narrator.
            var tagged = Author(author);
            if (tagged != null && IsTheNarratorHeard(tagged, heardNarrator))
            {
                tagged = null;
            }

            var credited = Author(heardAuthor);
            var by = tagged ?? credited;
            var terms = new List<FoundBookSearchTerm>();

            var tidy = Tidy(title);
            Add(terms, tidy, by);
            var unlabelled = WithoutLabel(tidy, by);
            Add(terms, unlabelled, by);
            Add(terms, MainTitle(unlabelled ?? tidy), by);

            if (Plausible(heardTitle))
            {
                // Under the author the tags name, where they name one. The transcriber
                // spells what it hears - "Alistair Reynolds", "Terry Pratchet" - and the
                // tag, for all its faults, was typed by someone who could read the cover.
                // Where the two are different people and not one name spelled two ways,
                // the recording's own credit is asked by as well.
                var main = MainTitle(heardTitle);
                Add(terms, heardTitle!.Trim(), by, fromCredits: true);
                Add(terms, main, by, fromCredits: true);
                if (credited != null && tagged != null && !SpokenNameSimilarity.IsAnyOf(credited, [tagged]))
                {
                    Add(terms, main ?? heardTitle.Trim(), credited, fromCredits: true);
                }
            }

            return terms.Take(Most).ToList();
        }

        /// <summary>Whether a name is one of the narrators the recording credited, allowing for how the transcriber spelled it.</summary>
        public static bool IsTheNarratorHeard(string? name, string? heardNarrator) =>
            !string.IsNullOrWhiteSpace(name)
            && !string.IsNullOrWhiteSpace(heardNarrator)
            && SpokenNameSimilarity.IsAnyOf(
                name,
                heardNarrator.Split([" and ", ",", "&", ";"], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

        /// <summary>
        /// The author to ask by: the first of several, and nobody when the tag holds the
        /// reader's credit instead. The catalogue's author filter wants one name, and
        /// "David Weber &amp; John Ringo" as one name is an author it has never heard of.
        /// </summary>
        /// <summary>Whether an author tag holds the reader's credit instead: "Read by Dick Hill".</summary>
        public static bool IsReaderCredit(string? author) =>
            !string.IsNullOrWhiteSpace(author) && ReaderCredit().IsMatch(author);

        public static string? Author(string? author)
        {
            if (string.IsNullOrWhiteSpace(author) || ReaderCredit().IsMatch(author))
            {
                return null;
            }

            var first = BetweenNames().Split(author.Trim()).FirstOrDefault(name => !string.IsNullOrWhiteSpace(name))?.Trim();
            return string.IsNullOrWhiteSpace(first) ? null : first;
        }

        /// <summary>The tag without the notes a ripper hangs on it, and with a name typed in dots spelled out.</summary>
        internal static string? Tidy(string? title)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return null;
            }

            var text = Notes().Replace(title, " ");
            if (!text.Trim().Contains(' ', StringComparison.Ordinal) && (text.Contains('.', StringComparison.Ordinal) || text.Contains('_', StringComparison.Ordinal)))
            {
                // "Robert.Crais.-.The.Sentry"
                text = text.Replace('.', ' ').Replace('_', ' ');
            }

            text = Regex.Replace(text, @"\s+", " ").Trim(' ', '-', '–', ':', ',');
            return text.Length == 0 ? null : text;
        }

        /// <summary>
        /// The title with a shelf label, or the author's own name, taken off the front.
        /// Null when there is nothing in front to take.
        /// </summary>
        internal static string? WithoutLabel(string? title, string? author)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return null;
            }

            var match = LabelThenTitle().Match(title);
            if (!match.Success)
            {
                match = CodeThenTitle().Match(title);
            }

            if (match.Success)
            {
                return match.Groups["rest"].Value.Trim();
            }

            // "Robert Crais - The Sentry"
            var dash = title.IndexOf(" - ", StringComparison.Ordinal);
            if (dash > 0 && !string.IsNullOrWhiteSpace(author)
                && string.Equals(title[..dash].Trim(), author.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return title[(dash + 3)..].Trim();
            }

            return null;
        }

        /// <summary>The title in front of a subtitle - "The Ghost and the Poltergeist: Haunting Danielle, Book 3" - or null when it has none.</summary>
        internal static string? MainTitle(string? title)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return null;
            }

            var cut = title.IndexOfAny([':', ',']);
            var dash = title.IndexOf(" - ", StringComparison.Ordinal);
            if (dash > 0 && (cut < 0 || dash < cut))
            {
                cut = dash;
            }

            var main = cut > 0 ? title[..cut].Trim() : null;
            // One word in front of a comma or a colon is as often half a title as a whole one.
            return main != null && main.Contains(' ', StringComparison.Ordinal) ? main : null;
        }

        private static bool Plausible(string? heardTitle) =>
            !string.IsNullOrWhiteSpace(heardTitle)
            && char.IsUpper(heardTitle.TrimStart()[0])
            && !NotATitle().IsMatch(heardTitle)
            && heardTitle.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 10;

        private static void Add(List<FoundBookSearchTerm> terms, string? title, string? author, bool fromCredits = false)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return;
            }

            if (!terms.Any(term => string.Equals(term.Title, title, StringComparison.OrdinalIgnoreCase)
                && string.Equals(term.Author, author, StringComparison.OrdinalIgnoreCase)))
            {
                terms.Add(new FoundBookSearchTerm(title, author, fromCredits));
            }
        }
    }
}
