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
using Listenarr.Application.FoundBooks.Contracts;
using Listenarr.Domain.Audiobooks.Audit;
using Listenarr.Domain.FoundBooks;

namespace Listenarr.Application.FoundBooks.Services
{
    /// <summary>One check as the row stores it and the API sends it.</summary>
    public sealed record FoundBookCheckDto(string Key, string Outcome, string Detail);

    public interface IFoundBookIdentityService
    {
        /// <summary>
        /// Judge one row's match again from what is on the row now, and write the
        /// answer if it changed. Returns the row as it stands afterwards.
        /// </summary>
        Task<FoundBook?> RejudgeAsync(int id, CancellationToken cancellationToken = default);

        /// <summary>Judge every row still on offer. Returns how many answers changed.</summary>
        Task<int> RejudgeAllAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// Hand what was heard on a row to the record it has just become, so the audit
        /// that follows an import judges those words instead of listening for them again.
        /// Returns whether anything was handed over.
        /// </summary>
        Task<bool> CarryHearingAsync(FoundBook row, int audiobookId, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Keeps each row's verdict on its match up to date. Nothing here listens or looks
    /// anything up: it holds what the row already knows against what its match claims,
    /// which is cheap enough to do after every scan, every listen and every change of
    /// match - so a judge that learns something re-judges every row for free.
    /// </summary>
    public sealed class FoundBookIdentityService(
        IFoundBookRepository repository,
        IAudiobookRepository audiobookRepository,
        IConfigurationService configurationService) : IFoundBookIdentityService
    {
        private const string NameSeparator = "; ";
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        public async Task<FoundBook?> RejudgeAsync(int id, CancellationToken cancellationToken = default)
        {
            var row = await repository.GetAsync(id, cancellationToken);
            if (row == null)
            {
                return null;
            }

            var record = row.MatchedAudiobookId is { } matched
                ? await audiobookRepository.GetByIdSnapshotAsync(matched, cancellationToken)
                : null;
            var (aliases, narrators) = await VocabularyAsync(cancellationToken);
            return await WriteAsync(row, Judge(row, record, aliases, narrators), cancellationToken)
                ? await repository.GetAsync(id, cancellationToken)
                : row;
        }

        public async Task<int> RejudgeAllAsync(CancellationToken cancellationToken = default)
        {
            var rows = (await repository.GetAllAsync(cancellationToken))
                .Where(row => row.State is FoundBookState.Pending or FoundBookState.Blocked)
                .ToList();
            if (rows.Count == 0)
            {
                return 0;
            }

            // One by one, and only the ones a row points at. Reading the whole library
            // to pick a couple of hundred records out of it was fifteen thousand rows,
            // descriptions and transcripts and all, twice a scan.
            var records = new Dictionary<int, Audiobook>();
            foreach (var wanted in rows.Where(row => row.MatchedAudiobookId.HasValue).Select(row => row.MatchedAudiobookId!.Value).Distinct())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await audiobookRepository.GetByIdSnapshotAsync(wanted, cancellationToken) is { } record)
                {
                    records[wanted] = record;
                }
            }
            var (aliases, narrators) = await VocabularyAsync(cancellationToken);

            var changed = 0;
            foreach (var row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var record = row.MatchedAudiobookId is { } id ? records.GetValueOrDefault(id) : null;
                if (await WriteAsync(row, Judge(row, record, aliases, narrators), cancellationToken))
                {
                    changed++;
                }
            }

            return changed;
        }

        /// <remarks>
        /// The row's listening identity is the audit's own, so the audit finds the
        /// transcript usable exactly when the record's first and last files are the ones
        /// that were heard, with the same model. A book that is converted on the way in
        /// becomes one new file and is listened to again, which is as it should be: that
        /// is the only check that the encode kept the whole book. A record that already
        /// carries a transcript keeps it - it was taken from that record's own files.
        /// </remarks>
        public async Task<bool> CarryHearingAsync(FoundBook row, int audiobookId, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(row);
            if (string.IsNullOrWhiteSpace(row.HeardTranscript) || string.IsNullOrWhiteSpace(row.HeardIdentity))
            {
                return false;
            }

            var record = await audiobookRepository.GetByIdSnapshotAsync(audiobookId, cancellationToken);
            if (record == null || !string.IsNullOrWhiteSpace(record.AudioAuditHeard))
            {
                return false;
            }

            var (aliases, narrators) = await VocabularyAsync(cancellationToken);
            var result = AudioIdentityMatcher.Judge(row.HeardTranscript, record.Title, record.Authors, record.Narrators, aliases, narrators);
            await audiobookRepository.SetAudioAuditAsync(
                audiobookId,
                new AudioAuditRecord(result.Verdict, result.Reason, row.HeardTranscript, result.Credits, row.HeardAt ?? DateTime.UtcNow, row.HeardIdentity),
                cancellationToken);
            return true;
        }

