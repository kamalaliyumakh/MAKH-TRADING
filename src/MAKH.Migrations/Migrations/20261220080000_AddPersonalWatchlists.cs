using MAKH.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MAKH.Migrations.Migrations;

[DbContext(typeof(PlatformDbContext))]
[Migration("20261220080000_AddPersonalWatchlists")]
public sealed class AddPersonalWatchlists : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE account.personal_watchlist_symbols (
                account_id uuid NOT NULL REFERENCES account.trading_accounts(id) ON DELETE RESTRICT,
                user_id uuid NOT NULL REFERENCES iam.users(id) ON DELETE RESTRICT,
                symbol varchar(12) NOT NULL CHECK (symbol ~ '^[A-Z][A-Z0-9.-]{0,11}$'),
                added_at timestamptz NOT NULL,
                PRIMARY KEY (account_id, user_id, symbol)
            );
            ALTER TABLE account.personal_watchlist_symbols OWNER TO makh_owner;
            GRANT SELECT, INSERT, DELETE ON TABLE account.personal_watchlist_symbols TO makh_runtime;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.Sql("DROP TABLE account.personal_watchlist_symbols;");
}
