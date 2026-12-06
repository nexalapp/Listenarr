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

using Listenarr.Application.Search.Nzb;
using Listenarr.Infrastructure.Search.Nzb;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Infrastructure.Search.Nzb;

/// <summary>
/// An index hit is only the release when it carries the whole search string. The cases
/// are the two grabs that fetched someone else's book: Solaris and SpecOps.
/// </summary>
[Trait("Name", "NzbSearchStringMatchTests")]
[Trait("Category", "NzbResolvers")]
public sealed class NzbSearchStringMatchTests : BaseTests
{
    private const string Solaris = "abook.link - fm8lssqHWLW7Bownef";

    [Theory]
    // The hit NZBKing put first for Solaris, which was an unrelated 847 MB upload.
    [InlineData(Solaris, "abook.link - 07693b35587d45689f [1/59] \"abook.link - 07693b35587d45689f.par2\" yEnc", false)]
    // The hit it put first for SpecOps: the uploader's prefix and nothing else in common.
    [InlineData("abook - LooquipahZuo4apha6unee7ahf", "abook [01/41] - \"z1f3myd36zqf0wrd7c616l.7z.001\" yEnc", false)]
    [InlineData(Solaris, "abook.link - fm8lssqHWLW7Bownef [1/59] \"abook.link - fm8lssqHWLW7Bownef.par2\" yEnc", true)]
    [InlineData("820c9aa85c1b42f5a07b41af820856d8", "820c9aa85c1b42f5a07b41af820856d8 [1/32] \"820c9aa85c1b42f5a07b41af820856d8.par2\" yEnc", true)]
    // Case and punctuation are not part of the identity; the words are.
    [InlineData("PW - JK-EV03-MPRDWN", "[01/30] - \"pw.jk.ev03.mprdwn.part01.rar\" yEnc", true)]
    // A code is a word, not a substring: a longer code containing it is another upload.
    [InlineData("abook.link - fm8lss", "abook.link - fm8lssqHWLW7Bownef [1/59]", false)]
    public void AHitMustCarryEveryWordOfTheSearchString(string searchString, string subject, bool expected)
    {
        Assert.Equal(expected, NzbSearchStringMatch.Matches(searchString, subject));
    }

    [Theory]
    [InlineData(Solaris, "fm8lssqHWLW7Bownef")]
    [InlineData("abook - LooquipahZuo4apha6unee7ahf", "LooquipahZuo4apha6unee7ahf")]
    [InlineData("820c9aa85c1b42f5a07b41af820856d8", "820c9aa85c1b42f5a07b41af820856d8")]
    [InlineData("PW - JK-EV03-MPRDWN", "MPRDWN")]
    public void IndexesAreAskedForTheCodeAlone(string searchString, string expected)
    {
        // Asked for the whole string, NZBKing ranks the newest "abook.link" uploads first
        // and an older release is not on the page at all.
        Assert.Equal(expected, NzbSearchStringMatch.QueryFor(searchString));
    }

    [Fact]
    public void NzbKing_TheRealFeedForSolarisCodeAloneHoldsTheRelease()
    {
        var candidates = NzbKingResolver.ParseFeed(Fixture("nzbking-search-feed-code-only.xml"));

        var hit = Assert.Single(NzbSearchStringMatch.Filter(Solaris, candidates!));
        Assert.Equal("nzb:606398662df75814e94d38fb", hit.Id);
    }

    [Fact]
    public void AnEmptySearchStringMatchesNothing()
    {
        Assert.False(NzbSearchStringMatch.Matches("", "anything"));
        Assert.False(NzbSearchStringMatch.Matches(" - ", "anything"));
        Assert.False(NzbSearchStringMatch.Matches(null, "anything"));
    }

    [Fact]
    public void TheLargestHitIsNotTakenWhenItIsAnotherRelease()
    {
        // NZBIndex and Binsearch pick the largest complete hit; that is only safe among
        // hits that are this release.
        var candidates = new List<NzbCandidate>
        {
            new("other", "abook.link - 07693b35587d45689f [1/59]", SizeBytes: 888_000_000, Complete: true),
            new("this", "abook.link - fm8lssqHWLW7Bownef [1/23]", SizeBytes: 200_000_000, Complete: true)
        };

        var result = NzbResolverChain.SelectBest("Index", Solaris, candidates, id => $"https://example.test/{id}");

        Assert.True(result.Succeeded);
        Assert.Equal("https://example.test/this", result.NzbUrl);
    }

