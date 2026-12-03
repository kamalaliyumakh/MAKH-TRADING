using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MAKH.Migrations.Migrations
{
    /// <inheritdoc />
    public partial class AddLocalOtpChallenges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "local_otp_challenges",
                schema: "iam",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Purpose = table.Column<int>(type: "integer", nullable: false),
                    Digest = table.Column<byte[]>(type: "bytea", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    ConsumedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_local_otp_challenges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_local_otp_challenges_local_users_UserId",
                        column: x => x.UserId,
                        principalSchema: "iam",
                        principalTable: "local_users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_local_otp_challenges_ExpiresAt",
                schema: "iam",
                table: "local_otp_challenges",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_local_otp_challenges_UserId",
                schema: "iam",
                table: "local_otp_challenges",
                column: "UserId");

            migrationBuilder.Sql("GRANT SELECT, INSERT, UPDATE ON TABLE iam.local_otp_challenges TO makh_runtime;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "local_otp_challenges",
                schema: "iam");
        }
    }
}
