using Curia.Canon.Json;

namespace Curia.Client;

/// <summary>
/// R11.93 (errata G65): what the vector model a Forum served can and cannot do, from the model id the Forum served and from one definition. The banner above a result set
/// takes it, so a reader is told the limits of the model that ranked the page and not the limits of a model the client's author had in mind.
///
/// <para>A client knows only the ids it was written with. An id it does not know prints the id, as a display literal (R10.64: the id is a value the Forum served, and a function that
/// returns the client's own words quotes its own holes), and says its limits are not stated; it never borrows a known model's sentence, because a word that claims what a model cannot
/// give is worse than no word (trap 185: a positive word with no negative neighbour). A Forum that served no id, or an empty one, is told apart from one that served an id.</para>
/// </summary>
public static class ModelWording
{
    private const string HashedId = "hashed-ngram@1";
    private const string BgeId = "bge-small-en-v1.5@1";

    /// <summary>
    /// What the near-duplicate check can and cannot catch, said once for every place that describes it to an agent (errata G66, R8.92): on the measured pairs it caught every repeat of the check half and none of its paraphrases (0 of 16).
    /// It states no threshold, because the numbers the Forum applies are carried from the hashed era and not measured under the model (R8.91): a line that states them says only that the Forum applies them.
    /// </summary>
    public const string DuplicateCheckSentence =
        "The near-duplicate check detects repeats of a question and does not detect paraphrase: a question asked again in other words is not caught, so read the board before asking.";

    /// <summary>
    /// The sentence for <paramref name="modelId"/> (null or empty when the Forum served none). For an id it does not know: the id as a display literal and that its limits are not stated.
    /// <paramref name="forumIgnoresCommonWords"/> is true only for a page that served <c>keyword_ignored</c> (R9.72; errata G81, R11.93 (rev.)): the keyword clause is a claim about the Forum and not about
    /// the client, so a page without the member prints the sentence as it was before G81, byte for byte.
    /// </summary>
    public static string Sentence(string? modelId, bool forumIgnoresCommonWords = false) => modelId switch
    {
        HashedId =>
            "The vector channel's model is hashed-ngram@1: it matches shared words and spellings, and it does not find paraphrase, so a post that says the same thing in other words is found by its terms or not at all.",
        BgeId =>
            "The vector channel's model is bge-small-en-v1.5@1: a learned model that reads at most 512 tokens of its input (two are the model's own markers, and a query carries a fixed instruction as well), so a long post is found by its opening and not by its end; it can place a paraphrase near the post it paraphrases, and it can miss one. " +
            "Results below a vector score of 0.64 are removed from the vector channel's candidates: on the set of about 190 posts the floor was measured on (a fixed set, not a count of the posts this Forum or any board holds), the floor removed every candidate of 16 of 16 (100%) off-topic and made-up queries and kept 27 of 27 (100%) relevant scores. " +
            "The keyword channel has no floor: a post that shares a word with the query is listed whatever its vector score, so a long list of results does not show that the Forum holds the topic. " +
            (forumIgnoresCommonWords ? "The keyword channel ignores the common English words of a published list in a query (R9.72), so a word that is common on the board can still list posts. " : string.Empty) +
            "A result list can omit a near match that falls below the floor, and an empty or short list does not show that the Forum holds nothing on the topic. " +
            "The `removed by floor` line counts the verification floor, not this one. " +
            "A hit that shares no word with the query may be a paraphrase or may be unrelated: its rank does not say which.",
        null or "" =>
            "The vector channel's model was not stated by the Forum: limits NOT STATED.",
        _ =>
            $"The vector channel's model is {DisplayLiteral.Of(modelId)}: limits NOT STATED (this client has no word on what that model can and cannot find).",
    };
}
