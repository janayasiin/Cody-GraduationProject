using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodyPlus.DAL.Migrations;

public partial class AddAdminStudentManagement : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(name: "CreatedAt", table: "Users", type: "datetimeoffset", nullable: true);
        migrationBuilder.AddColumn<bool>(name: "IsDeactivated", table: "Users", type: "bit", nullable: false, defaultValue: false);
        migrationBuilder.AddColumn<string>(name: "PendingEmail", table: "Users", type: "nvarchar(256)", maxLength: 256, nullable: true);
        migrationBuilder.AddColumn<DateTimeOffset>(name: "PendingEmailExpiresAt", table: "Users", type: "datetimeoffset", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "CreatedAt", table: "Users");
        migrationBuilder.DropColumn(name: "IsDeactivated", table: "Users");
        migrationBuilder.DropColumn(name: "PendingEmail", table: "Users");
        migrationBuilder.DropColumn(name: "PendingEmailExpiresAt", table: "Users");
    }
}
