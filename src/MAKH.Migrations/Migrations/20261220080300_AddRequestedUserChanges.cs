using MAKH.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MAKH.Migrations.Migrations;

[DbContext(typeof(PlatformDbContext))]
[Migration("20261220080300_AddRequestedUserChanges")]
public sealed class AddRequestedUserChanges : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE iam.request_created_users (
            user_id uuid PRIMARY KEY REFERENCES iam.users(id) ON DELETE RESTRICT,
            request_id uuid NOT NULL REFERENCES iam.access_requests("Id") ON DELETE RESTRICT
        );
        CREATE TABLE iam.requested_user_changes (
            id uuid PRIMARY KEY,
            user_id uuid NOT NULL REFERENCES iam.users(id) ON DELETE RESTRICT,
            account_type varchar(16) NOT NULL CHECK (account_type IN ('research','paper','risk')),
            created_at timestamptz NOT NULL,
            resolved_at timestamptz,
            resolved_by uuid
        );
        CREATE UNIQUE INDEX requested_user_changes_open ON iam.requested_user_changes(user_id) WHERE resolved_at IS NULL;
        ALTER TABLE iam.request_created_users OWNER TO makh_owner;
        ALTER TABLE iam.requested_user_changes OWNER TO makh_owner;
        GRANT SELECT, INSERT ON TABLE iam.request_created_users TO makh_runtime;
        GRANT SELECT, INSERT, UPDATE ON TABLE iam.requested_user_changes TO makh_runtime;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TABLE iam.requested_user_changes;
        DROP TABLE iam.request_created_users;
        """);
}
