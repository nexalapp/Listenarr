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

namespace Listenarr.Domain.Audiobooks.Audit
{
    /// <summary>
    /// Reads the spoken credits out of a transcript.
    ///
    /// <para>
    /// Audiobooks open and close with a formula: the title, "by" the author, "read by"
    /// or "narrated by" the narrator, usually in that order and usually in the first
    /// minute. The parser looks for the connectives and takes the short phrases around
    /// them. It is deliberately loose — whisper drops commas and mishears names — and
    /// the result is evidence for a score, never a value that gets written anywhere.
    /// </para>
    /// </summary>
    public static partial class AudioCreditsParser
    {
        /// <summary>A credit longer than this is a sentence that happened to contain "by".</summary>
        public const int MaxCreditWords = 7;

        // A name is capitalised words, initials allowed, joined by "and" or "&". Case
        // matters here — without it "by the way" reads as an author called "the way" —
        // so the keywords carry their own (?i) and the pattern as a whole does not.
        private const string Name = @"(?:[A-Z]\.|[A-Z][\w'\-]*)(?:(?:\s+(?:(?i:and)\s+|&\s+)?|(?<=\.))(?:[A-Z]\.|[A-Z][\w'\-]*)){0,6}";

        // "red|reed" only in the "... for you by" form: whisper routinely hears "read
        // for you by" as "Red for you by", and that phrase cannot be anything else. A
        // bare "Red by X" is left alone, because it is a title far more often than a slip.
        [GeneratedRegex(@"\b(?:(?i:read|narrated|performed|voiced)\s+(?i:for you\s+)?|(?i:red|reed)\s+(?i:for you)\s+)(?i:by)\s+(?<narrator>" + Name + ")")]
        private static partial Regex NarratedBy();

        /// <summary>A line break between the cue word and its "by": "performed\nby X".</summary>
        [GeneratedRegex(@"\b((?i:read|narrated|performed|voiced|written))\s*\r?\n\s*(?i:by)\b")]
        private static partial Regex CueSplit();

        /// <summary>A line break between "by" and the name it introduces: "read by\nWanda McCaddon".</summary>
        [GeneratedRegex(@"\b(?i:by)\s*\r?\n\s*(?=[A-Z])([A-Z][\w'\-.]*)")]
        private static partial Regex NameSplit();

        /// <summary>
        /// Where a closing stops crediting this book and starts advertising others.
        ///
        /// <para>
        /// A Random House tape ends "Among the many other titles by Michael Crichton,
        /// available on audio from Random House, are Airframe, read by Blair Brown, The
        /// Lost World, read by Anthony Heald...". Every name after that belongs to a
        /// different book, and the parser used to take the first of them as this book's
        /// narrator.
        /// </para>
        /// </summary>
        [GeneratedRegex(@"(?i:\b(?:other|more) (?:titles|books|audiobooks|works)\b|\balso available\b|\bavailable (?:on audio |in audio |from )|\blook for\b|\bcoming soon\b|\bother recordings\b)")]
        private static partial Regex Trailer();

        // 160, not 80: "The Audio Partners Publishing Corporation is pleased to present Dead
        // Man's Mirror" is 83 characters, and capped at 80 the match began three letters in.
        [GeneratedRegex(@"(?<title>[^.;:!?\n]{2,160}?)\s*[,.:]?\s+(?i:written\s+)?(?i:by)\s+(?<author>" + Name + ")")]
        private static partial Regex TitleBy();

        /// <summary>Words that say credits are being read, which is where a title before "by" is a title.</summary>
        [GeneratedRegex(@"(?i:presents|production of|recording of|audiobook|audio book|this has been|that was|listening to|written by|narrated by|read by|performed by)")]
        private static partial Regex Cue();

