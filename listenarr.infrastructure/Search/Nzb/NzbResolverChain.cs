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
using Listenarr.Application.Search.Guards;
using Listenarr.Application.Search.Nzb;
using Microsoft.Extensions.Logging;

namespace Listenarr.Infrastructure.Search.Nzb
{
    /// <summary>
    /// Asks each resolver in order until one produces an NZB.
    ///
    /// Order matters for cost, not just preference: the free indexes are asked first so a
    /// metered allowance is only spent on releases the free ones genuinely lack. Every
    /// answer is kept, successful or not, because "nothing was found" is not an
    /// actionable message — "NZBIndex had it but incomplete, Binsearch agreed, NZBKing was
    /// out of budget" is.
    /// </summary>
    public class NzbResolverChain : INzbResolverChain
    {
        private readonly IReadOnlyList<INzbResolver> _resolvers;
        private readonly MeteredIndexYield _yield;
        private readonly IConfigurationService _configuration;
        private readonly IToastService _toasts;
        private readonly TimeProvider _time;
        private readonly ILogger<NzbResolverChain> _logger;

        public NzbResolverChain(
            IEnumerable<INzbResolver> resolvers,
            MeteredIndexYield yield,
            IConfigurationService configuration,
            IToastService toasts,
            TimeProvider time,
            ILogger<NzbResolverChain> logger)
        {
            ArgumentNullException.ThrowIfNull(resolvers);
            _resolvers = resolvers.OrderBy(r => r.Order).ToList();
            _yield = yield ?? throw new ArgumentNullException(nameof(yield));
            _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
            _toasts = toasts ?? throw new ArgumentNullException(nameof(toasts));
            _time = time ?? throw new ArgumentNullException(nameof(time));
            _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        }

        public async Task<NzbResolution> ResolveAsync(
            string? searchString,
            bool meteredAllowed = true,
            CancellationToken ct = default,
            DateTime? postedAt = null,
            long? statedSizeBytes = null)
        {
            if (string.IsNullOrWhiteSpace(searchString))
            {
                return new NzbResolution(false, null, null,
                [
                    NzbResolverResult.Failed("(none)", NzbResolutionFailure.NothingToResolve,
                        "The post did not yield a search string.")
                ]);
            }

            var attempts = new List<NzbResolverResult>();

            foreach (var resolver in Serving)
            {
                ct.ThrowIfCancellationRequested();

                if (RuledOut(resolver, meteredAllowed, postedAt, _time.GetUtcNow().UtcDateTime) is { } unasked)
                {
                    attempts.Add(unasked);
                    continue;
                }

                var result = WholeOrPiece(await resolver.ResolveAsync(searchString, ct), statedSizeBytes);
                if (resolver.IsMetered)
                {
                    result = result with { Metered = true };
                    await RecordMeteredYieldAsync(resolver.Name, result);
                }

                attempts.Add(result);

                if (result.Succeeded && result.NzbUrl is { Length: > 0 })
                {
                    _logger.LogInformation("Resolved {Search} via {Resolver}", searchString, resolver.Name);
                    return new NzbResolution(true, result.NzbUrl, resolver.Name, attempts);
                }

                _logger.LogDebug("{Resolver} did not resolve {Search}: {Detail}",
                    resolver.Name, searchString, result.Detail);
            }

            return new NzbResolution(false, null, null, attempts);
        }

        public IReadOnlyList<string> IndexNames => [.. Serving.Select(resolver => resolver.Name)];

        /// <summary>The indexes there to be asked just now, in order. Read each time: one can come into service while the app runs.</summary>
        private IEnumerable<INzbResolver> Serving => _resolvers.Where(resolver => resolver.InService);

        public NzbResolution? KnownWithoutAsking(DateTime? postedAt, bool meteredAllowed = true)
        {
            var now = _time.GetUtcNow().UtcDateTime;
            var attempts = new List<NzbResolverResult>();

            foreach (var resolver in Serving)
            {
                if (RuledOut(resolver, meteredAllowed, postedAt, now) is not { } unasked)
                {
                    return null;
                }

                attempts.Add(unasked);
            }

            // With no index at all there is nothing known either: that is a chain with
            // nobody to ask, and it is for asking to report.
            return attempts.Count == 0 ? null : new NzbResolution(false, null, null, attempts);
        }

