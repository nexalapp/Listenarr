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
using Listenarr.Domain.FoundBooks;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using System.Text.Json;

namespace Listenarr.Infrastructure.Persistence.Configurations
{
    /// <summary>
    /// EF mapping for ApplicationSettings extracted from ListenArrDbContext.
    /// Handles pipe-delimited list conversions and JSON-serialized complex properties.
    /// </summary>
    public class ApplicationSettingsConfiguration : IEntityTypeConfiguration<ApplicationSettings>
    {
        private static ValueComparer<List<string>> StringListComparer() =>
            new ValueComparer<List<string>>(
                (c1, c2) => (c1 ?? new List<string>()).SequenceEqual(c2 ?? new List<string>()),
                c => (c ?? new List<string>()).Aggregate(0, (a, v) => HashCode.Combine(a, v.GetHashCode())),
                c => c == null ? new List<string>() : c.ToList()
            );

        private static ValueComparer<List<WebhookConfiguration>?> WebhookListComparer() =>
            new ValueComparer<List<WebhookConfiguration>?>(
                (c1, c2) => JsonSerializer.Serialize(c1, (JsonSerializerOptions?)null) == JsonSerializer.Serialize(c2, (JsonSerializerOptions?)null),
                c => c == null ? 0 : JsonSerializer.Serialize(c, (JsonSerializerOptions?)null).GetHashCode(),
                c => c == null ? null : JsonSerializer.Deserialize<List<WebhookConfiguration>>(JsonSerializer.Serialize(c, (JsonSerializerOptions?)null), (JsonSerializerOptions?)null)
            );

        private static ValueComparer<List<TagMapping>?> TagMappingListComparer() =>
            new ValueComparer<List<TagMapping>?>(
                (c1, c2) => JsonSerializer.Serialize(c1, (JsonSerializerOptions?)null) == JsonSerializer.Serialize(c2, (JsonSerializerOptions?)null),
                c => c == null ? 0 : JsonSerializer.Serialize(c, (JsonSerializerOptions?)null).GetHashCode(),
                c => c == null ? null : JsonSerializer.Deserialize<List<TagMapping>>(JsonSerializer.Serialize(c, (JsonSerializerOptions?)null), (JsonSerializerOptions?)null)
            );