        // The leading character class matters: whisper puts the whole announcement in
        // quotation marks often enough, and anchored on whitespace alone the stripper
        // never fired. Pines came through as "Brilliance Audio presents the unabridged
        // recording of 'Pines" because one double quote stood in front of it.
        [GeneratedRegex(@"^[\s""'\u2018\u2019\u201c\u201d]*(?i:this is|this has been|that was|you are listening to|you have been listening to|you've been listening to|welcome to|(?:[\w.&']+\s+){0,4}presents|(?:[\w.&']+\s+){0,8}(?:is|are)\s+(?:pleased|proud|delighted)\s+to\s+present|(?:[\w.&']+\s+){0,6}(?:audio|audiobooks|books|media|publishing|publishers|press|house|corporation|studios|productions|recordings|digital|library)\s+present|(?:the )?audiobook(?: edition)? of|(?:an?|the) (?:[\w.&']+\s+){0,3}audio ?(?:book|books)? (?:production|recording|edition|presentation) of|(?:an?|the) (?:[\w.&']+\s+){0,3}(?:production|recording|presentation|edition) of|side\s+(?:one|two|three|four|five|six|\d{1,2})\b|[a-z]{1,3}[-\s]?\d{2,7}(?:-\d{1,4})?\b|\d{5,7}\b)[\s,.:;""'\u2018\u2019\u201c\u201d-]*")]
        private static partial Regex Preamble();

        /// <summary>The closing formula without an author: "This has been a Hachette Audio production of Drive."</summary>
        [GeneratedRegex(@"(?i:this has been|that was|you have been listening to|you've been listening to)\s+(?<title>[^.;:!?\n]{2,100})")]
        private static partial Regex ClosingTitle();

        /// <summary>
        /// A clause that is nothing but crew roles, so the "by" after it credits the crew
        /// and not the book.
        ///
        /// <para>
        /// The Barsoom Project's closing reads "Engineered and directed by Judy Young.
        /// Edited by Ted Scott. Music by Michael Whelan." Each is an "X by Y", and the
        /// first of them went on the record as the book's title and author.
        /// </para>
        /// <para>
        /// The whole clause has to be roles, joined by nothing but "and" or a comma. A role
        /// word merely at the end is not enough: Soul Music is a book by Terry Pratchett.
        /// </para>
        /// </summary>
        [GeneratedRegex(@"^(?i:(?:executive\s+|associate\s+|co[-\s]?)?(?:produced|producer|producers|production|engineered|engineer|directed|director|edited|editor|mixed|mastered|recorded|abridged|adapted|arranged|music|sound\s+design|cover\s+design|cover\s+art|casting|post[-\s]?production)(?:\s*(?:,|and|&)\s*)?)+$")]
        private static partial Regex Crew();

        /// <summary>
        /// A role that takes a "by" of its own and does not name this book's author, whatever
        /// stands in front of it.
        ///
        /// <para>
        /// Dealing in Futures is a collection, and each story carries a note saying where it
        /// first appeared: "Alien Stars, Baen Books, edited by Elizabeth Mitchell". The parser
        /// read that as the book, and reported a Joe Haldeman collection as a book by its
        /// anthology's editor. Unlike a crew line this cannot be recognised from the clause
        /// alone - the words before "by" are a real title - so it is the word immediately in
        /// front of the "by" that disqualifies it.
        /// </para>
        /// </summary>
        [GeneratedRegex(@"(?i:\b(?:edited|compiled|selected|collected|translated|abridged|adapted|introduced|illustrated|published|distributed|licensed)$)")]
        private static partial Regex NotTheAuthorsBy();

