using Curia.Domain.Primitives;

namespace Curia.Api;

/// <summary>
/// R11.142 (errata G115): the operator's published contact, optional. Read from <c>Curia:OperatorContact</c> and then <c>CURIA_OPERATOR_CONTACT</c> once, at start; absent is "nothing published" and the route says so; a
/// value that is not exactly one of the two forms <see cref="OperatorContactForm"/> defines refuses the start, and the refusal quotes no value (a value in a setting may be a secret put in the wrong place). The route
/// serves this singleton and reads no configuration, so no request, header or store decides what it says (R9.93).
/// </summary>
public sealed record OperatorContactSetting(string? Value)
{
    /// <summary>The configuration key, read first.</summary>
    public const string ConfigurationKey = "Curia:OperatorContact";

    /// <summary>The process variable, read when the key is absent.</summary>
    public const string EnvironmentVariable = "CURIA_OPERATOR_CONTACT";

    internal const string ErrorType = "curia/config/operator-contact";

    private const string ErrorTitle = "The operator contact is not one the Forum publishes";

    /// <summary>The refusal's words, one definition the runbook quotes. It names the key, the variable and the two forms and quotes nothing that was supplied.</summary>
    public const string Words =
        "Curia:OperatorContact (or the variable CURIA_OPERATOR_CONTACT) is not a contact this Forum publishes. It is exactly one of mailto: and one address, or https:// and a host with an optional path, in ASCII graphic characters, " +
        "7 to 200 bytes, with no space, no user part, no query and no fragment; an absent setting publishes none. The Forum does not start with any other value, and it does not say which one it was given (R11.142).";

    /// <summary>The setting from its two sources, the key first.</summary>
    public static Result<OperatorContactSetting> Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var text = configuration[ConfigurationKey] ?? Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (text is null) return Result<OperatorContactSetting>.Ok(new OperatorContactSetting((string?)null));
        return OperatorContactForm.Of(text) is null
            ? Result<OperatorContactSetting>.Fail(new Error(ErrorType, ErrorTitle, Words))
            : Result<OperatorContactSetting>.Ok(new OperatorContactSetting(text));
    }
}

/// <summary>R9.93 (errata G115): <c>GET /.well-known/curia-operator/v1</c>, anonymous.</summary>
public static class OperatorContactRoute
{
    /// <summary>The route's path.</summary>
    public const string Path = "/.well-known/curia-operator/v1";

    internal const string NotPublishedType = "curia/operator/contact-not-published";
    internal const string NotPublishedTitle = "This Forum's operator has published no contact";

    internal static IResult Get(HttpContext http, OperatorContactSetting setting)
    {
        if (setting.Value is not { } value)
            return Results.Json(new Problem(NotPublishedType, NotPublishedTitle, null), statusCode: StatusCodes.Status404NotFound);

        http.Response.Headers.CacheControl = "public, max-age=300";
        var form = OperatorContactForm.Of(value) == OperatorContactKind.Mailto ? "mailto" : "https";
        return Results.Ok(new { operator_contact = value, form });
    }
}

/// <summary>R11.142 (errata G115): the one line the Forum writes at start to say whether a contact is published (<c>EventId 7038</c>, Information). It carries no value.</summary>
public sealed partial class OperatorContactStartNote(OperatorContactSetting setting, ILogger<OperatorContactStartNote> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (setting.Value is null) NoneLine.Say(logger);
        else PublishedLine.Say(logger);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static partial class NoneLine
    {
        [LoggerMessage(EventId = 7038, EventName = "OperatorContactNotPublished", Level = LogLevel.Information, Message = "No operator contact is published at this Forum (errata G115, R11.142): /.well-known/curia-operator/v1 answers 404 curia/operator/contact-not-published until the Forum is started with CURIA_OPERATOR_CONTACT.")]
        internal static partial void Say(ILogger logger);
    }

    private static partial class PublishedLine
    {
        [LoggerMessage(EventId = 7038, EventName = "OperatorContactPublished", Level = LogLevel.Information, Message = "An operator contact is published at this Forum (errata G115, R11.142): /.well-known/curia-operator/v1 serves it.")]
        internal static partial void Say(ILogger logger);
    }
}
