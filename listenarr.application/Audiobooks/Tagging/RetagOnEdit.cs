using System.Text;
using Microsoft.Extensions.Logging;

namespace Listenarr.Application.Audiobooks.Tagging
{
    /// <summary>
    /// Keeps a book's files in step with its record after the record is edited.
    ///
    /// <para>
    /// Tags used to be written at only two moments: when a scan finished an import, and
    /// when a conversion produced its M4B. Anything learned about a book afterwards — a
    /// series a metadata refresh found, a title corrected by hand, a narrator adopted from
    /// the closing credits — stayed in the database and never reached the file, so Plex,
    /// which reads nothing but the file, kept showing what the download arrived with.
    /// Measured on the live library on 2026-12-18: 115 books whose album tag no longer
    /// matched their record, most of them imported or converted correctly at the time and
    /// edited later.
    /// </para>
    /// <para>
    /// So every path that edits a record compares the fields a tag write reads before and
    /// after the save, and queues an automatic tag write when they differ. It is an
    /// automatic write like the one a scan queues: it obeys the same setting, the same
    /// locks and the same planner, and a book whose files already agree costs nothing.
    /// </para>
    /// </summary>
    public interface IRetagOnEdit
    {
        /// <summary>
        /// Queue an automatic tag write when <paramref name="before"/> and
        /// <paramref name="after"/> (from <see cref="TaggedFields.Fingerprint"/>) differ.
        /// Never throws: the edit has already been saved, and a refusal must not undo it.
        /// </summary>
        Task QueueIfChangedAsync(
            int audiobookId,
            string before,
            string after,
            string reason,
            CancellationToken cancellationToken = default);
    }

    /// <summary>The fields of a record that a tag write reads, as one comparable string.</summary>
    public static class TaggedFields
    {
        /// <summary>
        /// Everything <see cref="Audiobook.CreateBasicAudioMetadata"/> and the tag planner
        /// take from the record. Series memberships are included as well as the legacy
        /// series pair: the album tag brackets every series a book belongs to.
        /// </summary>
        public static string Fingerprint(Audiobook audiobook)
        {
            ArgumentNullException.ThrowIfNull(audiobook);

            var builder = new StringBuilder();
            Append(builder, audiobook.Title);
            Append(builder, audiobook.Subtitle);
            Append(builder, audiobook.Edition);
            Append(builder, audiobook.Authors);
            Append(builder, audiobook.Narrators);
            Append(builder, audiobook.Publisher);
            Append(builder, audiobook.Language);
            Append(builder, audiobook.Asin);
            Append(builder, audiobook.Series);
            Append(builder, audiobook.SeriesNumber);
            Append(builder, audiobook.Description);
            Append(builder, audiobook.Genres);
            Append(builder, audiobook.PublishYear);

            if (audiobook.SeriesMemberships != null)
            {
                foreach (var membership in audiobook.SeriesMemberships
                             .OrderByDescending(m => m.IsPrimary)
                             .ThenBy(m => m.SortOrder)
                             .ThenBy(m => m.SeriesName, StringComparer.Ordinal))
                {
                    Append(builder, membership.SeriesName);
                    Append(builder, membership.SeriesNumber);
                }
            }

            return builder.ToString();
        }

        private static void Append(StringBuilder builder, string? value) =>
            builder.Append(value ?? string.Empty).Append('\u001f');

        private static void Append(StringBuilder builder, IEnumerable<string>? values)
        {
            if (values != null)
            {
                builder.AppendJoin('\u001e', values);
            }

            builder.Append('\u001f');
        }
    }

    public sealed class RetagOnEdit(
        ITagQueueService tagQueue,
        ILogger<RetagOnEdit> logger) : IRetagOnEdit
    {
        public async Task QueueIfChangedAsync(
            int audiobookId,
            string before,
            string after,
            string reason,
            CancellationToken cancellationToken = default)
        {
            if (string.Equals(before, after, StringComparison.Ordinal))
            {
                return;
            }

            try
            {
                var result = await tagQueue.EnqueueAsync(
                    audiobookId,
                    TagTrigger.Automatic,
                    cancellationToken: cancellationToken);

                if (result.Queued)
                {
                    logger.LogInformation(
                        "Queued tag write {JobId} for audiobook {AudiobookId}: its record changed ({Reason})",
                        result.JobId,
                        audiobookId,
                        reason);
                }
                else
                {
                    // Disabled, no M4B, or already queued. A job already queued reads the
                    // record when it runs, so it will write the edit too.
                    logger.LogDebug(
                        "No tag write queued for audiobook {AudiobookId} after {Reason}: {Outcome}",
                        audiobookId,
                        reason,
                        result.Outcome);
                }
            }
            catch (Exception exception) when (
                exception is not OperationCanceledException
                && exception is not OutOfMemoryException
                && exception is not StackOverflowException)
            {
                logger.LogWarning(
                    exception,
                    "Could not queue a tag write for audiobook {AudiobookId} after {Reason}",
                    audiobookId,
                    reason);
            }
        }
    }
}
