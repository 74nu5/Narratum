using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Narratum.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261129125747_AddModelProfilesAndAppSettings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AppSettings",
            columns: table => new
            {
                Key = table.Column<string>(type: "TEXT", maxLength: 255, nullable: false),
                Value = table.Column<string>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AppSettings", x => x.Key);
            });

        migrationBuilder.CreateTable(
            name: "ModelProfiles",
            columns: table => new
            {
                ModelId = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                Temperature = table.Column<double>(type: "REAL", nullable: true),
                TopP = table.Column<double>(type: "REAL", nullable: true),
                TopK = table.Column<int>(type: "INTEGER", nullable: true),
                RepeatPenalty = table.Column<double>(type: "REAL", nullable: true),
                PresencePenalty = table.Column<double>(type: "REAL", nullable: true),
                FrequencyPenalty = table.Column<double>(type: "REAL", nullable: true),
                MaxTokens = table.Column<int>(type: "INTEGER", nullable: true),
                Seed = table.Column<long>(type: "INTEGER", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ModelProfiles", x => x.ModelId);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AppSettings");

        migrationBuilder.DropTable(
            name: "ModelProfiles");
    }
}
