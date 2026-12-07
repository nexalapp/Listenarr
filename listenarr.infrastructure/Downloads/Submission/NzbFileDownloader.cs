/*
 * Listenarr - Audiobook Management System
 * Copyright (C) 2024-2026 Listenarr Contributors
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU Affero General Public License as published
 * by the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 */

using Listenarr.Application.Search.Guards;
using Listenarr.Application.Search.Usenet;
using Microsoft.AspNetCore.WebUtilities;

namespace Listenarr.Infrastructure.Downloads.Submission;

public sealed class NzbFileDownloader(
    IHttpClientFactory httpClientFactory,
    IIndexerRepository indexerRepository,
    NzbKingOutage nzbKing,
    IConfigurationService configuration,
    TimeProvider time,
    UsenetIndexNzbSource ownIndex) : INzbFileDownloader
{
    public async Task<byte[]> DownloadAsync(
        string url,
        int? indexerId,
        CancellationToken cancellationToken = default)
    {
        // A release the own index answered with has no NZB anywhere to fetch: it is
        // written now, from the provider's listing. Every send comes through here, so
        // this is the one place that needs to know the difference.
        if (UsenetIndexLocator.TryParse(url, out var indexed))
        {
            try
            {
                return await ownIndex.WriteAsync(indexed, cancellationToken);
            }
            catch (NewsServerException ex)
            {
                throw new DownloadClientSubmissionException(ex.Message);
            }
        }

        var resolvedUrl = url;
        if (indexerId is int id)
        {
            var indexer = await indexerRepository.GetByIdAsync(id, cancellationToken);
            if (indexer != null &&
                !string.IsNullOrWhiteSpace(indexer.ApiKey) &&
                !url.Contains("apikey=", StringComparison.OrdinalIgnoreCase))
            {
                resolvedUrl = QueryHelpers.AddQueryString(url, "apikey", indexer.ApiKey);
            }
        }

        if (!OutboundRequestSecurity.TryValidateExternalHttpUrl(
                resolvedUrl,
                out var reason,
                allowPrivateTargets: true))
        {
            throw new DownloadClientSubmissionException($"The NZB URL was rejected: {reason}");
        }

        // A release NZBKing resolved keeps its NZB there, and fetching it is a request
        // to NZBKing whatever it is called here. Every send comes through this method,
        // so this is the one place "do not use that index" can be made true: with the
        // site offline since 2026-11-30, 3,459 resolved releases went on being fetched
        // from it, one failed send after another, with the setting switched off.
        var onNzbKing = NzbKingOutage.Hosts(resolvedUrl);
        if (onNzbKing)
        {
            await RefuseIfNzbKingMayNotBeAskedAsync();
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, resolvedUrl);
        request.Headers.UserAgent.ParseAdd("Listenarr/1.0");

        HttpResponseMessage response;
        try
        {
            response = await httpClientFactory.CreateClient("DownloadClient")
                .SendAsync(request, cancellationToken);
        }
        catch (Exception ex) when (onNzbKing && ex is not OperationCanceledException)
        {
            nzbKing.RecordFailure(time.GetUtcNow().UtcDateTime, "no response");
            throw;
        }

        using var held = response;
        if (!response.IsSuccessStatusCode)
        {
            if (onNzbKing)
            {
                nzbKing.RecordFailure(time.GetUtcNow().UtcDateTime, $"HTTP {(int)response.StatusCode}");
            }

            throw new DownloadClientSubmissionException(
                $"NZB metadata download failed with HTTP {(int)response.StatusCode}.");
        }

        if (onNzbKing)
        {
            nzbKing.RecordAnswer();
        }

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (bytes.Length == 0)
        {
            throw new DownloadClientSubmissionException("The NZB metadata was empty.");
        }

        return bytes;
    }

    private async Task RefuseIfNzbKingMayNotBeAskedAsync()
    {
        var settings = await configuration.GetApplicationSettingsAsync();
        if (settings?.NzbKingEnabled == false)
        {
            throw new DownloadClientSubmissionException(
                "This release's NZB is on NZBKing, and NZBKing is switched off in settings, so it was not fetched.");
        }

        if (settings?.PrepareReleasesMayUseMeteredIndexes != true)
        {
            throw new DownloadClientSubmissionException(
                "This release's NZB is on NZBKing, and the metered index is switched off, so it was not "
                + "fetched. Allow the metered index in settings to send it.");
        }

        var verdict = nzbKing.Check(time.GetUtcNow().UtcDateTime);
        if (!verdict.MayAsk)
        {
            throw new DownloadClientSubmissionException(
                $"This release's NZB is on NZBKing. {verdict.Reason}");
        }
    }
}
