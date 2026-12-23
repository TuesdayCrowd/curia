namespace Curia.Domain.Primitives.Boundary;

/// <summary>
/// R4.54 (errata G155): the form a <b>new</b> <c>kid</c> takes, <c>[A-Za-z0-9][A-Za-z0-9._-]{0,79}</c>, holding no reserved word once <c>.</c>, <c>_</c> and <c>-</c> are removed, in any case. A kid is printed to readers
/// inside the signature verdict line. Asked only where a value first enters the log (R4.53): <see cref="Kid"/> is the type every reader takes, and it is unchanged.
/// </summary>
public sealed record AdmissibleKid
{
    public const int MaxLength = 80;
    public string Value { get; }
    private AdmissibleKid(string value) => Value = value;

    public static Result<AdmissibleKid> Parse(string? value, string field = "kid")
    {
        if (value is null || value.Length is < 1 or > MaxLength || !char.IsAsciiLetterOrDigit(value[0])
            || value.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')))
            return Result<AdmissibleKid>.Fail(AdmissibleShape.Shape(field));
        var joined = value.Replace(".", string.Empty, StringComparison.Ordinal).Replace("_", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal);
        return AdmissibleShape.HoldsReservedWord(joined)
            ? Result<AdmissibleKid>.Fail(AdmissibleShape.Reserved(field))
            : Result<AdmissibleKid>.Ok(new AdmissibleKid(value));
    }

    public override string ToString() => Value;
}
