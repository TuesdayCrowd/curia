using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Npgsql;
using Xunit;

namespace Curia.Infrastructure.Tests;

/// <summary>
/// Errata G103, item 428 (F1): the isolated <c>events</c> table a test builds must carry the index set a deployment's table has. The oracle is the
/// <c>public.events</c> table the fixture's own start made by rendering every checked-in migration (<c>db/0001</c> to the last), so the expected set is
/// derived from <c>db/</c> and never typed in a test. A probe over a table with fewer indexes than production says nothing about the plans a deployment
/// reads (Task 0 measured 20,415 heap tuples a doc where production reads about 5).
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1707:Identifiers should not contain underscores",
    Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[SuppressMessage(
    "Security",
    "CA2100:Review SQL queries for security vulnerabilities",
    Justification = "The only interpolated text is a schema name the fixture generated from a literal prefix and a GUID.")]
[Collection(PostgresCollectionDefinition.Name)]
public sealed class IsolatedSchemaIndexTests(PostgresDatabaseFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<List<string>> EventsIndexDefinitionsAsync(NpgsqlDataSource admin, string schema)
    {
        await using var connection = await admin.OpenConnectionAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT indexdef FROM pg_indexes WHERE schemaname = @s AND tablename = 'events'", connection);
        command.Parameters.AddWithValue("s", schema);
        var defs = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            // Drop the index's own name and the schema qualifier: neither is a property of the index a plan reads.
            defs.Add(Regex.Replace(reader.GetString(0), @"^CREATE (UNIQUE )?INDEX \S+ ON \S+? ", "CREATE $1INDEX ON events ", RegexOptions.None, TimeSpan.FromSeconds(5)));
        }
        defs.Sort(StringComparer.Ordinal);
        return defs;
    }

    [Fact]
    public async Task FIX1_TheIsolatedEventsTableHasEveryIndexTheMigratedTableHas()
    {
        var production = await EventsIndexDefinitionsAsync(fixture.AdminDataSource, "public");
        var schema = await fixture.CreateIsolatedSchemaAsync(Ct);
        var isolated = await EventsIndexDefinitionsAsync(fixture.AdminDataSource, schema);

        Assert.NotEmpty(production);
        var missing = production.Except(isolated, StringComparer.Ordinal).ToList();
        Assert.True(missing.Count == 0, "the isolated events table lacks: " + string.Join(" | ", missing));
        Assert.Equal(production, isolated);
    }
}
