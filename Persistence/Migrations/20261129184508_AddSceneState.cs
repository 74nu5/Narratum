using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Narratum.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261129184508_AddSceneState : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "SerializedSceneSettings",
            table: "Universes",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "SerializedScene",
            table: "PageSnapshots",
            type: "TEXT",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "SerializedSceneSettings",
            table: "Universes");

        migrationBuilder.DropColumn(
            name: "SerializedScene",
            table: "PageSnapshots");
    }
}