        /// <summary>
        /// What is recorded for an index that is not going to be asked, or null when it
        /// is. Recorded rather than skipped silently, every time: "the free indexes had
        /// nothing and we chose not to ask the metered one" is a different answer from
        /// "nothing holds this", and the page says which.
        /// </summary>
        private NzbResolverResult? RuledOut(
            INzbResolver resolver, bool meteredAllowed, DateTime? postedAt, DateTime now)
        {
            if (postedAt is { } posted && resolver.Retention is { } kept && now - posted > kept)
            {
                // Not a guess about this index: it has dropped everything this old. So
                // it is the index's own answer - nothing here - reached without the
                // request, and the release is not left waiting on it.
                var gone = NzbResolverResult.Failed(resolver.Name, NzbResolutionFailure.NotIndexed,
                    $"Not asked: this was put up {(now - posted).TotalDays:N0} days ago, and "
                    + $"{resolver.Name} keeps {kept.TotalDays:N0}.");
                gone = gone with { Asked = false };
                return resolver.IsMetered ? gone with { Metered = true } : gone;
            }

            if (resolver.IsMetered && !meteredAllowed)
            {
                return NotAsked(resolver.Name,
                    "Not asked: this index is metered and automatic work is not allowed to spend it.");
            }

            if (resolver.IsMetered && _yield.Check(now) is { MaySpend: false } paused)
            {
                // Its tokens have stopped finding anything. Not asked, for the same
                // reason and with the same consequence as the setting being off: the
                // release waits on this index rather than being judged without it.
                return NotAsked(resolver.Name, $"Not asked: {paused.Reason}");
            }

            return null;
        }

        /// <summary>A metered index left out of this attempt, and marked as the metered one.</summary>
        private static NzbResolverResult NotAsked(string resolver, string detail) =>
            NzbResolverResult.Failed(resolver, NzbResolutionFailure.NotAsked, detail) with { Metered = true, Asked = false };

        /// <summary>
        /// Tells the yield watch what a token bought, and stops the spending when the
        /// answer is "too little".
        ///
        /// <para>
        /// Only an ask the index actually answered is weighed. One it refused or could
        /// not serve spent nothing and says nothing about whether our asking works -
        /// counting those is how an empty pool once read as bad aim and paused a run
        /// that was converting at 58%.
        /// </para>
        ///
        /// <para>
        /// The pause is written to the setting itself, so it survives a restart and a
        /// person has to switch it back on. That is deliberate: a low yield against an
        /// index that holds most of what it is asked for means something of ours is
        /// broken, and resuming by itself would spend the rest of the pool confirming it.
        /// </para>
        /// </summary>
        private async Task RecordMeteredYieldAsync(string resolver, NzbResolverResult result)
        {
            bool? found = result.Succeeded
                ? true
                : result.Failure is NzbResolutionFailure.NotIndexed or NzbResolutionFailure.OnlyIncomplete
                    ? false
                    : null;

            if (found is not { } bought)
            {
                return;
            }

            var trip = _yield.Record(bought, _time.GetUtcNow().UtcDateTime);
            if (trip is null)
            {
                return;
            }

            _logger.LogWarning(
                "{Resolver} tokens paused: only {Bought} of the last {Spent} found the release they were spent on",
                resolver, trip.Bought, trip.Spent);

            var switchedOff = false;
            try
            {
                var settings = await _configuration.GetApplicationSettingsAsync();
                if (settings.PrepareReleasesMayUseMeteredIndexes)
                {
                    settings.PrepareReleasesMayUseMeteredIndexes = false;
                    await _configuration.SaveApplicationSettingsAsync(settings);
                }

                switchedOff = true;

                // The setting now holds the pause, so the count starts clean for whoever
                // switches it back on. Had the save failed, the rest above still holds.
                _yield.Reset();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex,
                    "Could not switch the metered index off after its yield fell; it rests until {Until:u} instead",
                    trip.RestingUntil);
            }

            try
            {
                var floor = (int)Math.Round(_yield.Policy.Floor * 100);
                await _toasts.PublishNotificationAsync(
                    $"{resolver} tokens paused",
                    $"Only {trip.Bought} of the last {trip.Spent} tokens found the release they were spent on, "
                    + $"against a floor of {floor}% - and a healthy run finds well over half. That usually means "
                    + "something here is asking badly rather than that the books are missing. "
                    + (switchedOff
                        ? "Automatic use of the metered index has been switched off in settings; switch it back on once it has been looked at."
                        : $"It is not being asked again until {trip.RestingUntil:HH:mm} UTC."));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Could not publish the token-yield notification");
            }
        }

