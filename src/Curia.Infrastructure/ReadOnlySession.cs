using Npgsql;

namespace Curia.Infrastructure;

/// <summary>
/// Errata G120, R12.23: a connection that cannot write, held by the server and not by the caller's care. The option makes every transaction of the session read-only (SQLSTATE 25006 on a write), whatever the role
/// holds, so a restore check that opens a copy with the database owner's credential still cannot alter it. Held here so the operator tool, a host project, names no driver type.
/// </summary>
public static class ReadOnlySession
{
    /// <summary>The server option, as a connection-string <c>Options</c> value.</summary>
    public const string Option = "-c default_transaction_read_only=on";

    /// <summary>
    /// <paramref name="connectionString"/> with the option added to any <c>Options</c> it already carries. Throws <see cref="ArgumentException"/> for a string the driver cannot parse; the message names no part of it.
    /// </summary>
    public static string Of(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        NpgsqlConnectionStringBuilder builder;
        try
        {
            builder = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException)
        {
            throw new ArgumentException("the value is not a connection string");
        }

        builder.Options = string.IsNullOrWhiteSpace(builder.Options) ? Option : builder.Options + " " + Option;
        return builder.ConnectionString;
    }

    /// <summary>Whether a session opened with <paramref name="readOnlyConnectionString"/> reports <c>default_transaction_read_only</c> as on: the probe that the option reached the server.</summary>
    public static async Task<bool> IsReadOnlyAsync(string readOnlyConnectionString, CancellationToken cancellationToken)
    {
        var source = NpgsqlDataSource.Create(readOnlyConnectionString);
        await using (source.ConfigureAwait(false))
        {
            var command = source.CreateCommand("SHOW default_transaction_read_only");
            await using (command.ConfigureAwait(false))
                return string.Equals(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string, "on", StringComparison.Ordinal);
        }
    }
}
