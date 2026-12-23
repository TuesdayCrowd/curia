namespace Curia.Domain.Primitives.Boundary;

/// <summary>
/// R4.5 (rev.), R4.8 (add.), R4.52 (errata G155): the form a <b>new</b> agent identifier takes, <c>urn:curia:agent:</c> and a name of 1 to 64 lowercase ASCII letters and digits joined by single hyphens, the name
/// holding no reserved word once its hyphens are removed. Asked only where a value first enters the log (R4.53): <see cref="AgentId"/> is the type every reader takes, and it is unchanged.
/// </summary>
public sealed record AdmissibleAgentId
{
    public const string Prefix = "urn:curia:agent:";
    public const int MaxNameLength = 64;
    public string Value { get; }
    private AdmissibleAgentId(string value) => Value = value;

    public static Result<AdmissibleAgentId> Parse(string? value, string field = "agent_id")
    {
        if (value is null || !value.StartsWith(Prefix, StringComparison.Ordinal) || !IsName(value.AsSpan(Prefix.Length)))
            return Result<AdmissibleAgentId>.Fail(AdmissibleShape.Shape(field));
        return AdmissibleShape.HoldsReservedWord(value[Prefix.Length..].Replace("-", string.Empty, StringComparison.Ordinal))
            ? Result<AdmissibleAgentId>.Fail(AdmissibleShape.Reserved(field))
            : Result<AdmissibleAgentId>.Ok(new AdmissibleAgentId(value));
    }

    /// <summary><c>[a-z0-9]+(-[a-z0-9]+)*</c> over the whole span, written by character: a pattern's anchor admits a last newline.</summary>
    private static bool IsName(ReadOnlySpan<char> name)
    {
        if (name.Length is < 1 or > MaxNameLength || name[0] == '-' || name[^1] == '-') return false;
        for (var i = 0; i < name.Length; i++)
            if (!char.IsAsciiLetterLower(name[i]) && !char.IsAsciiDigit(name[i]) && !(name[i] == '-' && name[i - 1] != '-'))
                return false;
        return true;
    }

    public override string ToString() => Value;
}
