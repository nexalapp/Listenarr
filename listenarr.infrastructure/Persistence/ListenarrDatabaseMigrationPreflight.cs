using Microsoft.EntityFrameworkCore;

namespace Listenarr.Infrastructure.Persistence;

internal static class ListenarrDatabaseMigrationPreflight
{
    internal const string DurableFilesystemRecoveryMigrationId =
        "20260810160602_AddDurableFilesystemRecovery";
    internal const string RootFoldersMigrationId =
        "20260101172733_AddRootFolders";

    public static ListenarrDatabaseMigrationPreflightResult RepairLegacyData(
        ListenArrDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var applied = context.Database.GetAppliedMigrations()
            .ToHashSet(StringComparer.Ordinal);
        var normalizeDefaultRoots =
            applied.Contains(RootFoldersMigrationId)
            && !applied.Contains(DurableFilesystemRecoveryMigrationId);
        if (!normalizeDefaultRoots)
        {
            return default;
        }

        using var transaction = context.Database.BeginTransaction();
        var defaultRootsNormalized = context.Database.ExecuteSqlRaw(
            """
            UPDATE "RootFolders"
            SET "IsDefault" = 0
            WHERE "IsDefault" = 1
              AND "Id" <> (
                  SELECT MIN("Id")
                  FROM "RootFolders"
                  WHERE "IsDefault" = 1
              );
            """);
        transaction.Commit();

        return new ListenarrDatabaseMigrationPreflightResult(defaultRootsNormalized);
    }

    public static ListenarrDatabasePostMigrationRepairResult RepairPostMigrationData(
        ListenArrDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // The audit verdict is stored by name, so renaming the enum member orphans every
        // row already holding the old one: EF cannot map the string back and throws on any
        // query that reaches that audiobook, which takes the library page down. Ungated and
        // idempotent - it matches nothing on a database that never saw the old name, and
        // nothing again once it has run.
        var auditVerdictsRenamed = context.Database.ExecuteSqlRaw(
            """
            UPDATE "Audiobooks"
            SET "AudioAuditVerdict" = 'Incomplete'
            WHERE "AudioAuditVerdict" = 'RuntimeMismatch';
            """);

        // Failures recorded before the reason was a column kept the client's status in
        // their metadata and nothing else, so the Activity page says "Failed" for all of
        // them and a person has to open each one. The classifier can read those statuses,
        // so the backlog is given the reason it was missing. Nothing is blocked and nothing
        // is grabbed by this - it only names what already happened.
        var failureReasonsClassified = ClassifyRecordedFailures(context);

        var retiredKeysRestored = RestoreRetiredNzbKingKeys(context);

        var applied = context.Database.GetAppliedMigrations()
            .ToHashSet(StringComparer.Ordinal);
        if (applied.Contains(ReleaseIndexAsksMigrationId))
        {
            CarryOverKnownIndexAnswers(context);
        }

        if (!applied.Contains(DurableFilesystemRecoveryMigrationId))
        {
            return new ListenarrDatabasePostMigrationRepairResult(
                0,
                auditVerdictsRenamed,
                failureReasonsClassified,
                retiredKeysRestored);
        }

        using var transaction = context.Database.BeginTransaction();
        var moveJobsRepaired = context.Database.ExecuteSqlRaw(
            """
            UPDATE "MoveJobs"
            SET
                "Status" = 'NeedsAttention',
                "Error" = 'This move job was created by a pre-durable released version and cannot be resumed safely after upgrade.',
                "FailureKind" = 'Verification',
                "ActiveDeduplicationKey" = NULL,
                "UpdatedAt" = CURRENT_TIMESTAMP
            WHERE "ExecutionProtocolVersion" = 0
              AND "Status" NOT IN ('Completed', 'Failed')
              AND (
                  "Status" <> 'NeedsAttention'
                  OR "ActiveDeduplicationKey" IS NOT NULL
                  OR "FailureKind" <> 'Verification'
                  OR "Error" IS NULL
              );
            """);
        transaction.Commit();

        return new ListenarrDatabasePostMigrationRepairResult(
            moveJobsRepaired,
            auditVerdictsRenamed,
            failureReasonsClassified,
            retiredKeysRestored);
    }

    internal const string ReleaseIndexAsksMigrationId = "20261206184427_AddReleaseIndexAsks";

    /// <summary>
    /// Starts the per-index record with the two things already certain about every
    /// release held when it was introduced.
    ///
    /// A release that was found names the indexer that had it, and one that is ready
    /// names the index its NZB came from. Both are answers - "held" - that the record
    /// would otherwise not show until each release came round to be looked at again,
    /// which for a found release is thirty days. Nothing else is carried over, because
    /// nothing else is known: a release written off says "no free index holds this"
    /// without saying which indexes that was, which is the gap the record exists to
    /// close, and those are asked again instead.
    ///
    /// Run once: it does nothing unless the record is empty, so it cannot replace an
    /// answer the record has since learned for itself.
    /// </summary>
    internal static int CarryOverKnownIndexAnswers(ListenArrDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.ReleaseIndexAsks.Any())
        {
            return 0;
        }

