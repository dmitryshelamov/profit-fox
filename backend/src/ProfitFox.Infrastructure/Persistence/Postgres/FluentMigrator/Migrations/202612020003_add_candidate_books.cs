using FluentMigrator;

namespace ProfitFox.Infrastructure.Persistence.Postgres.FluentMigrator.Migrations;

[Migration(202612020003)]
public sealed class AddCandidateBooksMigration : Migration
{
    // The live book of the pilot of candidates (change use-live-book-in-candidate-pilot, design.md, decisions 4 and 5): the
    // books of the decision, the entry and the exit — the time of the exchange, the time read and up to 25 levels a side —,
    // the price of the trade at the stop or the target, and up to when the trades of the pair were seen without a break.
    // Empty for the attempts before it.
    public override void Up()
    {
        Execute.Sql(
            """
            ALTER TABLE candidate_attempts
                ADD COLUMN decision_book jsonb NULL,
                ADD COLUMN entry_book jsonb NULL,
                ADD COLUMN exit_book jsonb NULL,
                ADD COLUMN trigger_price numeric NULL,
                ADD COLUMN watched_until timestamptz NULL
            """);
    }

    public override void Down()
    {
        Execute.Sql(
            """
            ALTER TABLE candidate_attempts
                DROP COLUMN decision_book,
                DROP COLUMN entry_book,
                DROP COLUMN exit_book,
                DROP COLUMN trigger_price,
                DROP COLUMN watched_until
            """);
    }
}
