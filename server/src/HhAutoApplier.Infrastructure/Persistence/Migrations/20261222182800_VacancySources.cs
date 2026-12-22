using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HhAutoApplier.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class VacancySources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Всё, что уже в базе, собрано с hh.ru (#32)
            migrationBuilder.AddColumn<string>(
                name: "Source",
                table: "Vacancies",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "hh");

            migrationBuilder.AddColumn<string[]>(
                name: "Sources",
                table: "Searches",
                type: "text[]",
                nullable: false,
                defaultValue: new[] { "hh" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Source",
                table: "Vacancies");

            migrationBuilder.DropColumn(
                name: "Sources",
                table: "Searches");
        }
    }
}
