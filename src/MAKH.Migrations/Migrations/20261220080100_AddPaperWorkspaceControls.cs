using MAKH.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace MAKH.Migrations.Migrations;

[DbContext(typeof(PlatformDbContext))]
[Migration("20261220080100_AddPaperWorkspaceControls")]
public sealed class AddPaperWorkspaceControls : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE account.paper_risk_rules (
            account_id uuid PRIMARY KEY REFERENCES account.trading_accounts(id) ON DELETE RESTRICT,
            max_quantity integer NOT NULL CHECK (max_quantity BETWEEN 1 AND 10000),
            max_order_notional numeric(16,2) NOT NULL CHECK (max_order_notional BETWEEN 1 AND 25000),
            max_open_notional numeric(16,2) NOT NULL CHECK (max_open_notional BETWEEN max_order_notional AND 100000),
            max_open_orders integer NOT NULL CHECK (max_open_orders BETWEEN 1 AND 100),
            updated_by uuid NOT NULL REFERENCES iam.users(id) ON DELETE RESTRICT,
            updated_at timestamptz NOT NULL
        );
        CREATE TABLE account.simulated_orders (
            account_id uuid NOT NULL REFERENCES account.trading_accounts(id) ON DELETE RESTRICT,
            id uuid NOT NULL,
            created_by uuid NOT NULL REFERENCES iam.users(id) ON DELETE RESTRICT,
            symbol varchar(12) NOT NULL CHECK (symbol ~ '^[A-Z][A-Z0-9.-]{0,11}$'),
            side varchar(4) NOT NULL CHECK (side IN ('Buy', 'Sell')),
            quantity integer NOT NULL CHECK (quantity BETWEEN 1 AND 10000),
            limit_price numeric(12,4) NOT NULL CHECK (limit_price > 0),
            created_at timestamptz NOT NULL,
            canceled_at timestamptz,
            PRIMARY KEY (account_id, id)
        );
        CREATE INDEX simulated_orders_open_account ON account.simulated_orders(account_id) WHERE canceled_at IS NULL;
        ALTER TABLE account.paper_risk_rules OWNER TO makh_owner;
        ALTER TABLE account.simulated_orders OWNER TO makh_owner;
        GRANT SELECT, INSERT, UPDATE ON TABLE account.paper_risk_rules, account.simulated_orders TO makh_runtime;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TABLE account.simulated_orders;
        DROP TABLE account.paper_risk_rules;
        """);
}
