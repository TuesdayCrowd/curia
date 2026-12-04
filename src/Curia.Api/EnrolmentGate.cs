using Microsoft.Extensions.Hosting;

namespace Curia.Api;

/// <summary>
/// R7.37 (errata G95): the marker an endpoint carries when the closure is its. It is metadata on the endpoint, beside <see cref="ServingSurface"/>, and the gate reads it from the endpoint the router chose; it matches no path, so
/// every spelling the router accepts for the endpoint reaches the same decision (a gate that matched a path would be bypassed by each spelling its rule did not name).
/// </summary>
internal sealed record EnrolmentClosure;

/// <summary>Attaches the <see cref="EnrolmentClosure"/> marker to a route at its registration.</summary>
public static class EnrolmentGateExtensions
{
    /// <summary>Marks an endpoint as one the Forum refuses while its enrolment is closed (R7.37): the two that act, <c>POST /v1/agents</c> and <c>GET /v1/enroll/nonce</c>, and nothing else.</summary>
    public static TBuilder ClosedUnlessOpen<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.WithMetadata(new EnrolmentClosure());
    }
}

/// <summary>
/// R7.37 (errata G95, D126): while enrolment is closed, a request that reached a marked endpoint is answered <c>403</c> <c>curia/enrol/closed</c> with a null detail, before anything is read: not the body, a header, a
/// credential, the nonce store, the key store or the log. It is registered after <c>UseBodyBound</c> (an oversize declared body is <c>413</c>, as the body bound says) and before the body is read, after routing (the endpoint is
/// known), and inside the store-fault handler and the status-code pages. A wrong method reaches the router's generic <c>405</c> endpoint, which carries no marker, and is the router's <c>405</c> closed or open.
/// The setting is a resolved singleton, never read from configuration or the environment here (ENR12).
/// </summary>
internal static class EnrolmentGate
{
    internal const string Type = "curia/enrol/closed";
    internal const string Title = "Enrolment is closed at this Forum";

    internal static IApplicationBuilder UseEnrolmentGate(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var setting = app.ApplicationServices.GetRequiredService<EnrolmentSetting>();
        app.Use((context, next) => Invoke(context, next, setting));
        return app;
    }

    /// <summary>Not async: the decision is made from the endpoint's metadata and the setting alone, and the refusal writes its own body.</summary>
    internal static Task Invoke(HttpContext context, Func<Task> next, EnrolmentSetting setting) =>
        !setting.IsOpen && context.GetEndpoint()?.Metadata.GetMetadata<EnrolmentClosure>() is not null ? Refuse(context) : next();

    private static Task Refuse(HttpContext context) =>
        Results.Json(new Problem(Type, Title, null), statusCode: StatusCodes.Status403Forbidden).ExecuteAsync(context);
}

/// <summary>
/// R11.128 (errata G95): the one line the Forum writes at start to say which state its enrolment is in (<c>EventId 7037</c>): Information when closed, Warning when open, because an open window is the exception and a
/// journal must show it. It carries no value but the state.
/// </summary>
public sealed partial class EnrolmentStartNote(EnrolmentSetting setting, ILogger<EnrolmentStartNote> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (setting.IsOpen) OpenLine.Say(logger);
        else ClosedLine.Say(logger);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static partial class ClosedLine
    {
        [LoggerMessage(EventId = 7037, EventName = "EnrolmentClosed", Level = LogLevel.Information, Message = "Enrolment is closed at this Forum (errata G95, R11.128): every enrolment and nonce request is refused 403 curia/enrol/closed until the Forum is started with CURIA_ENROLMENT=open.")]
        internal static partial void Say(ILogger logger);
    }

    private static partial class OpenLine
    {
        [LoggerMessage(EventId = 7037, EventName = "EnrolmentOpen", Level = LogLevel.Warning, Message = "Enrolment is open at this Forum: any caller that reaches the route may enrol (errata G95, R11.128). It is open until the Forum is restarted without CURIA_ENROLMENT=open.")]
        internal static partial void Say(ILogger logger);
    }
}