        private async Task<(IReadOnlyList<AuthorAlias> Aliases, IReadOnlyList<string> Narrators)> VocabularyAsync(CancellationToken cancellationToken)
        {
            var settings = await configurationService.GetApplicationSettingsAsync();
            return (AuthorAliases.Parse(settings.AuthorAliasesJson), await audiobookRepository.GetKnownNarratorsAsync(cancellationToken));
        }

        /// <summary>The verdict for a row, or null when nothing has been matched to it.</summary>
        internal static FoundBookIdentityVerdict? Judge(
            FoundBook row,
            Audiobook? record,
            IReadOnlyList<AuthorAlias>? aliases = null,
            IReadOnlyList<string>? knownNarrators = null)
        {
            var claim = ClaimFor(row, record);
            return claim == null
                ? null
                : FoundBookIdentityJudge.Judge(
                    new FoundBookEvidence(row.DetectedTitle, row.DetectedAuthor, row.DetectedAsin, row.TotalDurationSeconds, row.HeardTranscript),
                    claim,
                    aliases,
                    knownNarrators);
        }

        /// <summary>
        /// What the row's match says the book is. The edition chosen for the row speaks
        /// first, because that is the one Import will add; the library record the scan
        /// paired the files with fills in whatever the choice did not carry when it is the
        /// same edition, and stands alone when no edition was chosen.
        /// </summary>
        internal static FoundBookClaim? ClaimFor(FoundBook row, Audiobook? record)
        {
            var library = record == null
                ? null
                : new FoundBookClaim(
                    record.Asin,
                    record.Title,
                    record.Authors ?? [],
                    record.Narrators ?? [],
                    record.Runtime is > 0 ? record.Runtime.Value * 60.0 : null);

            if (string.IsNullOrWhiteSpace(row.MatchAsin) && string.IsNullOrWhiteSpace(row.MatchTitle))
            {
                return library;
            }

            var sameEdition = library != null
                && (string.IsNullOrWhiteSpace(row.MatchAsin)
                    || string.Equals(library.Asin, row.MatchAsin, StringComparison.OrdinalIgnoreCase));
            var authors = SplitAuthors(row.MatchAuthor);
            var narrators = SplitNames(row.MatchNarrators);
            return new FoundBookClaim(
                row.MatchAsin,
                row.MatchTitle,
                authors.Count > 0 || !sameEdition ? authors : library!.Authors,
                narrators.Count > 0 || !sameEdition ? narrators : library!.Narrators,
                row.MatchRuntimeSeconds is > 0 ? row.MatchRuntimeSeconds : sameEdition ? library!.RuntimeSeconds : null);
        }

        public const string StopsMidSentence = "The last file stops mid-sentence, so the end of the book is not here.";
        public const string EndsOnItsCredits = "The recording ends on its closing credits.";

        /// <summary>
        /// What the way the recording ends adds to the scan's verdict on whether it is all
        /// there. The scan can only count files; how the last one ends is the one thing
        /// that tells a severed book from a short edition, and it is already in the
        /// transcript.
        ///
        /// <para>
        /// Closing credits answer the question the numbering leaves open - files numbered
        /// from one with no total "could be missing the last part and nothing would say
        /// so", and credits say so. Prose that stops in the middle of a clause is the
        /// opposite: the end is not here. A whole sentence proves nothing either way.
        /// Laid over the scan's verdict rather than stored in its place, because the scan
        /// writes that verdict afresh every time and this is applied again after it.
        /// </para>
        /// </summary>
        internal static (FoundBookCompleteness Completeness, string? Reason) WithEnding(
            FoundBookCompleteness completeness,
            string? reason,
            string? transcript)
        {
            switch (AudioEndings.Of(AudioEndings.ClosingOf(transcript)))
            {
                case AudioEnding.MidClause when completeness is FoundBookCompleteness.Complete or FoundBookCompleteness.Unknown:
                    return (FoundBookCompleteness.Incomplete, StopsMidSentence);
                case AudioEnding.Credits when completeness == FoundBookCompleteness.Unknown:
                    return (FoundBookCompleteness.Complete, string.IsNullOrWhiteSpace(reason) ? EndsOnItsCredits : $"{reason} {EndsOnItsCredits}");
                default:
                    return (completeness, reason);
            }
        }