        const string carried = "Carried over from the release as it stood when per-index records began.";
        var found = context.SuggestionReleases
            .AsNoTracking()
            .Where(release => release.Status == SuggestionReleaseStatus.Found && release.IndexerName != null)
            .Select(release => new
            {
                release.Asin,
                release.IndexerName,
                release.CheckedAt,
                release.Preparation,
                release.ResolvedVia,
                release.PayloadFingerprint,
                release.PreparedAt
            })
            .ToList();

        var rows = new Dictionary<(string Key, string Kind, string Index), ReleaseIndexAsk>();
        foreach (var release in found)
        {
            var key = release.Asin.Trim();
            var indexer = release.IndexerName!.Trim();
            if (key.Length == 0 || indexer.Length == 0)
            {
                continue;
            }

            rows.TryAdd((key.ToUpperInvariant(), ReleaseIndexAskKinds.Search, indexer.ToUpperInvariant()), new ReleaseIndexAsk
            {
                ReleaseKey = key,
                Kind = ReleaseIndexAskKinds.Search,
                IndexName = indexer,
                Answer = ReleaseIndexAnswers.Held,
                Detail = carried,
                RecordedAt = release.CheckedAt
            });

            // Only a forum release is resolved through the chain. An indexer's own hit
            // is "resolved via" that indexer, which is the row above said twice.
            var via = release.ResolvedVia?.Trim();
            if (release.Preparation == ReleasePreparationState.Ready
                && !string.IsNullOrEmpty(via)
                && string.Equals(indexer, "Abook.link", StringComparison.OrdinalIgnoreCase))
            {
                rows.TryAdd((key.ToUpperInvariant(), ReleaseIndexAskKinds.Resolve, via.ToUpperInvariant()), new ReleaseIndexAsk
                {
                    ReleaseKey = key,
                    Kind = ReleaseIndexAskKinds.Resolve,
                    IndexName = via,
                    Answer = ReleaseIndexAnswers.Held,
                    Subject = release.PayloadFingerprint,
                    Detail = carried,
                    RecordedAt = release.PreparedAt ?? release.CheckedAt
                });
            }
        }

        context.ReleaseIndexAsks.AddRange(rows.Values);
        context.SaveChanges();
        context.ChangeTracker.Clear();
        return rows.Count;
    }

    /// <summary>
    /// Returns every NZBKing key an earlier build retired on the strength of a 429.
    ///
    /// A 429 is NZBKing declining to serve a request, and it declines a key with no tokens
    /// left and a key it has never heard of with the same empty-bodied status - so it can
    /// establish that an allowance is spent and never that a key is gone. Read as deletion
    /// it retired this installation's whole pool of twenty-six keys over nine hours on
    /// 2026-11-05, each at the first refusal, and nothing metered could be resolved for the
    /// five days until every one of them was measured answering a search normally.
    ///
    /// Only the flag is cleared; balances are left where they stand. A key that really is
    /// spent says so at the next request, and that refusal now corrects the estimate to
    /// zero rather than writing the key off. Ungated and idempotent: it matches nothing on
    /// a database where no key was ever retired, and nothing again once it has run.
    /// </summary>
    internal static int RestoreRetiredNzbKingKeys(ListenArrDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var retired = context.NzbKingKeyStates
            .Where(state => state.KeyDeletedAt != null)
            .ToList();

        if (retired.Count == 0)
        {
            return 0;
        }

        var now = DateTime.UtcNow;
        foreach (var state in retired)
        {
            state.KeyDeletedAt = null;
            state.UpdatedAt = now;
        }

        context.SaveChanges();
        return retired.Count;
    }

    /// <summary>
    /// Gives each failure already on record the reason it was recorded without.
    ///
    /// Done in C# rather than SQL so the one classifier decides, here as everywhere: a
    /// CASE over status prefixes would be a second copy of that mapping, written in the
    /// one language where nothing checks it against the first. A failure whose status
    /// means nothing to the classifier is left alone rather than written as Unknown, so a
    /// later build that understands it can still have its say.
    /// </summary>
    internal static int ClassifyRecordedFailures(ListenArrDbContext context)
    {
        var unclassified = context.Downloads
            .Where(download =>
                download.Status == DownloadStatus.Failed &&
                download.FailureReason == null)
            .ToList();
        if (unclassified.Count == 0)
        {
            return 0;
        }

        var classified = 0;
        foreach (var download in unclassified)
        {
            var reason = NzbgetFailureMessageMapper.Classify(
                download.GetMetadataString("ClientFailureReason"));
            if (reason == DownloadFailureReason.Unknown)
            {
                continue;
            }

            download.FailureReason = reason;
            classified++;
        }

        if (classified > 0)
        {
            context.SaveChanges();
        }

        return classified;
    }
}

internal readonly record struct ListenarrDatabaseMigrationPreflightResult(
    int DefaultRootsNormalized);

internal readonly record struct ListenarrDatabasePostMigrationRepairResult(
    int MoveJobsRepaired,
    int AuditVerdictsRenamed,
    int FailureReasonsClassified,
    int RetiredNzbKingKeysRestored);
