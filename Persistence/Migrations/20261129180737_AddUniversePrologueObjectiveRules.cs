using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Narratum.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261129180737_AddUniversePrologueObjectiveRules : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "NarratorRules",
            table: "Universes",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Objective",
            table: "Universes",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Prologue",
            table: "Universes",
            type: "TEXT",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "NarratorRules",
            table: "Universes");

        migrationBuilder.DropColumn(
            name: "Objective",
            table: "Universes");

        migrationBuilder.DropColumn(
            name: "Prologue",
            table: "Universes");
    }
}
