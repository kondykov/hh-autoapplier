using HhAutoApplier.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace HhAutoApplier.Tests.Api;

// Миграция #32 на строках из прежней схемы: всё собранное и все поиски остаются на hh.ru
[Collection(ApiCollection.Name)]
public class VacancySourcesMigrationTests(ApiFactory factory)
{
    private const string PreviousMigration = "20261222142517_SavedAnswers";

    [Fact]
    public async Task OldVacanciesAndSearches_StayOnHh()
    {
        // Контейнер один на прогон тестов: имя базы постоянное
        var connection = await factory.WithDbAsync(async db =>
        {
            await db.Database.ExecuteSqlRawAsync("""CREATE DATABASE "migration_32" """);
            return db.Database.GetConnectionString()!;
        });
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(connection) { Database = "migration_32" }.ConnectionString).Options;
        await using var db = new AppDbContext(options);
        var migrator = db.GetService<IMigrator>();

        await migrator.MigrateAsync(PreviousMigration);
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO "Vacancies" ("Id", "Title", "Company", "Url", "Area", "Description", "WorkFormat", "Stack", "HasTest", "PublishedAt", "CollectedAt", "LastSeenAt", "SearchName", "Imported")
            VALUES ('1', 't', 'c', 'u', 'a', 'd', 'w', ARRAY[]::text[], false, now(), now(), now(), 's', false);
            INSERT INTO "Searches" ("Id", "Name", "Query", "Enabled", "Rules") VALUES (1000, 's', 'q', true, '{{}}');
            """);

        await migrator.MigrateAsync();

        Assert.Equal("hh", (await db.Vacancies.AsNoTracking().SingleAsync()).Source);
        Assert.Equal(["hh"], (await db.Searches.AsNoTracking().SingleAsync(s => s.Id == 1000)).Sources);
    }
}
