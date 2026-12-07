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
using Listenarr.Application.Audiobooks.AutoGrab;
using Listenarr.Domain.Audiobooks.Discover;
using Listenarr.Tests.Common;

namespace Listenarr.Tests.Features.Application.Audiobooks.AutoGrab
{
    /// <summary>
    /// What may be stored as an auto-grab choice. This is the document a background
    /// worker reads before adding books to someone's library, so what gets in matters
    /// more than it looks.
    /// </summary>
    [Trait("Name", "AutoGrabSettingsJsonTests")]
    [Trait("Category", "Application")]
    public sealed class AutoGrabSettingsJsonTests : BaseTests
    {
        [Fact]
        public void Read_OfNothingStored_IsOff()
        {
            var settings = AutoGrabSettingsJson.Read(null);

            Assert.False(settings.Enabled);
            Assert.Empty(settings.Sources);
        }

        [Fact]
        public void Read_OfSomethingThatIsNotJson_IsOffRatherThanThrowing()
        {
            Assert.False(AutoGrabSettingsJson.Read("{not json").Enabled);
        }

        [Fact]
        public void WriteThenRead_KeepsTheListsAndTheirOrder()
        {
            var settings = new AutoGrabSettings(true, 30,
            [
                new AutoGrabSource(AutoGrabSources.Series),
                new AutoGrabSource(AutoGrabSources.Discover, "18580606011"),
                new AutoGrabSource(AutoGrabSources.AbookLink, "7", Enabled: false)
            ]);

            var read = AutoGrabSettingsJson.Read(AutoGrabSettingsJson.Write(settings));

            Assert.True(read.Enabled);
            Assert.Equal(30, read.IntervalMinutes);
            Assert.Equal(
                ["series", "discover:18580606011", "abook:7"],
                read.Sources.Select(source => source.Key));

            // Order is the whole point of the list: it decides whose books a capped run
            // spends its allowance on.
            Assert.Equal(AutoGrabSources.Series, read.Sources[0].Kind);
            Assert.False(read.Sources[2].Enabled);
        }

        [Fact]
        public void Sanitize_DropsAListNobodyOffers()
        {
            var settings = AutoGrabSettingsJson.Sanitize(
                new AutoGrabSettings(true, 60, [new AutoGrabSource("goodreads")]));

            Assert.Empty(settings.Sources);
        }

        [Theory]
        [InlineData("../../etc/passwd")]
        [InlineData("7;rm")]
        [InlineData("")]
        public void Sanitize_DropsASectionThatIsNotAnId(string sectionId)
        {
            var settings = AutoGrabSettingsJson.Sanitize(new AutoGrabSettings(
                true, 60, [new AutoGrabSource(AutoGrabSources.Discover, sectionId)]));

            Assert.Empty(settings.Sources);
        }

        [Fact]
        public void Sanitize_IgnoresASectionOnAListThatHasNone()
        {
            var settings = AutoGrabSettingsJson.Sanitize(new AutoGrabSettings(
                true, 60, [new AutoGrabSource(AutoGrabSources.Authors, "7")]));

            Assert.Null(Assert.Single(settings.Sources).SectionId);
        }

        [Fact]
        public void Sanitize_KeepsOneEntryPerList()
        {
            var settings = AutoGrabSettingsJson.Sanitize(new AutoGrabSettings(true, 60,
            [
                new AutoGrabSource(AutoGrabSources.Discover, "1"),
                new AutoGrabSource(AutoGrabSources.Discover, "1", Enabled: false),
                new AutoGrabSource(AutoGrabSources.Discover, "2")
            ]));

            Assert.Equal(["discover:1", "discover:2"], settings.Sources.Select(source => source.Key));
        }

        [Fact]
        public void Read_OfSettingsSavedWithTheOldRunSize_IgnoresIt()
        {
            // The count was dropped: it throttled a Newznab release, which costs nothing,
            // at the same rate as an abook.link post, which costs a public thank.
            var settings = AutoGrabSettingsJson.Read(
                "{\"enabled\":true,\"perRun\":10,\"intervalMinutes\":30,\"sources\":[]}");

            Assert.True(settings.Enabled);
            Assert.Equal(30, settings.IntervalMinutes);
        }

        [Fact]
        public void Active_IsTheTickedListsOnly()
        {
            var settings = new AutoGrabSettings(true, 60,
            [
                new AutoGrabSource(AutoGrabSources.Series),
                new AutoGrabSource(AutoGrabSources.Authors, Enabled: false)
            ]);

            Assert.Equal([AutoGrabSources.Series], settings.Active.Select(source => source.Kind));
        }

        [Fact]
        public void AFollowedGenreOfTheOwnIndexIsAListLikeAChartCategoryOrABoard()
        {
            var stored = AutoGrabSettingsJson.Write(
                new AutoGrabSettings(true, 60, [new AutoGrabSource(AutoGrabSources.UsenetIndex, "123456789012345")]));

            var source = Assert.Single(AutoGrabSettingsJson.Read(stored).Sources);

            Assert.Equal(("usenet", "123456789012345", "usenet:123456789012345"), (source.Kind, source.SectionId, source.Key));
            Assert.Equal(DiscoverSources.UsenetIndex, AutoGrabSources.DiscoverSourceOf(source.Kind));
            Assert.All(DiscoverSources.All, name => Assert.Equal(name, AutoGrabSources.DiscoverSourceOf(AutoGrabSources.KindOf(name))));
        }
    }
}