        /// <summary>
        /// A clause that says what kind of thing the book is rather than what it is called,
        /// so the title is the clause in front of it.
        ///
        /// <para>
        /// Every one of these was on the Found tab as a book's title on 2026-12-10:
        /// "A novel" ("Strip. A novel. By Thomas Perry."), "a Jack Reacher novel", "Twelve
        /// Hercule Poirot Mysteries", "18 Unabridged Stories", "Mind Dimensions Book III",
        /// and plain "Written" - the cue word itself, when "Written by" opens its own line.
        /// </para>
        /// </summary>
        [GeneratedRegex(
            @"^(?i:written|(?:an?|the)\s+(?:[\w'’\-]+\s+){0,4}(?:novel|novella|mystery|thriller|short\s+story|story|adventure|romance|memoir|tale)|"
            + @"(?:[\w'’\-]+\s+){0,2}(?:\d+|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|thirteen|\w+teen|twenty)\s+(?:[\w'’\-]+\s+){0,3}(?:stories|mysteries|tales|novellas|plays|adventures)(?:\s+.*)?|"
            + @"(?:[\w'’\-]+\s+){0,5}(?:book|volume|part)\s+[\w]+(?:\s+of\s+.*)?|"
            + @"(?:complete\s+and\s+)?unabridged)$")]
        private static partial Regex SaysWhatKind();

        /// <summary>The same, hung on the end of the title: ", a Jack Reacher short story", ", Book 3 of the Breakers Series", " - 13 Mysteries from the Travels of Hercule Poirot".</summary>
        [GeneratedRegex(
            @"(?i:\s*[,\-–]\s+(?:an?|the)\s+(?:[\w'’\-]+\s+){0,4}(?:novel|novella|mystery|thriller|short\s+story|story|adventure)|"
            + @"\s*[,\-–]\s+(?:\d+|\w+)\s+(?:[\w'’\-]+\s+){0,3}(?:stories|mysteries|tales|novellas|plays)(?:\s+.*)?|"
            + @"\s*,?\s+(?:book|volume)\s+\w+\s+of\s+.*|"
            + @"\s*,\s+(?:book|volume)\s+\w+|"
            + @"\s*,\s+(?:the\s+)?(?:[\w'’\-]+\s+){1,4}(?:book|volume)\s+\w+)$")]
        private static partial Regex TrailingKind();

        // "Side one, Guardians of the West": a cassette rip announces the side first.
        [GeneratedRegex(@"^\s*(?i:side\s+\w+)\s*[,.:]\s*")]
        private static partial Regex CassetteSide();

        // "Nowhere Like This A Harley Cole Mystery": no comma, but an article in the
        // middle of a run of capitals and a kind-word at the end.
        [GeneratedRegex(@"\s+(?:An?|The)\s+(?:[A-Z][\w'’\-]+\s+){1,3}(?:Novel|Mystery|Thriller|Story|Adventure)$")]
        private static partial Regex TrailingKindUnpunctuated();

        /// <summary>
        /// A narrator's name the transcriber broke across two lines: "Read by Hugh\nFraser",
        /// "performed by Peter J.\nFernandez". Only a first name or a first name and an
        /// initial is mended - two whole words before the break are a whole name, and the
        /// line after them is the story ("Read by Garrick Hagon\nThey looked out...").
        /// </summary>
        [GeneratedRegex(@"\b((?i:read|narrated|performed|voiced)\s+(?i:for you\s+)?(?i:by)\s+[A-Z][\w'\-]*(?:\s+[A-Z]\.)?)\s*\r?\n\s*(?!(?:Chapter|Part|Book|Prologue|Introduction|Foreword|The|This|A|An|It|He|She|They|In|On|At|When|I|Copyright|Production)\b)(?=[A-Z][a-z])")]
        private static partial Regex NarratorSplit();

        /// <summary>
        /// "Copyright 1989 by Larry Niven, Stephen Barnes" names the author, and the words
        /// before its "by" are a notice rather than this book's title.
        /// </summary>
        [GeneratedRegex(@"^(?i:(?:audio\s+recording\s+|sound\s+recording\s+|℗\s*|©\s*)?copyright(?:\s+\d{4})?)$")]
        private static partial Regex CopyrightNotice();

