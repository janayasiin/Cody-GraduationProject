using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodyPlus.DAL.Migrations
{
    /// <inheritdoc />
    public partial class AddCodingChallengeHintHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CodingChallengeHints",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId = table.Column<string>(type: "nvarchar(450)", maxLength: 450, nullable: false),
                    ActivityId = table.Column<int>(type: "int", nullable: false),
                    HintNumber = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    HintText = table.Column<string>(type: "nvarchar(1200)", maxLength: 1200, nullable: true),
                    RequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReservationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    GeneratedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ReservationExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CodingChallengeHints", x => x.Id);
                    table.CheckConstraint("CK_CodingChallengeHints_Content", "([Status] = 1 AND [HintText] IS NULL AND [GeneratedAt] IS NULL) OR ([Status] = 2 AND [HintText] IS NOT NULL AND [GeneratedAt] IS NOT NULL)");
                    table.CheckConstraint("CK_CodingChallengeHints_HintNumber", "[HintNumber] BETWEEN 1 AND 3");
                    table.CheckConstraint("CK_CodingChallengeHints_Status", "[Status] IN (1, 2)");
                    table.ForeignKey(
                        name: "FK_CodingChallengeHints_Activities_ActivityId",
                        column: x => x.ActivityId,
                        principalTable: "Activities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CodingChallengeHints_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CodingChallengeHints_ActivityId",
                table: "CodingChallengeHints",
                column: "ActivityId");

            migrationBuilder.CreateIndex(
                name: "IX_CodingChallengeHints_UserId_ActivityId_HintNumber",
                table: "CodingChallengeHints",
                columns: new[] { "UserId", "ActivityId", "HintNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CodingChallengeHints_UserId_ActivityId_RequestId",
                table: "CodingChallengeHints",
                columns: new[] { "UserId", "ActivityId", "RequestId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CodingChallengeHints_UserId_ActivityId_Status",
                table: "CodingChallengeHints",
                columns: new[] { "UserId", "ActivityId", "Status" },
                unique: true,
                filter: "[Status] = 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CodingChallengeHints");
        }
    }
}
