using Npgsql;
using Quaestura.Database;
using Xunit;

namespace Quaestura.Tests.Database;

[Collection(MigrationIntegrationCollection.Name)]
public sealed class AdministratorStoreTests(PostgreSqlMigrationFixture fixture)
{
    [Fact]
    public async Task RestoreHonorsChangesEvenWithStaleOrMissingBootstrap()
    {
        var database = await fixture.CreateDatabaseAsync();
        try
        {
            var connection = fixture.GetConnectionString(database);
            var store = new AdministratorStore();
            await store.InitializeAsync(connection, ["first", "FIRST"], default);
            var initial = await store.ReadAsync(default);
            Assert.Single(initial.UserIds);
            Assert.True(initial.Includes("FIRST"));
            Assert.Null(await store.ChangeAsync(initial, "first", "first", false, default));
            var pair = await store.ChangeAsync(initial, "first", "second", true, default);
            Assert.NotNull(pair);
            Assert.Null(await store.ChangeAsync(initial, "first", "third", true, default));
            Assert.NotNull(await store.ChangeAsync(pair, "second", "FIRST", false, default));
            foreach (var seed in new[] { new[] { "first" }, System.Array.Empty<string>() })
            {
                var restored = new AdministratorStore();
                await restored.InitializeAsync(connection, seed, default);
                var actual = await restored.ReadAsync(default);
                Assert.Equal("second", Assert.Single(actual.UserIds));
                Assert.Null(await restored.ChangeAsync(actual, "first", "third", true, default));
            }
            await using var db = new NpgsqlConnection(connection);
            await db.OpenAsync();
            await using var command = new NpgsqlCommand("SELECT count(*) FROM quaestura_control.administrator_audit", db);
            Assert.Equal(2L, await command.ExecuteScalarAsync());
        }
        finally { await fixture.DropDatabaseAsync(database); }
    }
}
