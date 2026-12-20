using MAKH.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MAKH.Migrations.Migrations;

[DbContext(typeof(PlatformDbContext))]
[Migration("20261220080200_AddAccessDecisionSchedule")]
public sealed class AddAccessDecisionSchedule : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE iam.access_decision_schedule (
            request_id uuid PRIMARY KEY REFERENCES iam.access_requests("Id") ON DELETE RESTRICT,
            due_at timestamptz NOT NULL,
            failure_reason text,
            decided_at timestamptz,
            next_alert_at timestamptz
        );
        CREATE INDEX access_decision_due ON iam.access_decision_schedule(due_at) WHERE decided_at IS NULL;
        ALTER TABLE iam.access_decision_schedule OWNER TO makh_owner;
        GRANT SELECT, INSERT, UPDATE ON TABLE iam.access_decision_schedule TO makh_runtime;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("DROP TABLE iam.access_decision_schedule;");
}
