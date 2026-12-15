using Npgsql;

namespace Curia.Infrastructure;

/// <summary>
/// Errata F-B2: a wait for a connection that ran out. Thrown only from <see cref="PostgresConnectionOpen.OpenWithWaitAsync"/>, where a <see cref="TimeoutException"/> (bare, or the inner exception of an
/// <see cref="NpgsqlException"/>) can mean one thing: every pooled connection was in use for the whole wait, or the server could not be reached in time. A command's timeout happens after the open and is never this.
/// The driver's exception is its inner exception, so R11.71's predicate and the cause are what they were.
/// </summary>
public sealed class ConnectionWaitException : Exception
{
    public ConnectionWaitException()
    {
    }

    public ConnectionWaitException(string message)
        : base(message)
    {
    }

    public ConnectionWaitException(string message, Exception? inner)
        : base(message, inner)
    {
    }
}

/// <summary>The one way the Forum's stores open a connection, so a wait for one is classified where it happens and not by the driver's wording.</summary>
internal static class PostgresConnectionOpen
{
    public static async ValueTask<NpgsqlConnection> OpenWithWaitAsync(this NpgsqlDataSource dataSource, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        try
        {
            return await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (e is TimeoutException || (e is NpgsqlException && e.InnerException is TimeoutException))
        {
            throw new ConnectionWaitException("A connection was not available in time.", e);
        }
    }
}
