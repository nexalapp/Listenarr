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
using System.Text.Json;
using Listenarr.Application.Search.Usenet;
using Listenarr.Tests.Common;
using Listenarr.Tests.Features.Infrastructure.Search.Usenet;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Listenarr.Tests.Features.Api.Services.Search.Providers
{
    /// <summary>
    /// The own index added, edited and tested through the endpoints every indexer goes
    /// through, and the few things that are different for it there.
    /// </summary>
    [Trait("Name", "IndexersOwnIndexTests")]
    [Trait("Category", "UsenetIndex")]
    public sealed class IndexersOwnIndexTests : BaseTests
    {
        private readonly AskedServer _server = new();

        private IndexersController Controller() =>
            new(
                _indexerRepository,
                _provider.GetRequiredService<ILogger<IndexersController>>(),
                new HttpClient(),
                _provider.GetRequiredService<IConfigurationService>(),
                new MarkingProtector(),
                ownIndexProbe: new UsenetIndexProbe(_server));

        private static Indexer Form(string name = "Own index", string host = "news.example.test", string password = "hunter2", bool reading = false, int id = 0) =>
            new()
            {
                Id = id,
                Name = name,
                Implementation = UsenetIndexRow.Implementation,
                AdditionalSettings = JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    [UsenetIndexRow.HostProperty] = host,
                    [UsenetIndexRow.PortProperty] = 563,
                    [UsenetIndexRow.TlsProperty] = true,
                    [UsenetIndexRow.UsernameProperty] = "reader",
                    [UsenetIndexRow.PasswordProperty] = password,
                    [UsenetIndexRow.ReadingProperty] = reading,
                }),
            };

        private async Task<Indexer> TheRowAsync() =>
            Assert.Single(await _indexerRepository.GetAllAsync(), UsenetIndexRow.Is);

        [Fact]
        public async Task AddedThroughTheIndexerForm_ItIsARowWithItsPasswordProtected_AndNotYetReading()
        {
            var created = await Controller().Create(Form(reading: true));

            Assert.IsType<CreatedAtActionResult>(created);
            var row = await TheRowAsync();
            var kept = UsenetIndexRow.Read(row);
            Assert.Equal(("news.example.test", "reader", "protected:hunter2"), (kept.Host, kept.Username, kept.ProtectedPassword));
            Assert.False(kept.Indexing); // reading is switched on by a person, from the card, after measuring
            Assert.Equal(("Usenet", "nntps://news.example.test:563"), (row.Type, row.Url));
            Assert.DoesNotContain("\"hunter2\"", row.AdditionalSettings);
        }

        [Fact]
        public async Task ListedForSomebodyOnTheLocalNetwork_WhoIsShownEveryOtherSecret_ItsPasswordStillIsNot()
        {
            var controller = Controller();
            controller.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { Connection = { RemoteIpAddress = System.Net.IPAddress.Loopback } },
            };
            await controller.Create(Form());
            await _indexerRepository.AddAsync(new Indexer { Name = "Theirs", Implementation = "Newznab", Url = "https://indexer.example.test", ApiKey = "shown-to-its-owner" });

            var listed = JsonSerializer.Serialize(Assert.IsType<OkObjectResult>(await controller.GetAll()).Value);

            Assert.Contains("shown-to-its-owner", listed); // this caller is not one secrets are hidden from
            Assert.DoesNotContain("hunter2", listed);
            Assert.Contains("REDACTED", listed);
            Assert.Equal("protected:hunter2", UsenetIndexRow.Read(await TheRowAsync()).ProtectedPassword);
        }

        [Fact]
        public async Task ThereIsOneOwnIndex_AndASecondIsRefusedWithTheReason()
        {
            var controller = Controller();
            await controller.Create(Form());

            var second = Assert.IsType<BadRequestObjectResult>(await controller.Create(Form(name: "Another")));

            Assert.Contains("already an own index", JsonSerializer.Serialize(second.Value));
            await TheRowAsync();
        }

        [Fact]
        public async Task WhatIsNotANewsServerIsNotSaved()
        {
            var refused = Assert.IsType<BadRequestObjectResult>(await Controller().Create(Form(host: "https://news.example.test")));

            Assert.Contains("not a server name", JsonSerializer.Serialize(refused.Value));
            Assert.Empty(await _indexerRepository.GetAllAsync());
        }

        [Fact]
        public async Task EditedThroughTheForm_AnEmptyPasswordKeepsTheOneHeld_AndTheReadingIsLeftAsItIs()
        {
            var controller = Controller();
            await controller.Create(Form());
            var row = await TheRowAsync();

            // The form was loaded, it says, while the group was being read. It is not.
            var edited = await controller.Update(row.Id, Form(name: "My provider", host: "other.example.test", password: "", reading: true, id: row.Id));

            Assert.IsType<OkObjectResult>(edited);
            row = await TheRowAsync();
            var kept = UsenetIndexRow.Read(row);
            Assert.Equal(("My provider", "other.example.test", "protected:hunter2"), (row.Name, kept.Host, kept.ProtectedPassword));
            Assert.False(kept.Indexing);
            Assert.Equal("nntps://other.example.test:563", row.Url);
        }

        [Fact]
        public async Task TestingItSignsInToTheNewsServer_WithThePasswordAlreadyHeldWhenTheFormGivesNone()
        {
            var controller = Controller();
            await controller.Create(Form());
            var row = await TheRowAsync();

            var tested = await controller.TestDraft(Form(password: "", id: row.Id));

            var ok = Assert.IsType<OkObjectResult>(tested);
            Assert.Contains("Signed in", JsonSerializer.Serialize(ok.Value));
            Assert.Equal(("news.example.test", "protected:hunter2"), (_server.Asked!.Host, _server.Asked.ProtectedPassword));

            // Testing a form saves nothing.
            Assert.Null((await TheRowAsync()).LastTestedAt);
        }

        [Fact]
        public async Task ATestTheServerRefusesSaysWhatTheServerSaid_AndIsRecordedAgainstTheRow()
        {
            var controller = Controller();
            await controller.Create(Form());
            var row = await TheRowAsync();
            _server.Refusal = "The server refused the login: 481 Authentication failed.";

            var tested = Assert.IsType<BadRequestObjectResult>(await controller.Test(row.Id));

            Assert.Contains("481 Authentication failed", JsonSerializer.Serialize(tested.Value));
            row = await TheRowAsync();
            Assert.False(row.LastTestSuccessful);
            Assert.Contains("481", row.LastTestError);
        }

        /// <summary>A news server that remembers what it was asked to sign in with.</summary>
        private sealed class AskedServer : INewsServer
        {
            public NewsServerSettings? Asked { get; private set; }
            public string? Refusal { get; set; }

            public Task<INewsSession> OpenAsync(NewsServerSettings settings, CancellationToken ct = default)
            {
                Asked = settings;
                return Refusal is { } refusal
                    ? throw new NewsServerException(refusal)
                    : Task.FromResult<INewsSession>(new FakeNewsSession(
                        Posts.Group, [.. Posts.File(1_000, "Frank Herbert - Dune - 01.mp3", 20)]));
            }
        }
    }
}
