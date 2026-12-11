using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Listenarr.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddFoundBooksAutoAddChecks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FoundBooksAutoAddChecks",
                table: "ApplicationSettings",
                type: "TEXT",
                maxLength: 64,
                nullable: false,
                defaultValue: "names,length,heard,narrator");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FoundBooksAutoAddChecks",
                table: "ApplicationSettings");
        }
    }
}
