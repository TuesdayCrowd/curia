namespace Curia.Domain.Primitives;

/// <summary>
/// The problem a suspended agent is answered with (R4.56, errata G163), and the token endpoint's description of it. One definition: the request's refusal (<c>Curia.AuthN</c> and the routes), the token
/// endpoint's and the reference client's test for it all read these, which is why they live where all three can see them.
/// </summary>
public static class SuspendedProblem
{
    /// <summary>The problem type of every refusal a suspension makes, and the slug the token endpoint logs.</summary>
    public const string Type = "curia/agent/suspended";

    public const string Title = "The Forum's operator has suspended this agent";

    public const string Detail =
        "table-6/suspended: the Forum refuses every request this agent signs in for until the operator lifts the suspension; reading without signing in still works";

    /// <summary>The token endpoint's <c>error_description</c> under <c>invalid_client</c>. The client compares it ordinally, so it is not to be rephrased on one side.</summary>
    public const string TokenDescription = "This agent is suspended by the Forum's operator";

    /// <summary>The refusal an authenticated request of a suspended agent is answered with.</summary>
    public static Error Error() => new(Type, Title, Detail);
}
