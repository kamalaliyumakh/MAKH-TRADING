using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MAKH.Migrations.Migrations
{
    /// <inheritdoc />
    public partial class AddAccessApprovalDeliveryState : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ApprovalNoticeAttempts",
                schema: "iam",
                table: "access_requests",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ApprovalNoticeRetryAt",
                schema: "iam",
                table: "access_requests",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ApprovalNoticeSentAt",
                schema: "iam",
                table: "access_requests",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ApprovalNoticeAttempts",
                schema: "iam",
                table: "access_requests");

            migrationBuilder.DropColumn(
                name: "ApprovalNoticeRetryAt",
                schema: "iam",
                table: "access_requests");

            migrationBuilder.DropColumn(
                name: "ApprovalNoticeSentAt",
                schema: "iam",
                table: "access_requests");
        }
    }
}