        private async Task<bool> WriteAsync(FoundBook row, FoundBookIdentityVerdict? verdict, CancellationToken cancellationToken)
        {
            var confidence = verdict?.Confidence;
            var standing = verdict == null ? null : FoundBookStandingNames.Of(verdict.Standing);
            var checks = verdict == null ? null : Serialize(verdict.Checks);
            var (completeness, reason) = WithEnding(row.Completeness, row.CompletenessReason, row.HeardTranscript);
            var credits = Credits(row);
            if (row.IdentityConfidence == confidence
                && string.Equals(row.IdentityStanding, standing, StringComparison.Ordinal)
                && string.Equals(row.IdentityChecksJson, checks, StringComparison.Ordinal)
                && row.Completeness == completeness
                && string.Equals(row.CompletenessReason, reason, StringComparison.Ordinal)
                && string.Equals(row.HeardTitle, credits.Title, StringComparison.Ordinal)
                && string.Equals(row.HeardAuthor, credits.Author, StringComparison.Ordinal)
                && string.Equals(row.HeardNarrator, credits.Narrator, StringComparison.Ordinal))
            {
                return false;
            }

            return await repository.UpdateAsync(row.Id, stored =>
            {
                stored.IdentityConfidence = confidence;
                stored.IdentityStanding = standing;
                stored.IdentityChecksJson = checks;
                stored.Completeness = completeness;
                stored.CompletenessReason = reason;
                stored.HeardTitle = credits.Title;
                stored.HeardAuthor = credits.Author;
                stored.HeardNarrator = credits.Narrator;
            }, cancellationToken);
        }

        /// <summary>
        /// The credits as the transcript reads now. The title, author and narrator kept on
        /// a row were read off its transcript when it was listened to, by the parser as it
        /// was then; the words do not change and the parser does, so they are read again
        /// with every judgement. A row whose title came out as "A novel" is put right by
        /// the next scan rather than by listening to it a second time - and, since the
        /// matcher remembers a row by its credits, is asked about again with the right one.
        /// </summary>
        internal static (string? Title, string? Author, string? Narrator) Credits(FoundBook row)
        {
            if (string.IsNullOrWhiteSpace(row.HeardTranscript))
            {
                return (row.HeardTitle, row.HeardAuthor, row.HeardNarrator);
            }

            var read = AudioCreditsParser.Parse(row.HeardTranscript);
            return (Clip(read.Title), Clip(read.Author), Clip(read.Narrator));
        }

        private static string? Clip(string? value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Length <= 500 ? value : value[..500];

        internal static string Serialize(IReadOnlyList<FoundBookCheck> checks) =>
            JsonSerializer.Serialize(checks.Select(check => new FoundBookCheckDto(check.Key, OutcomeName(check.Outcome), check.Detail)), Json);

        /// <summary>The stored checks, or none when the column is empty or is not what was written.</summary>
        public static IReadOnlyList<FoundBookCheckDto> Checks(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return [];
            }

            try
            {
                return JsonSerializer.Deserialize<List<FoundBookCheckDto>>(json, Json) ?? [];
            }
            catch (JsonException)
            {
                return [];
            }
        }

        private static string OutcomeName(FoundBookCheckOutcome outcome) => outcome switch
        {
            FoundBookCheckOutcome.Agrees => "agrees",
            FoundBookCheckOutcome.Disagrees => "disagrees",
            FoundBookCheckOutcome.Partly => "partly",
            _ => "unknown"
        };

        /// <summary>
        /// An edition's authors as the row keeps and shows them: "Jane Lindskold, David
        /// Weber". The first alone made a book by two people disagree with files tagged
        /// with the other one.
        /// </summary>
        public static string? JoinAuthors(IReadOnlyList<string>? authors)
        {
            var kept = (authors ?? []).Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim()).ToList();
            return kept.Count == 0 ? null : string.Join(", ", kept);
        }

        /// <summary>The authors in a row's match, however many were kept.</summary>
        public static IReadOnlyList<string> SplitAuthors(string? stored) =>
            string.IsNullOrWhiteSpace(stored)
                ? []
                : stored.Split([", ", "; ", " & "], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        /// <summary>Names as one stored value; null when there are none.</summary>
        public static string? JoinNames(IReadOnlyList<string>? names)
        {
            var kept = (names ?? []).Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim()).ToList();
            return kept.Count == 0 ? null : string.Join(NameSeparator, kept);
        }

        /// <summary>The names in a stored value.</summary>
        public static IReadOnlyList<string> SplitNames(string? stored) =>
            string.IsNullOrWhiteSpace(stored)
                ? []
                : stored.Split(NameSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}
