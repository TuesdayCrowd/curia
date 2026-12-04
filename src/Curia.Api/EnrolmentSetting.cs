using Curia.Domain.Primitives;

namespace Curia.Api;

/// <summary>
/// R11.128 (errata G95): whether this Forum's enrolment is open. Read from <c>Curia:Enrolment</c> and then <c>CURIA_ENROLMENT</c> once, at start, as exactly <c>closed</c> or <c>open</c>; absent is <c>closed</c>; any other value,
/// whitespace, another case, <c>true</c>, <c>1</c> and the empty string included, refuses the start. The setting is a singleton resolved eagerly beside <see cref="PublicOrigin"/>, so a bad value stops the start before a store or a key
/// is read, and nothing a request carries decides it (R7.37): opening is the operator's act and a restart makes it a visible one.
/// </summary>
public sealed record EnrolmentSetting(bool IsOpen)
{
    /// <summary>The configuration key, read first.</summary>
    public const string ConfigurationKey = "Curia:Enrolment";

    /// <summary>The process variable, read when the key is absent.</summary>
    public const string EnvironmentVariable = "CURIA_ENROLMENT";

    internal const string ErrorType = "curia/config/enrolment-setting";

    private const string ErrorTitle = "The enrolment setting is not one the Forum reads";

    /// <summary>
    /// The refusal's words, one definition: the hosting runbook quotes this text (DPK-style probe). It names the key, the variable and the two values and quotes nothing that was supplied, because a value in a
    /// setting may be a secret put in the wrong place (R11.109 carves out only a value its grammar cannot hold a secret in).
    /// </summary>
    public const string Words =
        "Curia:Enrolment (or the variable CURIA_ENROLMENT) is not a value this Forum reads. It is exactly closed or open, in lower case and with nothing around it, and an absent setting is closed. " +
        "The Forum does not start with any other value, and it does not say which one it was given (R11.128).";

    /// <summary>The setting from its two sources, the key first; an absent setting is closed and a value that is neither of the two is the refusal.</summary>
    public static Result<EnrolmentSetting> Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var text = configuration[ConfigurationKey] ?? Environment.GetEnvironmentVariable(EnvironmentVariable);
        return text switch
        {
            null => Result<EnrolmentSetting>.Ok(new EnrolmentSetting(false)),
            "closed" => Result<EnrolmentSetting>.Ok(new EnrolmentSetting(false)),
            "open" => Result<EnrolmentSetting>.Ok(new EnrolmentSetting(true)),
            _ => Result<EnrolmentSetting>.Fail(new Error(ErrorType, ErrorTitle, Words)),
        };
    }
}
