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
namespace Listenarr.Domain.Audiobooks.Audit
{
    /// <summary>What adopting the recording on disk would write, or why it is not offered.</summary>
    /// <param name="Offered">Whether the record may take the recording's facts.</param>
    /// <param name="Reason">Said either way, so a refusal is never silent.</param>
    /// <param name="Narrators">The narrators to write, or null to leave them.</param>
    /// <param name="RuntimeMinutes">The runtime to write, or null to leave it.</param>
    public sealed record RecordingAdoptionPlan(
        bool Offered,
        string Reason,
        IReadOnlyList<string>? Narrators,
        int? RuntimeMinutes);

    /// <summary>
    /// Whether a library record may be made to describe the recording it holds.
    ///
    /// <para>
    /// A catalogue lists the editions on sale, so the files are often another recording
    /// of the right book: a cassette-era reading, a narrator since replaced. The record
    /// then carries that edition's narrator and runtime, and every later check measures
    /// the files against a recording they are not. Found on disk already imports such a
    /// book as the recording it is (<c>FoundBookEdition</c>); this is the same move for a
    /// book already in the library.
    /// </para>
    /// <para>
    /// The book's own facts stay - title, author, series, description, cover - and the
    /// recording's are taken from the audio: the narrator heard, the length measured.
    /// That is only safe for a recording known to be this book and known to be whole,
    /// because a runtime taken from the files can no longer say anything is missing.
    /// So the transcript must name the book, the closing must be the publisher's credits,
    /// and the audio must not run so long it is more than one book or the same one twice.
    /// </para>
    /// </summary>
    public static partial class RecordingAdoption
    {
        /// <summary>
        /// The same line Found on disk draws: no single book measured here ran past 1.03x
        /// its listed runtime, while packs and doubled files ran 2x and more.
        /// </summary>
        public const double MoreThanOneBook = 1.8;

        /// <summary>A runtime this close to the files already describes them.</summary>
        public const double SameLength = 0.08;

        public static RecordingAdoptionPlan Plan(
            AudioAuditVerdict verdict,
            string? heardNarrator,
            string? transcript,
            double measuredSeconds,
            int? runtimeMinutes)
        {
            if (verdict is not (AudioAuditVerdict.Match or AudioAuditVerdict.NarratorMismatch))
            {
                return Refuse(verdict == AudioAuditVerdict.NotAudited
                    ? "This book has not been transcribed yet."
                    : "The recording has to name this book before its narrator and length can describe it.");
            }

            if (measuredSeconds <= 0)
            {
                return Refuse("The files have no measured length.");
            }

            var measured = measuredSeconds / 60.0;
            if (runtimeMinutes is > 0 && measured > runtimeMinutes.Value * MoreThanOneBook)
            {
                return Refuse(
                    $"The files run {Hours(measured)}, {measured / runtimeMinutes.Value:0.0} times the {Hours(runtimeMinutes.Value)} on record: more than one book, or this one twice. Sort the files out first.");
            }

            if (AudioEndings.Of(AudioEndings.ClosingOf(transcript)) != AudioEnding.Credits)
            {
                return Refuse("The closing credits were not heard, so nothing shows this recording is complete.");
            }

            var heard = verdict == AudioAuditVerdict.NarratorMismatch ? HeardNames(heardNarrator) : [];
            var spelling = "";
            if (heard.Count > 0 && !ClosingAgrees(AudioEndings.ClosingOf(transcript), heard))
            {
                // Whisper spells a name differently at each end of the book - "Valarie
                // Falken" in the opening, "Valerie Falcon" in the credits - and writing the
                // wrong one in as fact is worse than leaving the record's.
                heard = [];
                spelling = " The closing credits spell the narrator differently, so set the narrator by hand.";
            }

            var newRuntime = runtimeMinutes is not > 0
                || Math.Abs(measured - runtimeMinutes.Value) > runtimeMinutes.Value * SameLength
                ? (int?)Math.Round(measured)
                : null;
            if (heard.Count == 0 && newRuntime == null)
            {
                return Refuse("The record already describes this recording." + spelling);
            }

            var changes = new List<string>();
            if (heard.Count > 0)
            {
                changes.Add($"read by {string.Join(", ", heard)}");
            }

            if (newRuntime != null)
            {
                changes.Add($"running {Hours(newRuntime.Value)}");
            }

            return new(
                true,
                $"The recording names this book and ends on its credits. The record will say it is {string.Join(", ", changes)}, and keep that through metadata refreshes.{spelling}",
                heard.Count > 0 ? heard : null,
                newRuntime);
        }

        /// <summary>Several readers arrive comma-separated, older transcripts joined with "and".</summary>
        public static List<string> HeardNames(string? heardNarrator) =>
            string.IsNullOrWhiteSpace(heardNarrator)
                ? []
                : [.. heardNarrator
                    .Split([",", "&", " and "], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(name => name.Length > 2)];

        /// <summary>
        /// Whether the closing credits, where they name a reader at all, name the one heard.
        /// Credits that name nobody leave the opening's word standing.
        /// </summary>
        private static bool ClosingAgrees(string? closing, IReadOnlyList<string> heard)
        {
            if (string.IsNullOrWhiteSpace(closing) || !ReaderCue().IsMatch(closing))
            {
                return true;
            }

            return heard.All(name => closing.Contains(name, StringComparison.OrdinalIgnoreCase));
        }

        [System.Text.RegularExpressions.GeneratedRegex(@"\b(read|narrated|performed)\s+by\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
        private static partial System.Text.RegularExpressions.Regex ReaderCue();

        private static RecordingAdoptionPlan Refuse(string reason) => new(false, reason, null, null);

        private static string Hours(double minutes) => $"{(int)(minutes / 60)}h {(int)Math.Round(minutes % 60):00}m";
    }
}
