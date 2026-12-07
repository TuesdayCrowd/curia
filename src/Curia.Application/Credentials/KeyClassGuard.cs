using Curia.Application.Ports;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Primitives;

namespace Curia.Application.Credentials;

/// <summary>
/// R6.76 (errata G104): the guard a key publisher's append carries. The publisher judged R6.66's class rule on a read of the log; its append is conditioned on its own aggregate's version alone, so a rival
/// publisher of the same key in another class (another verb, run at the same time) is invisible to that condition. The store reads every row appended after the read, inside the log's lock and before the INSERT
/// (R6.60), and this guard asks whether any of them publishes this key, by <c>kid</c> or public key, in another class: if so the append is refused with the refusal the first judgement gives for that class
/// (<see cref="KeyClassRule"/>), the very one a sequential run would have said. The read held no row naming the key (else the first judgement refused), so the delta's own first row naming it is the log's first,
/// and R6.66's standing rules, which compare the rows of one key, give the same answer on the delta as on the whole log (KCR3 holds that as a differential). The verdict is never <c>Redecide</c>.
/// </summary>
public static class KeyClassGuard
{
    /// <summary>The guard for a publisher of <paramref name="ourClass"/> whose first judgement was made on <paramref name="read"/>.</summary>
    public static AppendGuard For(IReadOnlyList<AppendedEvent> read, string kid, JsonValue.Object publicJwk, string ourClass)
    {
        ArgumentNullException.ThrowIfNull(read);
        ArgumentNullException.ThrowIfNull(kid);
        ArgumentNullException.ThrowIfNull(publicJwk);
        ArgumentNullException.ThrowIfNull(ourClass);

        return new AppendGuard(
            read.Count == 0 ? EventSequence.Zero : read[^1].Seq,
            delta => KeyClassRule.Refusal(ourClass, PublishedKeys.OfLog(delta).FirstPublishedClass(kid, publicJwk)) is { } refusal
                ? GuardVerdict.Refuse(refusal)
                : GuardVerdict.Proceed);
    }
}
