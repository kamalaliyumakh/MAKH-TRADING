using MAKH.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MAKH.Migrations.Migrations;

[DbContext(typeof(PlatformDbContext))]
[Migration("20261221080000_AllowLocalAuthenticatorPersistence")]
public sealed class AllowLocalAuthenticatorPersistence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("GRANT INSERT, UPDATE, DELETE ON iam.local_user_tokens TO makh_runtime;");

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("REVOKE INSERT, UPDATE, DELETE ON iam.local_user_tokens FROM makh_runtime;");
}