        /// <summary>
        /// Chooses from an index's hits.
        ///
        /// Incomplete collections are rejected: missing parts fail at extraction, after the
        /// bandwidth is spent, and the release may complete later — so it is reported as
        /// "held but incomplete" rather than "not indexed", which are different problems
        /// with different remedies.
        ///
        /// Hits whose subject does not carry the whole search string are discarded first;
        /// see <see cref="NzbSearchStringMatch"/>. They are other releases that merely share
        /// a word with it, and the largest of them is no more likely to be this one.
        /// </summary>
        internal static NzbResolverResult SelectBest(
            string resolver,
            string searchString,
            IReadOnlyList<NzbCandidate> candidates,
            Func<string, string> buildNzbUrl)
        {
            if (candidates.Count == 0)
            {
                return NzbResolverResult.Failed(resolver, NzbResolutionFailure.NotIndexed,
                    "No articles match this search string.");
            }

            var matching = NzbSearchStringMatch.Filter(searchString, candidates);
            if (matching.Count == 0)
            {
                return NotThisRelease(resolver, candidates);
            }

            var complete = matching.Where(c => c.Complete != false).ToList();
            if (complete.Count == 0)
            {
                return NzbResolverResult.Failed(resolver, NzbResolutionFailure.OnlyIncomplete,
                    $"Found {matching.Count} match(es), all missing parts. The release may still be propagating.",
                    matching);
            }

            // Largest first: a release split into parts lists the collection alongside its
            // fragments, and the collection is the one worth taking.
            var best = complete.OrderByDescending(c => c.SizeBytes ?? 0).First();
            return NzbResolverResult.Found(resolver, buildNzbUrl(best.Id), matching) with { Chosen = best };
        }

        /// <summary>
        /// Turns away a hit that is a piece of the release rather than the release.
        ///
        /// <para>
        /// An index can hold one file of a post - a recovery volume, the first archive -
        /// as a collection that is complete in its own terms, and nothing in the listing
        /// says the rest never arrived. Taken as the release it downloads, and fails on
        /// missing articles or imports as nothing. Measured 2026-12-06 on the books
        /// Binsearch had made ready: 1 MB held of a post stating 478 MB, 1 MB of 344,
        /// 20 MB of 689, 77 MB of 259, and of the forty most recent only two had ever
        /// produced a book. NZBIndex called the same posts incomplete, and was right.
        /// </para>
        ///
        /// <para>
        /// Half is the line because nothing whole falls near it. A post's archives and
        /// recovery set run from the stated size to about a seventh over it, and across
        /// 4,722 imported downloads 99.6% were at least half the size their post states -
        /// the rest being books whose stored post is not the one that was fetched.
        /// Everything the index returned for the search string is counted, not only the
        /// hit chosen, so a release an index lists in parts is judged as the sum of them.
        /// A size the index does not give judges nothing.
        /// </para>
        /// </summary>
        internal static NzbResolverResult WholeOrPiece(NzbResolverResult result, long? statedSizeBytes)
        {
            if (!result.Succeeded || statedSizeBytes is not > 0 || result.Candidates is not { Count: > 0 } hits)
            {
                return result;
            }

            var taken = hits.Where(hit => hit.Complete != false).ToList();
            if (taken.Count == 0 || taken.Any(hit => hit.SizeBytes is not > 0))
            {
                return result;
            }

            var held = taken.Sum(hit => hit.SizeBytes!.Value);
            if (held >= statedSizeBytes.Value / 2)
            {
                return result;
            }

            return NzbResolverResult.Failed(
                result.Resolver,
                NzbResolutionFailure.OnlyIncomplete,
                $"The index holds {Megabytes(held)} of a post that says it is {Megabytes(statedSizeBytes.Value)}: "
                + "a piece of the release, not the whole of it.",
                hits);
        }

        private static string Megabytes(long bytes) =>
            bytes < 1024 * 1024
                ? "under 1 MB"
                : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024):F0} MB");

        /// <summary>
        /// The index answered, but only with other releases. Reported as not indexed, with
        /// the hits kept so a person can see what was turned away and why.
        /// </summary>
        internal static NzbResolverResult NotThisRelease(string resolver, IReadOnlyList<NzbCandidate> candidates) =>
            NzbResolverResult.Failed(resolver, NzbResolutionFailure.NotIndexed,
                $"{candidates.Count} hit(s) came back, but none carries the whole search string, "
                + "so none is this release.",
                candidates);
    }
}
