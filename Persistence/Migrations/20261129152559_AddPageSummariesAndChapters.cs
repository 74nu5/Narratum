using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Narratum.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261129152559_AddPageSummariesAndChapters : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "PageSummary",
            table: "PageSnapshots",
            type: "TEXT",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "StoryChapters",
            columns: table => new
            {
                SlotName = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                Number = table.Column<int>(type: "INTEGER", nullable: false),
                FirstPage = table.Column<int>(type: "INTEGER", nullable: false),
                LastPage = table.Column<int>(type: "INTEGER", nullable: false),
                Summary = table.Column<string>(type: "TEXT", nullable: false),
                GlobalSummary = table.Column<string>(type: "TEXT", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_StoryChapters", x => new { x.SlotName, x.Number });
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "StoryChapters");

        migrationBuilder.DropColumn(
            name: "PageSummary",
            table: "PageSnapshots");
    }
}
