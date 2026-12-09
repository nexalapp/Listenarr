using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Listenarr.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddFoundBookIdentity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "HeardIdentity",
                table: "FoundBooks",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "IdentityChecksJson",
                table: "FoundBooks",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "IdentityConfidence",
                table: "FoundBooks",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "IdentityStanding",
                table: "FoundBooks",
                type: "TEXT",
                maxLength: 24,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MatchNarrators",
                table: "FoundBooks",
                type: "TEXT",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MatchRuntimeSeconds",
                table: "FoundBooks",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "HeardIdentity",
                table: "FoundBooks");

            migrationBuilder.DropColumn(
                name: "IdentityChecksJson",
                table: "FoundBooks");

            migrationBuilder.DropColumn(
                name: "IdentityConfidence",
                table: "FoundBooks");

            migrationBuilder.DropColumn(
                name: "IdentityStanding",
                table: "FoundBooks");

            migrationBuilder.DropColumn(
                name: "MatchNarrators",
                table: "FoundBooks");

            migrationBuilder.DropColumn(
                name: "MatchRuntimeSeconds",
                table: "FoundBooks");
        }
    }
}
