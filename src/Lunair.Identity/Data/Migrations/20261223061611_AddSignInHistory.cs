using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Lunair.Identity.Data.Migrations;

/// <inheritdoc />
public partial class _20261223061611_AddSignInHistory : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "LastSignInAt",
            table: "AspNetUsers",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AlterColumn<string>(
            name: "TargetId",
            table: "ActivityEntries",
            type: "text",
            nullable: true,
            oldClrType: typeof(string),
            oldType: "text");

        migrationBuilder.AddColumn<string>(
            name: "TargetKind",
            table: "ActivityEntries",
            type: "text",
            nullable: false,
            defaultValue: "User"); // Only accounts were logged before.

        // Renamed since the previous migration.
        migrationBuilder.Sql("""UPDATE "ActivityEntries" SET "Action" = 'RolesChanged' WHERE "Action" = 'RoleAssigned';""");
        migrationBuilder.Sql("""UPDATE "AspNetRoles" SET "Name" = 'Administrator', "NormalizedName" = 'ADMINISTRATOR' WHERE "NormalizedName" = 'ADMIN';""");

        migrationBuilder.CreateIndex(
            name: "IX_ActivityEntries_ActorId",
            table: "ActivityEntries",
            column: "ActorId");

        migrationBuilder.CreateIndex(
            name: "IX_ActivityEntries_OccurredAt",
            table: "ActivityEntries",
            column: "OccurredAt");

        migrationBuilder.CreateIndex(
            name: "IX_ActivityEntries_TargetId",
            table: "ActivityEntries",
            column: "TargetId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_ActivityEntries_ActorId",
            table: "ActivityEntries");

        migrationBuilder.DropIndex(
            name: "IX_ActivityEntries_OccurredAt",
            table: "ActivityEntries");

        migrationBuilder.DropIndex(
            name: "IX_ActivityEntries_TargetId",
            table: "ActivityEntries");

        migrationBuilder.DropColumn(
            name: "LastSignInAt",
            table: "AspNetUsers");

        migrationBuilder.DropColumn(
            name: "TargetKind",
            table: "ActivityEntries");

        migrationBuilder.AlterColumn<string>(
            name: "TargetId",
            table: "ActivityEntries",
            type: "text",
            nullable: false,
            defaultValue: "",
            oldClrType: typeof(string),
            oldType: "text",
            oldNullable: true);
    }
}