        /// <summary>
        /// A closing that credits the house without ever naming the book: "This has been an
        /// Audible Frontiers production." There is no title in it to take.
        /// </summary>
        [GeneratedRegex(@"^(?i:(?:an?|the)\s+)?[\w.&'\u2019\s-]*?\b(?:production|recording|presentation|edition|audiobook|audio\s+book)$")]
        private static partial Regex NamesNoBook();

        [GeneratedRegex(@"\[[^\]]*\]|\([^)]*\)|\*[^*]*\*")]
        private static partial Regex SoundTag();

        [GeneratedRegex(@"(?i:\bpresents\b|this is audible|audible presents|read (?:for you )?by|narrated by|performed by|written by|an? (?:[\w.&']+\s+){0,3}audio ?(?:book )?(?:production|recording|presentation|edition)|unabridged)")]
        private static partial Regex OpeningCue();

        [GeneratedRegex(@"(?i:this has been|that was|we hope you(?:'ve| have) enjoyed|thank you for listening|you(?:'ve| have) been listening|the end\b|produced by|directed by|copyright|all rights reserved|production of|audio production)")]
        private static partial Regex ClosingCue();

        /// <summary>Whether a stretch reads as a publisher's opening: "X presents Title by Author, read by Narrator".</summary>
        public static bool LooksLikeOpeningCredits(string? transcript) =>
            !string.IsNullOrWhiteSpace(transcript) && OpeningCue().IsMatch(transcript);

        /// <summary>Whether a stretch reads as the closing: "this has been", "we hope you've enjoyed", the copyright line.</summary>
        public static bool LooksLikeClosingCredits(string? transcript) =>
            !string.IsNullOrWhiteSpace(transcript) && ClosingCue().IsMatch(transcript);

        /// <summary>
        /// The credits of one book, read out of its opening and closing.
        ///
        /// <para>
        /// The two halves are parsed apart and the opening wins every field it fills.
        /// An opening names this book; a closing frequently sells others, and where they
        /// disagree the opening is the one talking about the recording in hand.
        /// </para>
        /// </summary>
        public static AudioCredits Parse(string? transcript)
        {
            if (string.IsNullOrWhiteSpace(transcript))
            {
                return AudioCredits.Empty;
            }

            transcript = WithoutLoops(transcript);
            var marker = transcript.IndexOf(AudioAuditTranscript.ClosingMarker, StringComparison.Ordinal);
            if (marker < 0)
            {
                return ParseOne(transcript);
            }

            var opening = ParseOne(transcript[..marker]);
            var closing = ParseOne(transcript[(marker + AudioAuditTranscript.ClosingMarker.Length)..]);
            return new AudioCredits(
                opening.Title ?? closing.Title,
                opening.Author ?? closing.Author,
                opening.Narrator ?? closing.Narrator);
        }


        /// <summary>
        /// The transcript with a repeated line collapsed to one.
        ///
        /// <para>
        /// Whisper loops when there is nothing to hear. Given a branded ident over music it
        /// will emit one invented sentence over and over - "This is a book called The New
        /// World", nine times, on a book that is nothing of the sort. A line the transcriber
        /// wrote three times running is an artefact of the decoder, not something the
        /// narrator said, and reading credits out of it invents a different book.
        /// </para>
        /// <para>
        /// Only consecutive repeats are collapsed. A phrase that genuinely recurs across a
        /// transcript - a series name in the opening and again in the closing - is not this,
        /// and is worth keeping.
        /// </para>
        /// </summary>
        internal static string WithoutLoops(string transcript)
        {
            var lines = transcript.Split('\n');
            if (lines.Length < 3)
            {
                return transcript;
            }

            var kept = new List<string>(lines.Length);
            var run = 0;
            for (var index = 0; index < lines.Length; index++)
            {
                var same = index > 0
                    && string.Equals(lines[index].Trim(), lines[index - 1].Trim(), StringComparison.OrdinalIgnoreCase)
                    && lines[index].Trim().Length > 0;
                run = same ? run + 1 : 0;
                if (run < RepeatsBeforeItIsAnArtefact)
                {
                    kept.Add(lines[index]);
                }
            }

            return string.Join('\n', kept);
        }

