using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Narratum.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261129183322_AddUniverseCharacterSheetLists : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "SerializedAppearanceFields",
            table: "Universes",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "SerializedPersonalityTraits",
            table: "Universes",
            type: "TEXT",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "SerializedAppearanceFields",
            table: "Universes");

        migrationBuilder.DropColumn(
            name: "SerializedPersonalityTraits",
            table: "Universes");
    }
}
