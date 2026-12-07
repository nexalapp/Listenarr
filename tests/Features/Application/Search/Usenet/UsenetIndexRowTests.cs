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
using Listenarr.Application.Search.Usenet;
using Listenarr.Tests.Common;
using Listenarr.Tests.Features.Infrastructure.Search.Usenet;

namespace Listenarr.Tests.Features.Application.Search.Usenet
{
    /// <summary>
    /// The own index as a row of the indexer list: what its settings hold, what a form
    /// may and may not change in them, and what a search by title asks for.
    /// </summary>
    [Trait("Name", "UsenetIndexRowTests")]
    [Trait("Category", "UsenetIndex")]
    public sealed class UsenetIndexRowTests : BaseTests
    {
        private static readonly MarkingProtector Secrets = new();

        private static NewsServerSettings AServer(bool reading = false) =>
            new("news.example.test", 563, true, "reader", "protected:hunter2", "alt.binaries.mp3.abooks", reading);

        private static Indexer Stored(bool reading = false)
        {
            var row = UsenetIndexRow.New();
            UsenetIndexRow.Write(row, AServer(reading));
            return row;
        }

        private static Indexer Sent(string settings) =>
            new() { Implementation = UsenetIndexRow.Implementation, AdditionalSettings = settings };

        [Fact]
        public void TheRowHoldsEverythingTheReaderNeeds_AndShowsItsAddressAsTheOthersDo()
        {
            var row = Stored(reading: true);

            Assert.Equal(AServer(reading: true), UsenetIndexRow.Read(row));
            Assert.Equal("nntps://news.example.test:563", row.Url);
            Assert.Equal(("Usenet", "UsenetIndex", "Own index"), (row.Type, row.Implementation, row.Name));
        }

        [Fact]
        public void ANewRowIsSearchedWhenAPersonSearches_AndNotByTheApplicationUnasked()
        {
            var row = UsenetIndexRow.New();

            Assert.True(row.IsEnabled);
            Assert.True(row.EnableInteractiveSearch);
            Assert.False(row.EnableAutomaticSearch);
            Assert.False(row.EnableRss);
        }

        [Fact]
        public void WritingTheSettingsLeavesWhateverElseTheRowHoldsAlone()
        {
            var row = Sent("""{"kept":"as it was"}""");

            UsenetIndexRow.Write(row, AServer());

            Assert.Contains("\"kept\":\"as it was\"", row.AdditionalSettings);
        }

        [Fact]
        public void ThePasswordIsShownToNobody_NotEvenInItsProtectedForm_AndTheRowItselfIsLeftAlone()
        {
            var row = Stored();
            row.Id = 4;

            var shown = UsenetIndexRow.Shown(row);

            Assert.DoesNotContain("hunter2", shown.AdditionalSettings);
            Assert.Equal("REDACTED", UsenetIndexRow.Read(shown).ProtectedPassword);
            Assert.Equal((4, "news.example.test"), (shown.Id, UsenetIndexRow.Read(shown).Host));
            Assert.Equal("protected:hunter2", UsenetIndexRow.Read(row).ProtectedPassword);

            // Sent back as it was shown, the placeholder keeps the password held.
            UsenetIndexRow.Seal(shown, row.AdditionalSettings, Secrets.Protect, Secrets.Unprotect);
            Assert.Equal("protected:hunter2", UsenetIndexRow.Read(shown).ProtectedPassword);
        }

        [Fact]
        public void AnotherIndexersSettingsAreNotTouched()
        {
            var other = new Indexer { Implementation = "Newznab", AdditionalSettings = """{"news_password":"theirs to name"}""" };

            Assert.Same(other, UsenetIndexRow.Shown(other));
        }