    [Fact]
    public void OnlyOtherReleasesIsNotIndexedAndKeepsWhatWasTurnedAway()
    {
        var candidates = new List<NzbCandidate>
        {
            new("other", "abook.link - 07693b35587d45689f [1/59]", SizeBytes: 888_000_000, Complete: true)
        };

        var result = NzbResolverChain.SelectBest("Index", Solaris, candidates, id => $"https://example.test/{id}");

        Assert.False(result.Succeeded);
        Assert.Equal(NzbResolutionFailure.NotIndexed, result.Failure);
        Assert.Contains("none carries the whole search string", result.Detail);
        Assert.Single(result.Candidates!);
    }

    [Fact]
    public void NzbKing_TheRealFeedForSolarisHoldsNoHitForIt()
    {
        var candidates = NzbKingResolver.ParseFeed(Fixture("nzbking-search-feed-other-releases.xml"));

        Assert.NotNull(candidates);
        Assert.Equal(25, candidates!.Count);
        Assert.StartsWith("nzb:", candidates[0].Id);
        Assert.StartsWith("abook.link - 07693b35587d45689f", candidates[0].Subject);
        Assert.Empty(NzbSearchStringMatch.Filter(Solaris, candidates));
    }

    [Fact]
    public void NzbKing_TheRealFeedForAnExactCodeHoldsTheRelease()
    {
        const string brushfire = "820c9aa85c1b42f5a07b41af820856d8";

        var candidates = NzbKingResolver.ParseFeed(Fixture("nzbking-search-feed-exact-hit.xml"));

        var hit = Assert.Single(NzbSearchStringMatch.Filter(brushfire, candidates!));
        Assert.Equal("nzb:601b5e57fbf3ad1c564deda8", hit.Id);
    }

    [Fact]
    public void NzbKing_AnHtmlPageIsNotAFeedThatHoldsNothing()
    {
        // Without a valid key NZBKing answers the feed path with 200 and a web page.
        Assert.Null(NzbKingResolver.ParseFeed("<!DOCTYPE html>\n<html><head></head><body></body></html>"));
        Assert.Null(NzbKingResolver.ParseFeed(""));
        Assert.Null(NzbKingResolver.ParseFeed(null));
        Assert.Empty(NzbKingResolver.ParseFeed("<rss version=\"2.0\"><channel></channel></rss>")!);
    }

