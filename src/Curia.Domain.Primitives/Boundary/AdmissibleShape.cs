namespace Curia.Domain.Primitives.Boundary;

/// <summary>
/// R4.52, R4.54 (errata G155): what <see cref="AdmissibleAgentId"/> and <see cref="AdmissibleKid"/> share. The two problem types, their titles, and R4.8 (add.)'s reserved words.
/// A refusal names the field and never the value, its length or a part.
/// </summary>
public static class AdmissibleShape
{
    public const string ShapeType = "curia/enroll/identifier-shape";
    public const string ReservedType = "curia/enroll/name-reserved";

    private static readonly string[] ReservedWords = ["admin", "official", "curia", "system", "moderator", "root", "staff", "security", "operator"];

    /// <summary>Whether <paramref name="text"/>, already stripped of its separators, contains a reserved word in any case.</summary>
    internal static bool HoldsReservedWord(string text) => ReservedWords.Any(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));

    internal static Error Shape(string field) => new(ShapeType, "The identifier is not of a shape this Forum admits", "field=" + field);

    internal static Error Reserved(string field) => new(ReservedType, "The identifier holds a reserved word", "field=" + field);
}