        /// <summary>
        /// How many times running a line may appear before the rest are dropped. Two is a
        /// refrain; the third is the decoder stuck.
        /// </summary>
        private const int RepeatsBeforeItIsAnArtefact = 2;

        private static AudioCredits ParseOne(string? transcript)
        {
            if (string.IsNullOrWhiteSpace(transcript))
            {
                return AudioCredits.Empty;
            }

            // Everything from the first "other titles by ..." on is an advertisement for
            // other books, and the names in it are theirs.
            var trailer = Trailer().Match(transcript);
            if (trailer.Success)
            {
                transcript = transcript[..trailer.Index];
                if (string.IsNullOrWhiteSpace(transcript))
                {
                    return AudioCredits.Empty;
                }
            }

            // Whisper marks non-speech in brackets — "[Music]", "(applause)" — and those
            // are not part of any title. They do mark a break, as does the seam between
            // the opening and the closing, so each becomes a stop rather than a space:
            // otherwise the last words of the story run into the first of the credits.
            // A line break is a full stop, not a space. Whisper breaks lines where the
            // reader pauses, so "Read by Garrick Hagon\nThey looked out..." is two
            // sentences; flattened to a space, the story's first capitalised word joined
            // the narrator's name and the record was credited to "Garrick Hagon They".
            // Whisper breaks a line where the reader pauses and also where the line simply
            // got long, and a break of the second kind lands inside the credit itself:
            // Pines reads "...performed\nby Paul Michael Garcia". Every break becomes a
            // full stop below, which is what keeps a narrator's name from running into the
            // story, and it severs that cue. So mend the two places a break can split a
            // credit before the stops go in: after the cue word and before its "by", and
            // after "by" and before the name.
            transcript = CueSplit().Replace(transcript, "$1 by");
            transcript = NameSplit().Replace(transcript, "by $1");
            transcript = NarratorSplit().Replace(transcript, "$1 ");
            // ">>" is the transcriber's mark for a change of speaker, not a word.
            transcript = transcript.Replace(">>", " ", StringComparison.Ordinal);

            var text = SoundTag().Replace(
                transcript.Replace("\r\n", " . ").Replace("\n", " . ").Replace("\r", " . "),
                " . ");
            string? narrator = null;
            var narrated = NarratedBy().Match(text);
            if (narrated.Success)
            {
                narrator = Clean(narrated.Groups["narrator"].Value);
                // Take the narrator out so "read by X" cannot also read as "by X" the author.
                text = text.Remove(narrated.Index, narrated.Length);
            }

            string? title = null;
            string? author = null;
            var titled = BestTitleBy(text);
            if (titled != null)
            {
                author = Clean(titled.Groups["author"].Value);
                title = TitleBefore(text[..titled.Index], LastClause(titled.Groups["title"].Value));
            }
            else
            {
                var closing = ClosingTitle().Match(text);
                if (closing.Success)
                {
                    title = Clean(StripPreamble(closing.Groups["title"].Value));
                }
            }

            // Both of these credit something other than the book, and taking the words
            // around them as a title put "Engineered and directed" and "an Audible Frontiers
            // production" on the record as the titles of The Barsoom Project.
            if (title != null && (CopyrightNotice().IsMatch(title) || NamesNoBook().IsMatch(title)))
            {
                title = null;
            }

            return new AudioCredits(
                title is { Length: > 0 } t && Words(t) <= MaxCreditWords * 2 ? t : null,
                author is { Length: > 0 } a && Words(a) <= MaxCreditWords ? a : null,
                narrator is { Length: > 0 } n && Words(n) <= MaxCreditWords ? n : null);
        }

