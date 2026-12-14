using System.Collections.Immutable;
using Curia.Application.Credentials;

namespace Curia.Application.Projections;

/// <summary>One obligation of a repair's file as the audit reads it: its label, its type and subject, why it is owed, whether it is moot, whether the content decision found it done, and the kid of the lost operator key its re-issue waits on (its <c>after</c> names a key-publication obligation the repair's own fates produced, done by content, whose published row holds a position in its class), or null.</summary>
public sealed record ReconcilableObligation(string Label, string Type, string Subject, string Why, bool Moot, bool Done, string? KeyKid = null);

/// <summary>A skipped row named by the obligation that explains it.</summary>
public sealed record ExplainedRow(SkippedRow Row, string By);

/// <summary>What <see cref="AuditReconciliation.Reconcile"/> found: the rows an obligation explains, and the rows nothing explains.</summary>
public sealed record Reconciled(ImmutableArray<ExplainedRow> Superseded, ImmutableArray<ExplainedRow> Orphaned, ImmutableArray<SkippedRow> Remaining);

/// <summary>
/// Errata G126, R6.79: which skipped rows of a repaired log a repair's own record explains. Pure: the content decision (<c>done</c>) is made by the caller, by the one function
/// <c>restore-obligations</c> uses. A skipped row is <b>superseded</b> iff its predicate is <c>act-broken-link</c>, or is <c>act-key-unpublished</c> and its own signing kid is the kid of the key the obligation waits on, and a done, non-moot obligation of the same type names the row's aggregate as its subject,
/// each such obligation explaining at most one row. It is <b>orphaned</b> iff its predicate is the lifecycle's <c>broken-link</c>, its type is an agent-signed one, and a <c>KeptNotHonoured</c> obligation names its
/// aggregate, open or done (the row is inert either way), each such obligation explaining at most one row. Every other skipped row, and every row beyond a bound, remains a finding.
/// </summary>
public static class AuditReconciliation
{
    private const string ActBrokenLink = OperatorActPredicates.BrokenLink;
    private const string ActKeyUnpublished = OperatorActPredicates.KeyUnpublished;
    private const string LifecycleBrokenLink = LifecyclePredicates.BrokenLink;
    private const string KeptNotHonoured = nameof(RowFateKind.KeptNotHonoured);

    public static Reconciled Reconcile(IReadOnlyList<SkippedRow> skipped, IReadOnlyList<ReconcilableObligation> obligations, Func<SkippedRow, string?>? signingKidOf = null)
    {
        ArgumentNullException.ThrowIfNull(skipped);
        ArgumentNullException.ThrowIfNull(obligations);
        var used = new HashSet<string>(StringComparer.Ordinal);
        var superseded = ImmutableArray.CreateBuilder<ExplainedRow>();
        var orphaned = ImmutableArray.CreateBuilder<ExplainedRow>();
        var remaining = ImmutableArray.CreateBuilder<SkippedRow>();
        foreach (var row in skipped)
        {
            ReconcilableObligation? by = null;
            var bucket = superseded;
            var brokenLink = string.Equals(row.Predicate, ActBrokenLink, StringComparison.Ordinal);
            if (brokenLink || string.Equals(row.Predicate, ActKeyUnpublished, StringComparison.Ordinal))
            {
                // act-key-unpublished is the same inert row when the operator key's own row was lost after the act's position: only an obligation that itself waits on the key's publication explains it.
                by = obligations.FirstOrDefault(o => !used.Contains(o.Label) && o.Done && !o.Moot && o.Why != KeptNotHonoured && (brokenLink || (o.KeyKid is { } keyKid && string.Equals(signingKidOf?.Invoke(row), keyKid, StringComparison.Ordinal)))
                    && string.Equals(o.Type, row.Type, StringComparison.Ordinal) && string.Equals(o.Subject, row.Aggregate, StringComparison.Ordinal));
            }
            else if (string.Equals(row.Predicate, LifecycleBrokenLink, StringComparison.Ordinal) && ObligationOwners.Of(row.Type) == ObligationOwner.Agent)
            {
                bucket = orphaned;
                by = obligations.FirstOrDefault(o => !used.Contains(o.Label) && o.Why == KeptNotHonoured && string.Equals(o.Subject, row.Aggregate, StringComparison.Ordinal));
            }

            if (by is null)
            {
                remaining.Add(row);
                continue;
            }

            used.Add(by.Label);
            bucket.Add(new ExplainedRow(row, by.Label));
        }

        return new Reconciled(superseded.ToImmutable(), orphaned.ToImmutable(), remaining.ToImmutable());
    }
}
