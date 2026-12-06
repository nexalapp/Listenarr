/*
 * Listenarr - Audiobook Management System
 * Copyright (C) 2024-2026 Listenarr Contributors
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU Affero General Public License as published
 * by the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 */


namespace Listenarr.Application.Downloads.Submission;

public enum DownloadSourceLocatorKind
{
    TorrentBytes,
    Magnet,
    TorrentUrl,
    NzbUrl,
    DirectUrl,
    ReleaseId
}

public sealed record DownloadSourceLocator(
    DownloadSourceLocatorKind Kind,
    string Value,
    string? FileName = null,
    long ExpectedSize = 0,
    DirectDownloadArtifactPackaging Packaging = DirectDownloadArtifactPackaging.File);

public sealed record DownloadSourceDescriptor(
    int? IndexerId,
    string? IndexerImplementation,
    DownloadProtocol Protocol,
    IReadOnlyList<DownloadSourceLocator> Locators,
    string? FileName = null)
{
    /// <summary>
    /// The password the release's archives need, where it is known before the send.
    /// A release prepared ahead of time arrives here with its NZB already located, so
    /// nothing goes back to the forum post that gave the password; it has to travel
    /// with the locator or it does not travel.
    /// </summary>
    public string? ArchivePassword { get; init; }

    // A record prints every member it has, and this one is a secret.
    private bool PrintMembers(System.Text.StringBuilder builder)
    {
        builder.Append(System.Globalization.CultureInfo.InvariantCulture,
            $"IndexerId = {IndexerId}, IndexerImplementation = {IndexerImplementation}, Protocol = {Protocol}, "
            + $"Locators = {Locators.Count}, FileName = {FileName}, "
            + $"ArchivePassword = {(ArchivePassword is { Length: > 0 } ? "(set)" : "(none)")}");
        return true;
    }
}

public sealed record TrustedDownloadCandidate(
    string Id,
    string Title,
    string Artist,
    string Album,
    string Source,
    string? Quality,
    string? Language,
    long Size,
    int? Seeders,
    DownloadSourceDescriptor SourceDescriptor,
    /// <summary>
    /// How many times the indexer says this release has been fetched. Recorded rather
    /// than acted on: it counts NZB downloads, not successful ones, so it cannot be
    /// trusted as a health signal until this library's own outcomes say whether it
    /// predicts anything.
    /// </summary>
    int? Grabs = null);

public abstract record PreparedDownloadSubmission(
    DownloadProtocol Protocol,
    string Title,
    string Artist,
    string Album,
    string Source,
    string? Quality,
    string? Language,
    long Size,
    string OriginalLocator);

public sealed record PreparedTorrentSubmission(
    string Title,
    string Artist,
    string Album,
    string Source,
    string? Quality,
    string? Language,
    long Size,
    string OriginalLocator,
    string InfoHash,
    byte[]? TorrentBytes,
    string? MagnetUri,
    string? FileName,
    IReadOnlyList<string> TrackerUrls)
    : PreparedDownloadSubmission(
        DownloadProtocol.Torrent,
        Title,
        Artist,
        Album,
        Source,
        Quality,
        Language,
        Size,
        OriginalLocator);

public sealed record PreparedUsenetSubmission(
    string Title,
    string Artist,
    string Album,
    string Source,
    string? Quality,
    string? Language,
    long Size,
    string OriginalLocator,
    byte[] NzbBytes,
    string FileName,
    /// <summary>
    /// Archive password, when the release is protected. Absent for most releases; a
    /// forum post that supplies one is describing an archive that cannot be unpacked
    /// without it, so losing it here surfaces much later as an unexplained extraction
    /// failure.
    /// </summary>
    string? Password = null)
    : PreparedDownloadSubmission(
        DownloadProtocol.Usenet,
        Title,
        Artist,
        Album,
        Source,
        Quality,
        Language,
        Size,
        OriginalLocator);

public sealed record PreparedDirectDownloadSubmission(
    string Title,
    string Artist,
    string Album,
    string Source,
    string? Quality,
    string? Language,
    long Size,
    string OriginalLocator,
    IReadOnlyList<PreparedDirectDownloadArtifact> Artifacts,
    string SourcePolicyKey)
    : PreparedDownloadSubmission(
        DownloadProtocol.DirectDownload,
        Title,
        Artist,
        Album,
        Source,
        Quality,
        Language,
        Size,
        OriginalLocator);

public sealed record PreparedDirectDownloadArtifact(
    Uri DownloadUri,
    string FileName,
    long ExpectedSize,
    DirectDownloadArtifactPackaging Packaging);

public sealed record PersistedDirectDownloadArtifact(
    string Url,
    string FileName,
    long ExpectedSize,
    DirectDownloadArtifactPackaging Packaging);

public sealed record PersistedDirectDownloadArtifactPlan(
    int Version,
    IReadOnlyList<PersistedDirectDownloadArtifact> Artifacts)
{
    public const int CurrentVersion = 1;
}

public sealed record DownloadClientSubmissionResult(
    string ExternalId,
    string? ContentId = null,
    bool WasDuplicate = false);

public sealed class DownloadReferenceException : Exception
{
    public DownloadReferenceException(string message, bool expired = false, Exception? innerException = null)
        : base(message, innerException)
    {
        IsExpired = expired;
    }

    public bool IsExpired { get; }
}
