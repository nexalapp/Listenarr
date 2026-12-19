using System.Net;
using System.Text;
using System.Text.Json;
using Listenarr.Infrastructure.Notifications.MediaServers;
using Listenarr.Tests.Common;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Infrastructure.Notifications.MediaServers
{
    /// <summary>
    /// What Listenarr asks Plex after a book's files change, against a fake Plex that
    /// mounts the library at /data/audiobooks while Listenarr sees /audiobooks — the
    /// layout on the NAS.
    /// </summary>
    [Trait("Name", "PlexBookRefresherTests")]
    [Trait("Category", "MediaServer")]
    public sealed class PlexBookRefresherTests : BaseTests
    {
        private const string Server = "http://plex:32400";
        private const string Token = "token";

        [Fact]
        public async Task RefreshAsync_ATagWriteInPlace_ReReadsTheAlbumWithoutWaiting()
        {
            var plex = new FakePlex();
            plex.Tracks.Add(new("/data/audiobooks/Tui T. Sutherland/[Wings of Fire 2] The Lost Heir (2016)/Lost Heir.m4b", "246848"));
            var refresher = Build(plex);

            var outcome = await refresher.RefreshAsync(
                Server,
                Token,
                ["/audiobooks/Tui T. Sutherland/[Wings of Fire 2] The Lost Heir (2016)/Lost Heir.m4b"],
                [],
                CancellationToken.None);

            Assert.True(outcome.FilesSeen);
            Assert.Equal(1, outcome.AlbumsRefreshed);
            Assert.Contains("PUT /library/metadata/246848/refresh", plex.Calls);
            // The author folder, translated to Plex's mount, is what gets scanned.
            Assert.Contains(
                "GET /library/sections/6/refresh?path=/data/audiobooks/Tui T. Sutherland",
                plex.Calls);
            Assert.False(outcome.SectionScanned);
        }

        [Fact]
        public async Task RefreshAsync_AConversion_WaitsForTheNewFileBeforeRefreshing()
        {
            // Plex still holds the MP3s; the M4B appears only once the scan has run.
            var plex = new FakePlex();
            plex.Tracks.Add(new("/data/audiobooks/Andy Weir/Project Hail Mary (2021)/01.mp3", "100"));
            plex.OnScan = () =>
            {
                plex.Tracks.Clear();
                plex.Tracks.Add(new("/data/audiobooks/Andy Weir/Project Hail Mary (2021)/Project Hail Mary.m4b", "200"));
            };
            var refresher = Build(plex);

            var outcome = await refresher.RefreshAsync(
                Server,
                Token,
                ["/audiobooks/Andy Weir/Project Hail Mary (2021)/Project Hail Mary.m4b"],
                [],
                CancellationToken.None);

            Assert.True(outcome.FilesSeen);
            Assert.Contains("PUT /library/metadata/200/refresh", plex.Calls);
            Assert.DoesNotContain("PUT /library/metadata/100/refresh", plex.Calls);
        }

        [Fact]
        public async Task RefreshAsync_ARenameIntoAFolderPlexHasNeverSeen_ScansBothParentsThroughTheSectionLocation()
        {
            // Nothing of the book is in Plex at its new path, so no roots can be learned
            // from it: the section location's last directory is matched instead.
            var plex = new FakePlex();
            plex.OnScan = () => plex.Tracks.Add(
                new("/data/audiobooks/Ann Leckie/[Imperial Radch 1] Ancillary Justice (2013)/Ancillary Justice.m4b", "300"));
            var refresher = Build(plex);

            var outcome = await refresher.RefreshAsync(
                Server,
                Token,
                ["/audiobooks/Ann Leckie/[Imperial Radch 1] Ancillary Justice (2013)/Ancillary Justice.m4b"],
                ["/audiobooks/Leckie, Ann/Ancillary Justice"],
                CancellationToken.None);

            Assert.Contains("GET /library/sections/6/refresh?path=/data/audiobooks/Ann Leckie", plex.Calls);
            Assert.Contains("GET /library/sections/6/refresh?path=/data/audiobooks/Leckie, Ann", plex.Calls);
            Assert.Contains("PUT /library/metadata/300/refresh", plex.Calls);
            Assert.True(outcome.FilesSeen);
        }

        [Fact]
        public async Task RefreshAsync_AnotherBookWhoseFolderEndsTheSame_IsNotRefreshed()
        {
            // file= matches any part of the path, so a longer folder name that ends with
            // this book's tail must not be taken for it.
            var plex = new FakePlex();
            plex.Tracks.Add(new("/data/audiobooks/Other/Andy Weir/Artemis (2017)/Artemis.m4b", "400"));
            plex.Tracks.Add(new("/data/audiobooks/Andy Weir/Artemis (2017) Dramatized/x/Artemis.m4b", "401"));
            plex.Tracks.Add(new("/data/audiobooks/Andy Weir/Artemis (2017)/Artemis.m4b", "402"));
            var refresher = Build(plex);

            await refresher.RefreshAsync(
                Server,
                Token,
                ["/audiobooks/Andy Weir/Artemis (2017)/Artemis.m4b"],
                [],
                CancellationToken.None);

            Assert.Contains("PUT /library/metadata/402/refresh", plex.Calls);
            Assert.DoesNotContain("PUT /library/metadata/401/refresh", plex.Calls);
        }

        private static PlexBookRefresher Build(FakePlex plex) =>
            new(new PlexClient(new HttpClient(plex)), TimeProvider.System, NullLogger<PlexBookRefresher>.Instance)
            {
                PollEvery = TimeSpan.FromMilliseconds(10)
            };

        private sealed record Track(string File, string Album);

        private sealed class FakePlex : HttpMessageHandler
        {
            public List<Track> Tracks { get; } = new();

            public List<string> Calls { get; } = new();

            public Action? OnScan { get; set; }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Assert.Equal(Token, request.Headers.GetValues("X-Plex-Token").Single());
                var path = Uri.UnescapeDataString(request.RequestUri!.PathAndQuery);
                Calls.Add($"{request.Method} {path}");

                if (path == "/library/sections")
                {
                    return Json(new
                    {
                        MediaContainer = new
                        {
                            Directory = new object[]
                            {
                                new { key = "1", type = "movie", title = "Movies", Location = new[] { new { path = "/data/movies" } } },
                                new { key = "6", type = "artist", title = "Audiobooks", Location = new[] { new { path = "/data/audiobooks" } } },
                            }
                        }
                    });
                }

                if (path.StartsWith("/library/sections/6/all?type=10&file=", StringComparison.Ordinal))
                {
                    var fragment = path["/library/sections/6/all?type=10&file=".Length..];
                    var metadata = Tracks
                        .Where(t => t.File.Contains(fragment, StringComparison.Ordinal))
                        .Select(t => new
                        {
                            parentRatingKey = t.Album,
                            Media = new[] { new { Part = new[] { new { file = t.File } } } }
                        });
                    return Json(new { MediaContainer = new { Metadata = metadata } });
                }

                if (path.StartsWith("/library/sections/6/refresh", StringComparison.Ordinal))
                {
                    OnScan?.Invoke();
                    OnScan = null;
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            }

            private static Task<HttpResponseMessage> Json(object body) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
                });
        }
    }

    [Trait("Name", "PlexPathsTests")]
    [Trait("Category", "MediaServer")]
    public sealed class PlexPathsTests : BaseTests
    {
        [Fact]
        public void LearnRoots_TwoMountsOfOneLibrary_YieldTheirDifferingRoots()
        {
            var roots = PlexPaths.LearnRoots(
                "/audiobooks/Ann Leckie/Ancillary Justice",
                "/data/audiobooks/Ann Leckie/Ancillary Justice");

            Assert.Equal(("/", "/data"), roots);
            Assert.Equal(
                "/data/audiobooks/Ann Leckie/Provenance",
                PlexPaths.ToServerPath("/audiobooks/Ann Leckie/Provenance", [roots!.Value], []));
        }

        [Fact]
        public void LearnRoots_FoldersSharingOnlyTheBookName_AreNotTrusted()
        {
            Assert.Null(PlexPaths.LearnRoots("/audiobooks/A/Book", "/data/audiobooks/B/Book"));
        }

        [Fact]
        public void ToServerPath_SameMountOnBothSides_IsUnchanged()
        {
            Assert.Equal(
                "/mnt/user/audiobooks/A/B",
                PlexPaths.ToServerPath("/mnt/user/audiobooks/A/B", [], ["/mnt/user/audiobooks"]));
        }

        [Fact]
        public void ToServerPath_NoLocationInCommon_IsUnknown()
        {
            Assert.Null(PlexPaths.ToServerPath("/books/A/B", [], ["/data/audiobooks"]));
        }

        [Fact]
        public void IsInFolder_RequiresTheWholeSegment()
        {
            Assert.True(PlexPaths.IsInFolder("/data/audiobooks/A/B/x.m4b", "A/B"));
            Assert.False(PlexPaths.IsInFolder("/data/audiobooks/A/XB/x.m4b", "A/B"));
            Assert.False(PlexPaths.IsInFolder("/data/audiobooks/A/B/sub/x.m4b", "A/B"));
        }
    }
}
