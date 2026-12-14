using FluentMigrator;

namespace ProfitFox.Infrastructure.Persistence.Postgres.FluentMigrator.Migrations;

[Migration(202612020002)]
public sealed class AddCandidateFundingIntervalMigration : Migration
{
    // How often the pair of a virtual attempt settles funding, from its rules at the admission (change
    // add-idea-candidate-shadow, review finding 5): the result is short of data without a payment of any of its settlements,
    // not only those of eight hours. Empty for the attempts before it and when Bybit does not say.
    public override void Up()
    {
        Execute.Sql("ALTER TABLE candidate_attempts ADD COLUMN funding_interval_minutes integer NULL");
    }

    public override void Down()
    {
        Execute.Sql("ALTER TABLE candidate_attempts DROP COLUMN funding_interval_minutes");
    }
}