        [Fact]
        public void APasswordTypedIntoTheFormIsProtectedBeforeItIsKept()
        {
            var row = Sent("""{"news_host":"news.example.test","news_port":"563","news_tls":"true","news_username":"reader","news_password":"hunter2"}""");

            UsenetIndexRow.Seal(row, null, Secrets.Protect, Secrets.Unprotect);

            var kept = UsenetIndexRow.Read(row);
            Assert.Equal("protected:hunter2", kept.ProtectedPassword);
            Assert.Equal((563, true), (kept.Port, kept.UseTls)); // sent as text, as a form sends them
            Assert.DoesNotContain("\"hunter2\"", row.AdditionalSettings);
        }

        [Theory]
        [InlineData("")]
        [InlineData("REDACTED")]
        public void APasswordFieldLeftAloneKeepsThePasswordAlreadyHeld(string sent)
        {
            var row = Sent($$"""{"news_host":"other.example.test","news_username":"reader","news_password":"{{sent}}"}""");

            UsenetIndexRow.Seal(row, Stored().AdditionalSettings, Secrets.Protect, Secrets.Unprotect);

            var kept = UsenetIndexRow.Read(row);
            Assert.Equal("protected:hunter2", kept.ProtectedPassword);
            Assert.Equal("other.example.test", kept.Host);
        }

        [Fact]
        public void APasswordAlreadyProtectedIsNotProtectedTwice()
        {
            var row = Stored();

            UsenetIndexRow.Seal(row, row.AdditionalSettings, Secrets.Protect, Secrets.Unprotect);

            Assert.Equal("protected:hunter2", UsenetIndexRow.Read(row).ProtectedPassword);
        }

        [Theory]
        [InlineData(true, false, false)] // a page loaded while it was reading does not switch it back on
        [InlineData(false, true, true)] // and saving a rename does not switch it off
        public void WhetherTheGroupIsReadIsNeverTakenFromTheForm(bool formSays, bool rowSays, bool kept)
        {
            var row = Sent($$"""{"news_host":"news.example.test","news_reading":{{(formSays ? "true" : "false")}}}""");

            UsenetIndexRow.Seal(row, Stored(reading: rowSays).AdditionalSettings, Secrets.Protect, Secrets.Unprotect);

            Assert.Equal(kept, UsenetIndexRow.Read(row).Indexing);
        }

        [Fact]
        public void ANewRowIsNeverReadingHoweverItArrives()
        {
            var row = Sent("""{"news_host":"news.example.test","news_reading":true}""");

            UsenetIndexRow.Seal(row, null, Secrets.Protect, Secrets.Unprotect);

            Assert.False(UsenetIndexRow.Read(row).Indexing);
        }

        [Fact]
        public void TheGroupStaysWhatItWasUnlessTheFormNamesAnother()
        {
            var stored = UsenetIndexRow.New();
            UsenetIndexRow.Write(stored, AServer() with { Group = "alt.binaries.audiobooks" });

            var silent = Sent("""{"news_host":"news.example.test"}""");
            UsenetIndexRow.Seal(silent, stored.AdditionalSettings, Secrets.Protect, Secrets.Unprotect);
            Assert.Equal("alt.binaries.audiobooks", UsenetIndexRow.Read(silent).Group);

            var named = Sent("""{"news_host":"news.example.test","news_group":"alt.binaries.mp3.abooks"}""");
            UsenetIndexRow.Seal(named, stored.AdditionalSettings, Secrets.Protect, Secrets.Unprotect);
            Assert.Equal("alt.binaries.mp3.abooks", UsenetIndexRow.Read(named).Group);
        }

        [Theory]
        [InlineData("", 563, "alt.binaries.mp3.abooks", "Enter")]
        [InlineData("https://news.example.test", 563, "alt.binaries.mp3.abooks", "not a server name")]
        [InlineData("news.example.test", 0, "alt.binaries.mp3.abooks", "port")]
        [InlineData("news.example.test", 563, "not a group", "newsgroup")]
        public void WhatIsNotANewsServerIsRefusedWithAReason(string host, int port, string group, string says)
        {
            var problem = UsenetIndexRow.Problem(AServer() with { Host = host, Port = port, Group = group });

            Assert.Contains(says, problem);
        }

