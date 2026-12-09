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

            var wanted = rows.Where(row => row.MatchedAudiobookId.HasValue).Select(row => row.MatchedAudiobookId!.Value).ToHashSet();
            var records = wanted.Count == 0
                ? []
                : (await audiobookRepository.GetAllAsync()).Where(book => wanted.Contains(book.Id)).ToDictionary(book => book.Id);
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
            var authors = SplitNames(row.MatchAuthor);
            var narrators = SplitNames(row.MatchNarrators);
            return new FoundBookClaim(
                row.MatchAsin,
                row.MatchTitle,
                authors.Count > 0 || !sameEdition ? authors : library!.Authors,
                narrators.Count > 0 || !sameEdition ? narrators : library!.Narrators,
                row.MatchRuntimeSeconds is > 0 ? row.MatchRuntimeSeconds : sameEdition ? library!.RuntimeSeconds : null);
        }

        private async Task<bool> WriteAsync(FoundBook row, FoundBookIdentityVerdict? verdict, CancellationToken cancellationToken)
        {
            var confidence = verdict?.Confidence;
            var standing = verdict == null ? null : FoundBookStandingNames.Of(verdict.Standing);
            var checks = verdict == null ? null : Serialize(verdict.Checks);
            if (row.IdentityConfidence == confidence
                && string.Equals(row.IdentityStanding, standing, StringComparison.Ordinal)
                && string.Equals(row.IdentityChecksJson, checks, StringComparison.Ordinal))
            {
                return false;
            }

            return await repository.UpdateAsync(row.Id, stored =>
            {
                stored.IdentityConfidence = confidence;
                stored.IdentityStanding = standing;
                stored.IdentityChecksJson = checks;
            }, cancellationToken);
        }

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
            _ => "unknown"
        };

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
