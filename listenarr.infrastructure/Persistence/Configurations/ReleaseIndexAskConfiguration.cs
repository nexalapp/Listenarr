/*
 * Listenarr - Audiobook Management System
 * Copyright (C) 2024-2025 Robbie Davis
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

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Listenarr.Infrastructure.Persistence.Configurations
{
    public class ReleaseIndexAskConfiguration : IEntityTypeConfiguration<ReleaseIndexAsk>
    {
        public void Configure(EntityTypeBuilder<ReleaseIndexAsk> builder)
        {
            builder.HasKey(ask => ask.Id);

            builder.Property(ask => ask.ReleaseKey).IsRequired().HasMaxLength(32);
            builder.Property(ask => ask.Kind).IsRequired().HasMaxLength(16);
            builder.Property(ask => ask.IndexName).IsRequired().HasMaxLength(128);
            builder.Property(ask => ask.Answer).IsRequired().HasMaxLength(24);
            builder.Property(ask => ask.Subject).HasMaxLength(64);
            builder.Property(ask => ask.Detail).HasMaxLength(512);

            // One row per release per question per index: the latest thing known. It is
            // also how a release's rows are read, since the key leads.
            builder.HasIndex(ask => new { ask.ReleaseKey, ask.Kind, ask.IndexName }).IsUnique();

            // "What has this index said, and about how many" is the coverage page's
            // whole question, and it is asked index by index.
            builder.HasIndex(ask => new { ask.Kind, ask.IndexName, ask.Answer });
        }
    }
}