    private static string Fixture(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "Fixtures", "Resolvers")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir!.FullName, "Fixtures", "Resolvers", name));
    }

    [Fact]
    public void ASubjectNeedNotNameTheSiteThePostWasFoundOn()
    {
        // Verbatim subjects from NZBKing for releases this installation had written off.
        // A search string names where the post was found as well as what it is; a Usenet
        // subject carries only the upload. Requiring every word required "abook" and
        // "link" of subjects that never hold them, so every correct hit was discarded
        // after the token had been spent.
        var subjects = new[]
        {
            "zMswqAtzJMwDHhpiScwGt [01/10] \"zMswqAtzJMwDHhpiScwGt.7z.001\" yEnc",
            "oC0BprqRm574E9MEU27wg [01/79] - ",
            "eeeae3904e63418abc [2/70] ",
            "8131ea45f587452492d5a98e82a3648f [1/63] ",
            "h47boNyTlyqrfevGIq - [1/5] - ",
        };

        foreach (var subject in subjects)
        {
            var code = subject.Split(' ')[0];
            Assert.True(
                NzbSearchStringMatch.Matches($"abook.link - {code}", subject),
                $"the release named by {code} should be recognised in its own subject");
        }
    }

    [Fact]
    public void AHyphenatedIdentifierIsStillRequiredInFull()
    {
        // ERB-TN19-TRZQST is one identifier, not a site prefix and a code, and its real
        // subject carries the whole of it. Nothing here may shorten it to its last part.
        const string subject = "ERB-TN19-TRZQST.part02.rar";

        Assert.Equal("ERB-TN19-TRZQST", NzbSearchStringMatch.Identifier("ERB-TN19-TRZQST"));
        Assert.True(NzbSearchStringMatch.Matches("abook.link - ERB-TN19-TRZQST", subject));
        Assert.True(NzbSearchStringMatch.Matches("ERB-TN19-TRZQST", subject));

        // Another book of the same series is not this one.
        Assert.False(NzbSearchStringMatch.Matches("ERB-TN18-TRZQST", subject));
    }

    [Fact]
    public void TheDistinguishingCodeIsStillRequired()
    {
        // The whole point of the rule: the newest "abook.link - ..." upload is not the
        // release we asked for, and accepting it once downloaded someone else's book.
        const string someoneElse = "KJqVgDl6wPTtmdvhYbZG6l [01/42] - ";

        Assert.False(NzbSearchStringMatch.Matches("abook.link - zMswqAtzJMwDHhpiScwGt", someoneElse));
        Assert.False(NzbSearchStringMatch.Matches("zMswqAtzJMwDHhpiScwGt", someoneElse));
    }

    [Fact]
    public void AStringThatIsNothingButASitePrefixIsNotMatchedByAnything()
    {
        // Stripping must never leave an empty wanted set, which would accept every hit.
        Assert.False(NzbSearchStringMatch.Matches("abook.link - ", "anything at all [1/2]"));
        Assert.False(NzbSearchStringMatch.Matches("abook.link", "anything at all [1/2]"));
    }

    [Theory]
    // Every pair below is a real search string from this library with the subject NZBKing
    // actually holds for it. All of them were rejected before.
    [InlineData("abook - Ohchio2cei9TheX2eeGheoveid", "Ohchio2cei9TheX2eeGheoveid.rar\" yEnc")]
    [InlineData("PW - RH-RH10-SNDSLP", "SNDSLP.par2\" [01/14] yEnc")]
    [InlineData("abook.link - zMswqAtzJMwDHhpiScwGt", "zMswqAtzJMwDHhpiScwGt [01/10] yEnc")]
    [InlineData("abook.ws-xygptzsm", "xygptzsm [1/9] yEnc")]
    [InlineData("53cbac3269194b13a4f20.7z", "53cbac3269194b13a4f20 [1/7] \"53cbac3269194b13a4f20.7z.001\" yEnc")]
    [InlineData("ERB-TN19-TRZQST", "ERB-TN19-TRZQST.part02.rar")]
    [InlineData("PW - JD-PRPRL17-CLTHRT", "PW  - \"JD-PRPRL17-CLTHRT.par2\" [01/16] yEnc")]
    [InlineData("nC8lh7KmbdHYqH2wclI7d", "nC8lh7KmbdHYqH2wclI7d [01/13] yEnc")]
    public void AReleaseIsRecognisedInTheSubjectItsPosterActuallyWrote(string searchString, string subject)
    {
        Assert.True(NzbSearchStringMatch.Matches(searchString, subject),
            $"'{searchString}' should be recognised in '{subject}'");
    }

    [Fact]
    public void APosterMayPostOnlyTheLastSegmentOfAHyphenatedCode()
    {
        // RH-RH10-SNDSLP was posted as "SNDSLP.par2", and ERB-TN19-TRZQST whole. One rule
        // has to accept both, so a code is matched on its distinguishing segment.
        Assert.True(NzbSearchStringMatch.Matches("PW - RH-RH10-SNDSLP", "SNDSLP.par2\" [01/14] yEnc"));
        Assert.True(NzbSearchStringMatch.Matches("ERB-TN19-TRZQST", "ERB-TN19-TRZQST.part02.rar"));

        // But a different book in the same scheme is still not this one.
        Assert.False(NzbSearchStringMatch.Matches("PW - RH-RH10-SNDSLP", "SNDSLQ.par2\" [01/14] yEnc"));
    }

    [Fact]
    public void WordsOfATitleAreAllStillRequired()
    {
        // The weaker rule is for codes only. A search string with spaces in it is a name,
        // and matching on its longest word alone would accept any release sharing it.
        Assert.False(NzbSearchStringMatch.Matches(
            "Jack Campbell - Invasion", "Some Other Book - Invasion [01/20] yEnc"));
        Assert.True(NzbSearchStringMatch.Matches(
            "Jack Campbell - Invasion", "Jack Campbell - Invasion [01/20] yEnc"));
    }

    [Fact]
    public void ASourceMarkerIsStrippedButATitlesOwnWordsAreNot()
    {
        Assert.Equal("Ohchio2cei9TheX2eeGheoveid", NzbSearchStringMatch.Identifier("abook - Ohchio2cei9TheX2eeGheoveid"));
        Assert.Equal("RH-RH10-SNDSLP", NzbSearchStringMatch.Identifier("PW - RH-RH10-SNDSLP"));

        // Not a source marker: the first words of a name must survive.
        Assert.Equal(
            "Harry Potter 01 - Philosopher's Stone",
            NzbSearchStringMatch.Identifier("Harry Potter 01 - Philosopher's Stone"));
    }

    [Fact]
    public void AnOutlineShowsWhichPartsOfTheCodeASubjectCarries_WithoutRepeatingThem()
    {
        // What a person needs when several hits pass for one post, and nothing else: the
        // search string is what fetches the release, so it is never shown.
        Assert.Equal(
            "‹2›-‹3›.aaaa99.aaa [99/99] aAaa",
            NzbSearchStringMatch.Outline("PW - JD-MF02-LTHLBB", "MF02-LTHLBB.part01.rar [01/14] yEnc"));

        // A sibling in the same scheme carries the shared parts and not this book's own.
        Assert.Equal(
            "‹1›-AA99-AAAAAA.aaa9",
            NzbSearchStringMatch.Outline("JD-MF02-LTHLBB", "jd-MF03-SWMPSN.par2"));

        Assert.Equal(string.Empty, NzbSearchStringMatch.Outline("code", null));
        Assert.Equal("AA-AA99-AAAAAA", NzbSearchStringMatch.Shape("JD-MF02-LTHLBB"));
        Assert.Equal(10, NzbSearchStringMatch.Outline("code", new string('x', 400), limit: 10).Length);
    }

    // A series posted under one code and a number, in the layout measured on the index:
    // every subject is the code, an underscore, a book number and ".7z". Invented code.
    private const string SeriesCode = "kQzRt7mnBxcvdLp4HG2w";

    private static string SeriesSubject(int book) => $"\"{SeriesCode}_{book:00}.7z\" yEnc";

    [Fact]
    public void AnotherBookOfTheSameUpload_IsNotThisOne()
    {
        var bookTwo = $"abook.link - {SeriesCode}_02";

        Assert.True(NzbSearchStringMatch.Matches(bookTwo, SeriesSubject(2)));

        // Every one of these carries the code, which is the distinguishing segment and all
        // the old rule asked for. Twelve posts each took the largest of thirteen.
        Assert.False(NzbSearchStringMatch.Matches(bookTwo, SeriesSubject(3)));
        Assert.False(NzbSearchStringMatch.Matches(bookTwo, SeriesSubject(12)));

        // Book three's second file is not book two for having a "02" in its part counter.
        Assert.False(NzbSearchStringMatch.Matches(bookTwo, $"\"{SeriesCode}_03.7z\" yEnc [02/13]"));
        Assert.True(NzbSearchStringMatch.Matches(bookTwo, $"[03/13] \"{SeriesCode}_02.7z\" yEnc"));
    }

    [Fact]
    public void EachPostOfASeries_KeepsOnlyItsOwnHit()
    {
        var hits = Enumerable.Range(1, 13)
            .Select(book => new NzbCandidate($"id{book}", SeriesSubject(book), SizeBytes: 200_000_000 + book))
            .ToList();

        for (var book = 1; book <= 13; book++)
        {
            var kept = NzbSearchStringMatch.Filter($"{SeriesCode}_{book:00}", hits);
            Assert.Equal($"id{book}", Assert.Single(kept).Id);
        }
    }

    [Fact]
    public void AHitThatWritesTheCodeOutWhole_IsPreferredToOneCarryingPartOfIt()
    {
        var hits = new List<NzbCandidate>
        {
            new("part", "TRZQST.nfo [1/1] yEnc"),
            new("whole", "ERB-TN19-TRZQST.part02.rar [02/40] yEnc")
        };

        Assert.Equal("whole", Assert.Single(NzbSearchStringMatch.Filter("ERB-TN19-TRZQST", hits)).Id);

        // With no hit written out whole, the one carrying the distinguishing segment is
        // still accepted: that is how RH-RH10-SNDSLP was posted.
        Assert.Equal("part", Assert.Single(NzbSearchStringMatch.Filter("ERB-TN19-TRZQST", [hits[0]])).Id);
    }

    [Fact]
    public void ACodeThatIsAllThereIs_HasNoSiblings()
    {
        // One segment has no layout to compare, so nothing is turned away on shape.
        Assert.True(NzbSearchStringMatch.Matches("abook.link - fm8lssqHWLW7Bownef", "fm8lssqHWLW7Bownef [01/10] yEnc"));
        Assert.False(NzbSearchStringMatch.Matches("abook.link - fm8lssqHWLW7Bownef", "fm8lssqHWLW7Bownex [01/10] yEnc"));
    }
}