        [Fact]
        public void SettingsThatCannotBeReadAreNoServer_SoNothingIsContactedOnADamagedRow()
        {
            Assert.Equal(NewsServerSettings.Empty, UsenetIndexRow.Read("{ not json"));
            Assert.Equal(NewsServerSettings.Empty, UsenetIndexRow.Read("[]"));
            Assert.Null(UsenetIndexRow.Problem(AServer()));
        }

        [Theory]
        [InlineData("Dune", "Frank Herbert", "dune herbert")] // one word is in too many subjects to ask for alone
        [InlineData("The Left Hand of Darkness", "Ursula K. Le Guin", "left hand darkness")]
        [InlineData("Ender's Game", "Orson Scott Card", "ender game")]
        public void ATitleIsAskedForByItsOwnWords(string title, string author, string words)
        {
            Assert.Equal(words, string.Join(' ', UsenetTitleQuery.Words($"{author} {title}", title, author)));
        }

        [Fact]
        public void WithNoTitleToGoOn_TheWholeQueryIsTheWords()
        {
            Assert.Equal(["frank", "herbert", "dune"], UsenetTitleQuery.Words("Frank Herbert - Dune"));
            Assert.Empty(UsenetTitleQuery.Words("  "));
        }

        [Theory]
        [InlineData("Orson Scott Card - Enders Game - 01.mp3", "ender game", true)] // no apostrophe, as posters write it
        [InlineData("Stephen.King.-.It.(Unabridged).m4b", "it king", true)]
        [InlineData("Within the Kingdom - 01.mp3", "it king", false)] // "it" is not in "Within"
        [InlineData("Frank Herbert - Children of Dune.m4b", "dune messiah", false)]
        public void ASubjectCarriesATitleWhenEveryWordIsInIt(string subject, string words, bool carries)
        {
            Assert.Equal(carries, UsenetTitleQuery.Carries(subject, UsenetTitleQuery.Split(words)));
        }

        [Theory]
        [InlineData("Frank Herbert - Dune", "[01/12] - \"Frank Herbert - Dune - 01.mp3\" yEnc", "[02/12] - \"Frank Herbert - Dune - 02.mp3\" yEnc")]
        [InlineData("Joseph Heller - Catch-22", "Joseph Heller - Catch-22 [01/20] - \"01.mp3\" yEnc", "Joseph Heller - Catch-22 [02/20] - \"02.mp3\" yEnc")]
        [InlineData("Ted Chiang - Exhalation", "\"Ted Chiang - Exhalation.part01.rar\" yEnc", "\"Ted Chiang - Exhalation.part02.rar\" yEnc")]
        public void AReleaseIsNamedByWhatItsFilesSubjectsShare(string name, string first, string second)
        {
            Assert.Equal(name, UsenetReleaseName.Of([first, second]));
        }

        [Fact]
        public void AReleaseOfOneFileIsNamedByThatFile()
        {
            Assert.Equal("Ted Chiang - Exhalation", UsenetReleaseName.Of(["[1/1] - \"Ted Chiang - Exhalation.m4b\" yEnc"]));
            Assert.Equal(string.Empty, UsenetReleaseName.Of([]));
        }

        [Fact]
        public void AnAddressForAReleaseFoundByTitleSaysWhichOfThePostersPostsItIs()
        {
            var locator = new UsenetIndexLocator("alt.binaries.mp3.abooks", "dune herbert", "poster@example.test", 10_025);

            Assert.True(UsenetIndexLocator.TryParse(locator.ToUrl(), out var read));
            Assert.Equal(locator, read);

            // One found by a search string carries no article, and reads back without one.
            var byString = new UsenetIndexLocator("alt.binaries.mp3.abooks", "kQzRt7mnBxcv", "poster@example.test");
            Assert.True(UsenetIndexLocator.TryParse(byString.ToUrl(), out var plain));
            Assert.Null(plain!.Article);
            Assert.DoesNotContain("&a=", byString.ToUrl());
        }
    }
}
