using System.Collections.Immutable;
using Curia.Application.Ports;
using Curia.Application.Projections;
using Curia.Canon.Json;
using Curia.Domain;
using Curia.Domain.Acta;

namespace Curia.Application.Credentials;

/// <summary>Where the key a class of acts is checked against comes from.</summary>
public enum ActKeySource
{
    /// <summary>Neither the announced file nor the proven rows hold one.</summary>
    None,

    /// <summary>The first key of the class in the announced file.</summary>
    File,

    /// <summary>The first key of the class the proven rows publish, because the file holds none.</summary>
    Rows,

    /// <summary>The file and the proven rows name different first keys: no act of the class is taken as checked.</summary>
    Differ,
}

/// <summary>One class's choice. <see cref="Kid"/> is the key checked against, the file's where the file holds one.</summary>
public sealed record ActKeyChoice(ActKeySource Source, string Kid, string RowsKid, bool FileHolds)
{
    /// <summary>The key, in the report's words.</summary>
    public string Phrase(string word) => Source switch
    {
        ActKeySource.File => RestoreRepairWording.Fill(RestoreRepairSuspensionWording.KeyOfFile, word, DisplayLiteral.Of(Kid)),
        ActKeySource.Rows => RestoreRepairWording.Fill(RestoreRepairSuspensionWording.KeyOfRows, word, DisplayLiteral.Of(Kid)),
        ActKeySource.None or ActKeySource.Differ => string.Empty,
        _ => throw new InvalidOperationException("an unnamed source"),
    };
}

/// <summary>
/// Errata G163 (third part): the keys a repair checks an operator act, a declaration and a suspension row against. The announced file is the body of <c>GET /v1/log/jwks</c>, saved outside the log, so its
/// first operator key and first declaration key are known where the rows that published them are lost. An older saved body holds neither, and then only what the repair proved is used. No private key is read.
/// </summary>
public sealed class ActKeys
{
    private readonly PublishedKeys _check;
    private readonly PublishedKeys _rows;

    private ActKeys(PublishedKeys check, PublishedKeys rows, ActKeyChoice operatorActs, ActKeyChoice declaration)
    {
        _check = check;
        _rows = rows;
        Operator = operatorActs;
        Declaration = declaration;
    }

    public ActKeyChoice Operator { get; }

    public ActKeyChoice Declaration { get; }

    public ActKeyChoice For(string eventType) => string.Equals(eventType, LifecycleAppendGuard.KeyCompromisedType, StringComparison.Ordinal) ? Declaration : Operator;

    public static ActKeys Of(PublishedKeys? announced, PublishedKeys rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        var fileOperator = announced?.OperatorKeys.Where(k => ClosedJwk.Read(k.Jwk, k.Kid) is not null).OrderBy(k => k.LogIndex).Take(1).ToImmutableArray() ?? [];
        var fileDeclaration = announced?.DeclarationKeys.Where(k => ClosedJwk.Read(k.Jwk, k.Kid) is not null).OrderBy(k => k.LogIndex).Take(1).ToImmutableArray() ?? [];
        var operatorActs = Choose(fileOperator.Select(k => (k.Kid, k.Jwk)).ToList(), rows.OperatorKeys.Take(1).Select(k => (k.Kid, k.Jwk)).ToList());
        var declaration = Choose(fileDeclaration.Select(k => (k.Kid, k.Jwk)).ToList(), rows.DeclarationKeys.Take(1).Select(k => (k.Kid, k.Jwk)).ToList());

        var check = PublishedKeys.OfActs(
            fileDeclaration.IsEmpty ? rows.DeclarationKeys : fileDeclaration,
            fileOperator.IsEmpty ? rows.OperatorKeys : fileOperator);
        return new ActKeys(check, rows, operatorActs, declaration);
    }

    private static ActKeyChoice Choose(List<(string Kid, Curia.Canon.Json.JsonValue.Object Jwk)> file, List<(string Kid, Curia.Canon.Json.JsonValue.Object Jwk)> rows)
    {
        var rowsKid = rows.Count > 0 ? rows[0].Kid : string.Empty;
        if (file.Count == 0) return new ActKeyChoice(rows.Count > 0 ? ActKeySource.Rows : ActKeySource.None, rowsKid, rowsKid, false);
        var same = rows.Count == 0
            || (string.Equals(file[0].Kid, rowsKid, StringComparison.Ordinal)
                && ClosedJwk.Read(file[0].Jwk, file[0].Kid)!.SamePublicKey(ClosedJwk.Read(rows[0].Jwk, rowsKid)!));
        return new ActKeyChoice(same ? ActKeySource.File : ActKeySource.Differ, file[0].Kid, rowsKid, true);
    }

    /// <summary>Whether the row could be checked, and whether it passed. A row the old log honoured is checked already, under the proven key.</summary>
    public ActProof Check(AppendedEvent row, LifecycleVerifier verifier, bool honoured = false)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(verifier);
        var choice = For(row.Event.Type.Value);
        if (choice.Source == ActKeySource.Differ) return ActProof.KeysDiffer;
        if (honoured || verifier.SignatureHolds(row, _check)) return ActProof.Proven;
        return choice.Source == ActKeySource.None ? ActProof.NoKey : ActProof.Unverified;
    }

    /// <summary>Under differing keys, whether either of them signed the row: enough to owe a suspension, never enough to lift one.</summary>
    public bool SignedByEither(AppendedEvent row, LifecycleVerifier verifier)
    {
        ArgumentNullException.ThrowIfNull(verifier);
        return verifier.SignatureHolds(row, _check) || verifier.SignatureHolds(row, _rows);
    }
}