        /// <summary>
        /// Of every "X by Y" in the text, the one most likely to be the credits: an
        /// author of two or more words, near a cue such as "presents" or "read by", and
        /// with a short title. Prose says "by" too — "by the way", "by the river" — and
        /// the first match is as likely to be that as the credits.
        /// </summary>
        private static Match? BestTitleBy(string text)
        {
            Match? best = null;
            var bestScore = int.MinValue;
            foreach (Match match in TitleBy().Matches(text))
            {
                var author = match.Groups["author"].Value;
                var title = LastClause(match.Groups["title"].Value);
                var authorWords = Words(author);
                if (authorWords == 0 || authorWords > MaxCreditWords)
                {
                    continue;
                }

                // A crew credit is not a candidate at all. Scoring it down is not enough:
                // in a closing it sits beside the copyright notice, which scores the same.
                if (Crew().IsMatch(title.Trim()))
                {
                    continue;
                }

                // Nor is an editor, a translator or an abridger, whatever precedes them.
                if (NotTheAuthorsBy().IsMatch(title.TrimEnd(' ', ',', '.', ';', ':')))
                {
                    continue;
                }

                var score = 0;
                score += authorWords >= 2 ? 2 : -1;
                score += Words(title) <= MaxCreditWords * 2 ? 1 : -3;
                var contextStart = Math.Max(0, match.Index - 80);
                var context = text.Substring(contextStart, Math.Min(text.Length - contextStart, match.Length + 160));
                score += Cue().IsMatch(context) ? 3 : 0;
                if (score > bestScore)
                {
                    best = match;
                    bestScore = score;
                }
            }

            return best;
        }

        /// <summary>
        /// The title in the clause before "by", or in the one before that when the clause
        /// only says what kind of book it is. "Strip. A novel. By Thomas Perry." has its
        /// title two stops back; so does a title on one line with "Mind Dimensions Book III"
        /// on the next and "Written by" on the third.
        /// </summary>
        private static string TitleBefore(string before, string clause)
        {
            for (var step = 0; step < 3; step++)
            {
                var candidate = Clean(StripPreamble(WithoutTrailingKind(Clean(StripPreamble(CassetteSide().Replace(clause, string.Empty))))));
                if (candidate.Length > 0 && !SaysWhatKind().IsMatch(candidate))
                {
                    return candidate;
                }

                before = before.TrimEnd(' ', '.', ',', ';', ':', '!', '?', '"', '“', '”', '\'');
                if (before.Length == 0)
                {
                    return candidate;
                }

                clause = LastClause(before);
                before = before[..^clause.Length];
            }

            return Clean(StripPreamble(clause));
        }

        private static string WithoutTrailingKind(string title)
        {
            var trimmed = TrailingKind().Replace(title, string.Empty);
            trimmed = TrailingKindUnpunctuated().Replace(trimmed, string.Empty);
            // Never to nothing: a title that is all kind-words is still the only title there is.
            return trimmed.Trim().Length == 0 ? title : trimmed;
        }

        /// <summary>"This has been a Hachette Audio production of Drive" → "Drive". Preambles stack, so strip until none is left.</summary>
        private static string StripPreamble(string value)
        {
            var current = value.Trim();
            while (true)
            {
                var next = Preamble().Replace(current, string.Empty, 1).Trim();
                if (next.Length == current.Length || next.Length == 0)
                {
                    return next.Length == 0 ? current : next;
                }

                current = next;
            }
        }

        /// <summary>The last clause before "by": drop anything before a stop.</summary>
        private static string LastClause(string value)
        {
            var trimmed = value.Trim();
            var lastStop = trimmed.LastIndexOfAny(['.', '!', '?', ';']);
            return lastStop >= 0 ? trimmed[(lastStop + 1)..] : trimmed;
        }

        private static string Clean(string value) =>
            value.Trim().Trim('.', ',', ':', ';', '"', '“', '”', '\'', '-', '–', '—').Trim();

        private static int Words(string value) =>
            value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
    }
}
