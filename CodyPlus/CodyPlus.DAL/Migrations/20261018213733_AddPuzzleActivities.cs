using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CodyPlus.DAL.Migrations
{
    /// <inheritdoc />
    public partial class AddPuzzleActivities : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "PuzzleQuestions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    SourceId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    ActivityId = table.Column<int>(type: "int", nullable: false),
                    Order = table.Column<int>(type: "int", nullable: false),
                    Title = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PuzzleQuestions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PuzzleQuestions_Activities_ActivityId",
                        column: x => x.ActivityId,
                        principalTable: "Activities",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "PuzzleCodeBlocks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PuzzleQuestionId = table.Column<int>(type: "int", nullable: false),
                    SourceId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Code = table.Column<string>(type: "nvarchar(max)", maxLength: 10000, nullable: false),
                    CorrectOrder = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PuzzleCodeBlocks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PuzzleCodeBlocks_PuzzleQuestions_PuzzleQuestionId",
                        column: x => x.PuzzleQuestionId,
                        principalTable: "PuzzleQuestions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "UserPuzzleQuestionProgresses",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    UserId = table.Column<string>(type: "nvarchar(450)", nullable: false),
                    PuzzleQuestionId = table.Column<int>(type: "int", nullable: false),
                    SolvedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserPuzzleQuestionProgresses", x => x.Id);
                    table.ForeignKey(
                        name: "FK_UserPuzzleQuestionProgresses_PuzzleQuestions_PuzzleQuestionId",
                        column: x => x.PuzzleQuestionId,
                        principalTable: "PuzzleQuestions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_UserPuzzleQuestionProgresses_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PuzzleCodeBlocks_PuzzleQuestionId_CorrectOrder",
                table: "PuzzleCodeBlocks",
                columns: new[] { "PuzzleQuestionId", "CorrectOrder" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PuzzleCodeBlocks_PuzzleQuestionId_SourceId",
                table: "PuzzleCodeBlocks",
                columns: new[] { "PuzzleQuestionId", "SourceId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PuzzleQuestions_ActivityId_Order",
                table: "PuzzleQuestions",
                columns: new[] { "ActivityId", "Order" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PuzzleQuestions_ActivityId_SourceId",
                table: "PuzzleQuestions",
                columns: new[] { "ActivityId", "SourceId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UserPuzzleQuestionProgresses_PuzzleQuestionId",
                table: "UserPuzzleQuestionProgresses",
                column: "PuzzleQuestionId");

            migrationBuilder.CreateIndex(
                name: "IX_UserPuzzleQuestionProgresses_UserId_PuzzleQuestionId",
                table: "UserPuzzleQuestionProgresses",
                columns: new[] { "UserId", "PuzzleQuestionId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "PuzzleCodeBlocks");

            migrationBuilder.DropTable(
                name: "UserPuzzleQuestionProgresses");

            migrationBuilder.DropTable(
                name: "PuzzleQuestions");
        }
    }
}
