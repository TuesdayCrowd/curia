using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Curia.Domain;
using Curia.Domain.Acta;
using Curia.Domain.Primitives;
using Curia.Infrastructure;
using Npgsql;
using Xunit;

namespace Curia.Api.Tests;

/// <summary>
/// The post's <c>server_ts</c> is one value for every reader (errata X15-3): the receipt, the served post, the <c>events</c> row and the leaf entry agree to the microsecond, and
/// the stored payload holds no second copy of it. The host is <see cref="ConfirmFixture"/>, whose store reads a clock 7 ms after the pipeline's, so the two application clock reads
/// differ by construction and no timing is involved; red on a receipt taken from the pipeline's own read and on a payload that still carries <c>server_ts</c>.
/// </summary>
[SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names carry the requirement IDs they enforce verbatim.")]
[Collection("forum")]
public sealed class OneClockReceiptTests(ConfirmFixture forum) : IClassFixture<ConfirmFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(string Receipt, string Served, DateTimeOffset Row, string PayloadText, string StoredLeafHex, string RecomputedLeafHex)> PostOneAsync(string stem)
    {
        var actor = await AcceptedAnswerScene.EnrolAsync(forum, stem, Ct);
        var sent = await RevisionProbe.SendAsync(forum, actor, actor.Agent.SignQuestion(RevisionProbe.Board(), RevisionProbe.Unrelated(), "About " + RevisionProbe.Unrelated(), forum.Now), cancellationToken: Ct);
        Assert.Equal(201, sent.Status);
        using var receipt = JsonDocument.Parse(sent.Body);
        var receiptTs = receipt.RootElement.GetProperty("server_ts").GetString()!;

        var servedBody = await forum.Client.GetStringAsync(new Uri($"/v1/posts/{sent.PostId}", UriKind.Relative), Ct);
        using var served = JsonDocument.Parse(servedBody);
        var servedTs = served.RootElement.GetProperty("server_ts").GetString()!;

        await using var admin = new NpgsqlConnection(forum.ConnectionString);
        await admin.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT server_ts, payload::text, encode(leaf_hash, 'hex'), aggregate_id FROM events WHERE event_type = 'post.accepted' AND payload->>'post_id' = @id;", admin);
        command.Parameters.AddWithValue("id", sent.PostId!);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct));
        var row = await reader.GetFieldValueAsync<DateTimeOffset>(0, Ct);
        var payloadText = reader.GetString(1);
        var storedLeaf = reader.GetString(2);
        var aggregate = reader.GetString(3);
        await reader.CloseAsync();

        // The leaf entry, recomputed from the row as a reader reads it (the store's own read-back), never the stored column.
        await using var source = NpgsqlDataSource.Create(forum.ConnectionString);
        var store = new PostgresEventStore(source, TimeProvider.System, forum.PermissiveGate());
        var read = (await store.ReadByAggregateAsync(AggregateId.Create(aggregate).Match(v => v, e => throw new InvalidOperationException(e.Type)), Ct)).Match(v => v, e => throw new InvalidOperationException(e.Type));
        var recomputed = LogLeaf.Hash(read.Single(e => e.Event.Type.Value == "post.accepted")).Match(h => Convert.ToHexStringLower([.. h]), e => throw new InvalidOperationException(e.Type));
        return (receiptTs, servedTs, row, payloadText, storedLeaf, recomputed);
    }

    /// <summary>OCR1. The receipt's <c>server_ts</c> is the served post's, character for character, and is the row's instant to the microsecond.</summary>
    [Fact]
    public async Task X15_3_OCR1_TheReceiptServedPostAndRowAgreeToTheMicrosecond()
    {
        var one = await PostOneAsync("ocr1");
        var receiptInstant = DateTimeOffset.Parse(one.Receipt, CultureInfo.InvariantCulture);

        RevisionProbe.Said(
            ["receipt = served: " + one.Served, "receipt = row: " + one.Row.UtcTicks, "receipt carries no digit the column cannot hold: True"],
            ["receipt = served: " + one.Receipt, "receipt = row: " + receiptInstant.UtcTicks, "receipt carries no digit the column cannot hold: " + (receiptInstant.UtcTicks % 10 == 0)]);
    }

    /// <summary>OCR2. The stored payload has no <c>server_ts</c> member (the row's column is the one instant), and the leaf stored with the row is the leaf of the row as a reader reads it.</summary>
    [Fact]
    public async Task X15_3_OCR2_ThePayloadHoldsNoSecondInstantAndTheLeafIsOfTheRow()
    {
        var one = await PostOneAsync("ocr2");
        using var payload = JsonDocument.Parse(one.PayloadText);

        RevisionProbe.Said(
            ["payload has server_ts: False", "stored leaf = leaf of the row: True"],
            ["payload has server_ts: " + payload.RootElement.TryGetProperty("server_ts", out _), "stored leaf = leaf of the row: " + string.Equals(one.StoredLeafHex, one.RecomputedLeafHex, StringComparison.Ordinal)]);
    }
}
