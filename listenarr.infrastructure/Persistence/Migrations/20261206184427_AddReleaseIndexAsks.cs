using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Listenarr.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddReleaseIndexAsks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ReleaseIndexAsks",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ReleaseKey = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    IndexName = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    Answer = table.Column<string>(type: "TEXT", maxLength: 24, nullable: false),
                    Subject = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    Detail = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    RecordedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Asks = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReleaseIndexAsks", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseIndexAsks_Kind_IndexName_Answer",
                table: "ReleaseIndexAsks",
                columns: new[] { "Kind", "IndexName", "Answer" });

            migrationBuilder.CreateIndex(
                name: "IX_ReleaseIndexAsks_ReleaseKey_Kind_IndexName",
                table: "ReleaseIndexAsks",
                columns: new[] { "ReleaseKey", "Kind", "IndexName" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReleaseIndexAsks");
        }
    }
}
