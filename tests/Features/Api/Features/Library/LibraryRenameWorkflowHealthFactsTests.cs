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
using Listenarr.Api.Features.Library;
using Listenarr.Application.Audiobooks.Renaming;
using Listenarr.Application.Audiobooks.Tagging;
using Listenarr.Tests.Common;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

namespace Listenarr.Tests.Features.Api.Features.Library
{
    /// <summary>
    /// A rename re-measures the naming facts of the books it renamed.
    ///
    /// <para>
    /// The health page reads stored facts and a rename did not touch them, so a book whose
    /// folder had just been corrected went on reporting "the folder name differs from the
    /// naming pattern". Measured on a 10,576-book library: 7,734 renamed, and every one
    /// still read dirty afterwards.
    /// </para>
    /// </summary>
    [Trait("Name", "LibraryRenameWorkflowHealthFactsTests")]
    [Trait("Category", "Library")]
    public sealed class LibraryRenameWorkflowHealthFactsTests : BaseTests
    {
        private readonly Mock<IRenameService> _renames = new();
        private readonly Mock<ILibraryTagIndexService> _index = new();
        private readonly Mock<ILibraryFilesystemMutationGate> _gate = new();

        private LibraryRenameWorkflow BuildWorkflow() => new(
            _gate.Object,
            _renames.Object,
            _index.Object,
            NullLogger<LibraryRenameWorkflow>.Instance);

        private void GivenRenameReturns(params RenameResult[] results) =>
            _renames
                .Setup(r => r.ExecuteRenameAsync(It.IsAny<List<RenameOperation>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(results.ToList());

        [Fact]
        public async Task ABulkRename_ReMeasuresEveryBookItRenamed()
        {
            GivenRenameReturns(
                new RenameResult { AudiobookId = 7, Success = true },
                new RenameResult { AudiobookId = 9, Success = true });

            await BuildWorkflow().ExecuteAsync(
                new ExecuteRenameRequest
                {
                    Operations =
                    [
                        new RenameOperation { AudiobookId = 7 },
                        new RenameOperation { AudiobookId = 9 },
                    ],
                },
                CancellationToken.None);

            // refresh: false — only the paths moved, and naming is derived from those.
            _index.Verify(
                i => i.BuildAsync(
                    false,
                    It.IsAny<CancellationToken>(),
                    It.Is<int[]>(ids => ids.Length == 2 && ids.Contains(7) && ids.Contains(9))),
                Times.Once);
        }

        [Fact]
        public async Task ASingleRename_ReMeasuresThatBook()
        {
            GivenRenameReturns(new RenameResult { AudiobookId = 4, Success = true });

            await BuildWorkflow().ExecuteSingleAsync(4, new RenameOperation(), CancellationToken.None);

            _index.Verify(
                i => i.BuildAsync(
                    false,
                    It.IsAny<CancellationToken>(),
                    It.Is<int[]>(ids => ids.Length == 1 && ids[0] == 4)),
                Times.Once);
        }

        [Fact]
        public async Task ARenameThatFailed_IsNotReMeasured()
        {
            // Nothing moved, so the stored fact is still the truth.
            GivenRenameReturns(new RenameResult { AudiobookId = 7, Success = false, Error = "conflict" });

            await BuildWorkflow().ExecuteSingleAsync(7, new RenameOperation(), CancellationToken.None);

            _index.Verify(
                i => i.BuildAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<int[]>()),
                Times.Never);
        }

        [Fact]
        public async Task AReMeasureThatThrows_StillReportsTheRenameAsDone()
        {
            GivenRenameReturns(new RenameResult { AudiobookId = 7, Success = true });
            _index
                .Setup(i => i.BuildAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>(), It.IsAny<int[]>()))
                .ThrowsAsync(new IOException("the NAS went away"));

            // The files have moved and the records say so. A stale fact afterwards is the
            // behaviour this change set out to fix, not a reason to report a failure.
            var result = await BuildWorkflow()
                .ExecuteSingleAsync(7, new RenameOperation(), CancellationToken.None);

            Assert.IsType<OkObjectResult>(result);
        }
    }
}
