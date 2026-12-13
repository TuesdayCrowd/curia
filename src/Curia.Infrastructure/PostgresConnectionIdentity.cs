using Npgsql;

namespace Curia.Infrastructure;

/// <summary>
/// Errata G122, R12.24: which database a connection string names, as host, port and database, so a verb that writes can refuse a target that is a source or the Forum's own database without holding an Npgsql type
/// (CS-7). Never carries a user or a password.
/// </summary>
public static class PostgresConnectionIdentity
{
    /// <summary>The identity, case-folded, or <see langword="null"/> when the value is not a connection string.</summary>
    public static string? Of(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return null;
        try
        {
            var b = new NpgsqlConnectionStringBuilder(connectionString);
            var host = string.IsNullOrEmpty(b.Host) ? "localhost" : b.Host;
            return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{host}|{b.Port}|{b.Database}").ToUpperInvariant();
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