        public void Configure(EntityTypeBuilder<ApplicationSettings> builder)
        {
            builder.Property(e => e.Version).IsConcurrencyToken();
            // AllowedFileExtensions stored as pipe-delimited list
            builder.Property(e => e.AllowedFileExtensions)
                .HasConversion(
                    v => string.Join("|", v ?? new List<string>()),
                    v => string.IsNullOrWhiteSpace(v) ? new List<string>() : v.Split('|', System.StringSplitOptions.RemoveEmptyEntries).ToList()
                );
            builder.Property(e => e.AllowedFileExtensions)
                .Metadata.SetValueComparer(StringListComparer());

            builder.Property(e => e.ImportBlacklistExtensions)
                .HasConversion(
                    v => string.Join("|", v ?? new List<string>()),
                    v => string.IsNullOrWhiteSpace(v) ? new List<string>() : v.Split('|', System.StringSplitOptions.RemoveEmptyEntries).ToList()
                );
            builder.Property(e => e.ImportBlacklistExtensions)
                .Metadata.SetValueComparer(StringListComparer());

            // EnabledNotificationTriggers stored as pipe-delimited list
            builder.Property(e => e.EnabledNotificationTriggers)
                .HasConversion(
                    v => string.Join("|", v ?? new List<string>()),
                    v => string.IsNullOrWhiteSpace(v) ? new List<string>() : v.Split('|', System.StringSplitOptions.RemoveEmptyEntries).ToList()
                );
            builder.Property(e => e.EnabledNotificationTriggers)
                .Metadata.SetValueComparer(StringListComparer());

            // Webhooks stored as JSON
            builder.Property(e => e.Webhooks)
                .HasConversion(
                    v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                    v => string.IsNullOrWhiteSpace(v)
                        ? null
                        : JsonSerializer.Deserialize<List<WebhookConfiguration>>(v, (JsonSerializerOptions?)null)
                );
            builder.Property(e => e.Webhooks)
                .Metadata.SetValueComparer(WebhookListComparer());

            // The existing library's files mostly already carry cover art, so this only
            // ever fills a gap. Defaulted at the column so an install that predates the
            // setting gets the same answer as a fresh one rather than silently off.
            builder.Property(e => e.EmbedCoverArtInTags).HasDefaultValue(true);
            builder.Property(e => e.TranscriptionEnabled).HasDefaultValue(false);
            builder.Property(e => e.TranscriptionModel).HasMaxLength(32).HasDefaultValue("base.en");
            builder.Property(e => e.AudioAuditOnImport).HasDefaultValue(false);
            builder.Property(e => e.AudioQualityProbeEnabled).HasDefaultValue(true);
            builder.Property(e => e.GenerativeOfferThresholdDb).HasDefaultValue(25.0);
            // The code default is on (ApplicationSettings) and the settings row is always
            // created in code, so this column default is never what a new install gets.
            // Left false on purpose: changing it is an AlterColumn, which SQLite performs by
            // rebuilding the whole table from the migration's own snapshot - and a snapshot
            // taken on one branch drops every settings column another branch added.
            builder.Property(e => e.RepairEnabled).HasDefaultValue(false);
            builder.Property(e => e.RepairMusicProtectionEnabled).HasDefaultValue(true);
            builder.Property(e => e.AutoRepairChapters).HasDefaultValue(true);
            builder.Property(e => e.AutoRepairAudio).HasDefaultValue(true);

            builder.Property(e => e.FoundBooksWatchFolders)
                .HasConversion(
                    v => string.Join("|", v ?? new List<string>()),
                    v => string.IsNullOrWhiteSpace(v) ? new List<string>() : v.Split('|', System.StringSplitOptions.RemoveEmptyEntries).ToList()
                );
            builder.Property(e => e.FoundBooksWatchFolders)
                .Metadata.SetValueComparer(StringListComparer());
            builder.Property(e => e.FoundBooksScanIntervalMinutes).HasDefaultValue(60);
            builder.Property(e => e.FoundBooksAutoAdd).HasDefaultValue(false);
            builder.Property(e => e.FoundBooksAutoAddChecks).HasMaxLength(64).HasDefaultValue(FoundBookAutoImportGate.AllChecks);
            builder.Property(e => e.FoundBooksAutoAddRule).HasMaxLength(32).HasDefaultValue(FoundBookAutoImportGate.EveryNamedCheck);
            builder.Property(e => e.SuggestionsBackgroundFetchIntervalMinutes).HasDefaultValue(1);
            builder.Property(e => e.SuggestionReleaseCheckIntervalSeconds).HasDefaultValue(30);
            builder.Property(e => e.AbookThanksPerHour).HasDefaultValue(60);
            builder.Property(e => e.UnobtainableRecheckDays).HasDefaultValue(7);

            // An empty JSON object, not an empty string: a row written before the
            // discovery tabs existed is read as "nothing followed yet", and the default
            // interval has to survive the upgrade or the background fetcher arrives
            // switched off on every existing install.
            builder.Property(e => e.DiscoverSettingsJson).HasDefaultValue("{}");
            builder.Property(e => e.DiscoverBackgroundFetchIntervalMinutes).HasDefaultValue(5);
            builder.Property(e => e.AutoGrabSettingsJson).HasDefaultValue("{}");
            builder.Property(e => e.JobPriorityOrderJson).HasDefaultValue("[]");
            builder.Property(e => e.ConversionLanes).HasDefaultValue(1);
            builder.Property(e => e.SuggestionReleaseCheckConcurrency).HasDefaultValue(4);
            builder.Property(e => e.PrepareReleasesEnabled).HasDefaultValue(true);
            builder.Property(e => e.PrepareReleasesMayUseMeteredIndexes).HasDefaultValue(false);
            builder.Property(e => e.NzbKingEnabled).HasDefaultValue(true);
            builder.Property(e => e.PlexServerUrl).HasMaxLength(512).HasDefaultValue(string.Empty);
            builder.Property(e => e.PlexToken).HasMaxLength(256).HasDefaultValue(string.Empty);

            // Tag mappings stored as JSON. Null is meaningful and is preserved: a row
            // written before this feature existed has no mapping, and that has to read
            // back as "use the shipped defaults" rather than as "write no tags".
            builder.Property(e => e.TagMappings)
                .HasConversion(
                    v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                    v => string.IsNullOrWhiteSpace(v)
                        ? null
                        : JsonSerializer.Deserialize<List<TagMapping>>(v, (JsonSerializerOptions?)null)
                );
            builder.Property(e => e.TagMappings)
                .Metadata.SetValueComparer(TagMappingListComparer());

            // An empty JSON array, not an empty string: rows that predate this column are
            // read straight back into the books page, and "" is not something it can parse.
            builder.Property(e => e.LibraryCustomFiltersJson)
                .HasDefaultValue("[]");
            builder.Property(e => e.LibraryLanguagesJson)
                .HasDefaultValue("[]");
            builder.Property(e => e.SeriesNameDropWordsJson)
                .HasDefaultValue(SeriesNameStyle.DefaultDropWordsJson);
            builder.Property(e => e.SeriesNamesKeptWholeJson)
                .HasDefaultValue("[]");
        }
    }
}
