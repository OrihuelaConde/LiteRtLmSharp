using LiteRtLmSharp;
using Xunit;

namespace LiteRtLmSharp.Tests;

/// <summary>
/// Pure unit tests for the KV overflow guard's arithmetic (<see cref="LiteRtContextGuard"/>) — the
/// thresholds behind <see cref="LiteRtContextOverflowException"/>. No model needed, so these always
/// run in CI. The live end-to-end behavior (a conversation grown to the limit throws instead of
/// reaching the runtime) is covered by <see cref="ContextOverflowModelTests"/>.
/// </summary>
public class ContextOverflowGuardTests
{
    // The full/not-full boundary: full once fewer than MinPrefillReserve entries remain (the
    // executor rejects any prefill below the model's smallest prefill-signature length).
    // LastSendable is the highest count that is still not full; shared by the pre-send hard stop and
    // the public IsContextFull signal so the two can never disagree.
    private const int LastSendable = 4096 - LiteRtContextGuard.MinPrefillReserve;
    private const int FullAt = LastSendable + 1;

    [Theory]
    [InlineData(0, 4096)]            // fresh conversation
    [InlineData(LastSendable, 4096)] // exactly MinPrefillReserve remaining — the budget stage decides, not the hard stop
    public void ThrowIfContextFull_UnderTheCeiling_DoesNotThrow(int used, int limit)
        => LiteRtContextGuard.ThrowIfContextFull(used, limit);

    [Theory]
    [InlineData(FullAt, 4096)]      // one entry short of the reserve — the executor would reject the prefill
    [InlineData(4096 - LiteRtContextGuard.SafetyMargin, 4096)] // where a clamped send lands by construction
    [InlineData(4096, 4096)]        // at the hard limit
    [InlineData(4440, 4096)]        // past the limit
    public void ThrowIfContextFull_AtOrPastTheCeiling_Throws(int used, int limit)
    {
        var ex = Assert.Throws<LiteRtContextOverflowException>(
            () => LiteRtContextGuard.ThrowIfContextFull(used, limit));
        Assert.Equal(used, ex.TokenCount);
        Assert.Equal(limit, ex.MaxNumTokens);
    }

    /// <summary>An unknown limit (engine default, 0) keeps the guard off no matter the count.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ThrowIfContextFull_UnknownLimit_GuardIsOff(int limit)
        => LiteRtContextGuard.ThrowIfContextFull(tokenCount: 999_999, limit);

    /// <summary>The signal and the hard stop share one predicate: IsContextFull true ⇔ the next send throws.</summary>
    [Theory]
    [InlineData(0, 4096, false)]
    [InlineData(LastSendable, 4096, false)]
    [InlineData(FullAt, 4096, true)]
    [InlineData(4096, 4096, true)]
    [InlineData(4440, 4096, true)]
    [InlineData(999_999, 0, false)]   // unknown limit → guard off → never "full"
    public void IsContextFull_MatchesTheHardStopExactly(int used, int limit, bool expected)
    {
        Assert.Equal(expected, LiteRtContextGuard.IsContextFull(used, limit));
        bool threw = Record.Exception(() => LiteRtContextGuard.ThrowIfContextFull(used, limit)) is not null;
        Assert.Equal(expected, threw);
    }

    [Fact]
    public void DecodeBudget_IsRemainingContextMinusInputAndMargin()
        => Assert.Equal(
            4096 - 3000 - 500 - LiteRtContextGuard.SafetyMargin,
            LiteRtContextGuard.DecodeBudget(tokenCount: 3000, maxNumTokens: 4096, inputTokens: 500));

    [Fact]
    public void DecodeBudget_OfExactlyOneToken_IsAllowed()
        // input 128 plans as exactly one full work group; remaining = input + margin + 1 → budget 1.
        => Assert.Equal(1, LiteRtContextGuard.DecodeBudget(
            tokenCount: 4096 - (128 + LiteRtContextGuard.SafetyMargin + 1), maxNumTokens: 4096, inputTokens: 128));

    /// <summary>The executor plans prefill in fixed work groups: a partial chunk still debits a
    /// whole signature length. An input above one work group with fewer than two work groups remaining
    /// passes the flat token count but not the plan — the guard must reject it (typed) before the native
    /// layer rejects it (raw). The exact live repro: 180 input tokens against 200 remaining entries.</summary>
    [Theory]
    [InlineData(4096 - 200, 4096, 180)]  // plan = 2×128 = 256 > 200 remaining, flat budget would pass (4 left)
    [InlineData(4096 - 255, 4096, 130)]  // plan = 256 > 255 remaining
    public void DecodeBudget_PlanExceedsRemainingWorkGroups_Throws(int used, int limit, int input)
        => Assert.Throws<LiteRtContextOverflowException>(
            () => LiteRtContextGuard.DecodeBudget(used, limit, input));

    [Fact]
    public void DecodeBudget_PlanFitsExactly_IsAllowed()
        // 130 input plans as 256; 300 remaining holds it, and the flat budget stays positive.
        => Assert.Equal(300 - 130 - LiteRtContextGuard.SafetyMargin,
            LiteRtContextGuard.DecodeBudget(tokenCount: 4096 - 300, maxNumTokens: 4096, inputTokens: 130));

    /// <summary>A limit below the minimum prefill work group can never accept any send: the rejection
    /// must say so instead of the nonsensical "holds 0 tokens against MaxNumTokens = N" phrasing.</summary>
    [Fact]
    public void ThrowIfContextFull_LimitBelowMinimumWorkGroup_NamesTheRealProblem()
    {
        var ex = Assert.Throws<LiteRtContextOverflowException>(
            () => LiteRtContextGuard.ThrowIfContextFull(tokenCount: 0, maxNumTokens: 100));
        Assert.Contains("minimum prefill work group", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>The message fits the cache but leaves no room to decode → reject before native code.
    /// This is the original overflow shape: a fat tool result landing on a nearly-full tool-loop conversation.</summary>
    [Fact]
    public void DecodeBudget_MessageLeavesNoRoomToReply_Throws()
    {
        var ex = Assert.Throws<LiteRtContextOverflowException>(
            () => LiteRtContextGuard.DecodeBudget(tokenCount: 3900, maxNumTokens: 4096, inputTokens: 300));
        Assert.Equal(3900, ex.TokenCount);
        Assert.Equal(4096, ex.MaxNumTokens);
    }

    /// <summary>Boundary: a budget of exactly 0 (input fills the remaining space to the margin) rejects.</summary>
    [Fact]
    public void DecodeBudget_OfZero_Throws()
        => Assert.Throws<LiteRtContextOverflowException>(() => LiteRtContextGuard.DecodeBudget(
            tokenCount: 4096 - (128 + LiteRtContextGuard.SafetyMargin), maxNumTokens: 4096, inputTokens: 128));

    [Theory]
    [InlineData(80, 0, 80)]     // no caller cap → the budget becomes the per-send cap
    [InlineData(80, 64, 64)]    // caller cap fits → honored unchanged
    [InlineData(80, 80, 80)]    // caller cap == budget → honored
    [InlineData(80, 512, 80)]   // caller cap exceeds the budget → clamped
    public void EffectiveOutputCap_TakesTheSmallerOfCallerCapAndBudget(int budget, int callerCap, int expected)
        => Assert.Equal(expected, LiteRtContextGuard.EffectiveOutputCap(budget, callerCap));

    /// <summary>The truncation check behind <see cref="LiteRtConversation.LastReplyReachedContextLimit"/>: the
    /// benchmark's exact decode count must reach the budget; a tokenized count, which is up to 4 tokens short of
    /// what was decoded, must reach the budget less the safety margin, and at least 1, so a budget at or under
    /// the margin does not mark an empty reply as cut.</summary>
    [Theory]
    [InlineData(965, 966, true, false)]
    [InlineData(966, 966, true, true)]
    [InlineData(967, 966, true, true)]
    [InlineData(1, 16, true, false)]       // the floor of 1 applies to tokenized counts only
    [InlineData(1, 17, false, true)]       // budget - 16 = 1
    [InlineData(1, 18, false, false)]      // budget - 16 = 2
    [InlineData(949, 966, false, false)]   // budget - 17
    [InlineData(950, 966, false, true)]    // budget - 16
    [InlineData(966, 966, false, true)]
    [InlineData(0, 16, false, false)]      // a budget at the margin: an empty reply is not cut
    [InlineData(1, 16, false, true)]
    [InlineData(0, 1, false, false)]
    [InlineData(0, 1, true, false)]
    [InlineData(1, 1, true, true)]
    public void ReplyUsedBudget_ComparesTheCountWithTheBudget(int decoded, int budget, bool exact, bool expected)
        => Assert.Equal(expected, LiteRtContextGuard.ReplyUsedBudget(decoded, budget, exact));

    /// <summary>The byte shortcut skips the tokenizer only for a reply that cannot reach the tokenized threshold
    /// (at most one token per UTF-8 byte), and never for one that can.</summary>
    [Theory]
    [InlineData(949, 966, true)]
    [InlineData(950, 966, false)]
    [InlineData(0, 16, true)]
    [InlineData(1, 16, false)]
    [InlineData(0, 17, true)]
    [InlineData(1, 17, false)]
    [InlineData(1, 18, true)]
    [InlineData(2, 18, false)]
    public void TooShortToHaveUsedBudget_MatchesTheTokenizedThreshold(int bytes, int budget, bool expected)
    {
        Assert.Equal(expected, LiteRtContextGuard.TooShortToHaveUsedBudget(bytes, budget));
        // A reply skipped by the shortcut cannot read as cut even if every byte were a token.
        if (expected)
            Assert.False(LiteRtContextGuard.ReplyUsedBudget(bytes, budget, exactCount: false));
    }

    /// <summary>The guard probes raw SendRaw JSON for media on every guarded send, so MessageHasMedia must
    /// tolerate every shape a raw caller can produce — valid JSON with a non-object root included
    /// (JsonElement.TryGetProperty throws InvalidOperationException on those, so the shape needs its own
    /// check, not just the JsonException catch).</summary>
    [Theory]
    [InlineData("[{\"role\":\"user\"}]")]   // array root — the runtime rejects it; the guard still probes it before the native call
    [InlineData("\"just a string\"")]
    [InlineData("42")]
    [InlineData("null")]
    [InlineData("not json at all")]
    [InlineData("")]
    public void MessageHasMedia_ToleratesAnyRawShape(string messageJson)
        => Assert.False(LiteRtConversation.MessageHasMedia(messageJson));
}

/// <summary>
/// End-to-end tests of the KV overflow guard: a conversation driven into its context limit throws
/// <see cref="LiteRtContextOverflowException"/> and the engine stays healthy. Uses its OWN small
/// engine (tiny context) rather than the shared fixture, so it loads/disposes per test.
/// Set LITERTLM_TEST_MODEL to a .litertlm file to run.
/// </summary>
public sealed class ContextOverflowModelTests
{
    // Small enough to fill within a few capped turns. Keep MaxNumTokens at or above the model's
    // largest prefill signature (1024), as LiteRtEngineOptions.MaxNumTokens documents.
    private const int SmallContext = 1024;


    private static LiteRtEngineOptions? SmallContextOptions()
    {
        string? modelPath = Environment.GetEnvironmentVariable("LITERTLM_TEST_MODEL");
        if (string.IsNullOrEmpty(modelPath) || !File.Exists(modelPath))
            return null;
        LiteRtEngine.SetMinLogLevel(3);
        return new LiteRtEngineOptions
        {
            ModelPath = modelPath,
            Backend = LiteRtBackend.Parse(Environment.GetEnvironmentVariable("LITERTLM_TEST_BACKEND") ?? "cpu"),
            MaxNumTokens = SmallContext,
        };
    }

    /// <summary>
    /// Drives a conversation into its context limit with repeated sends. Every send must either
    /// complete with the KV cache still inside the limit (the decode clamp at work) or throw the
    /// overflow exception — never reach the runtime with a send it would reject. Afterwards the engine
    /// must still serve a fresh conversation.
    /// </summary>
    [SkippableFact]
    public void Send_GrowsToTheContextLimit_ThrowsInsteadOfCrashing()
    {
        LiteRtEngineOptions? options = SmallContextOptions();
        Skip.If(options is null, "Set LITERTLM_TEST_MODEL to a .litertlm file to run.");

        using var engine = LiteRtEngine.Load(options);
        LiteRtContextOverflowException? overflow = null;
        bool fullSignaled = false;
        // A per-turn output cap keeps each send fast; the guard still clamps the LAST turns below it
        // as the remaining context shrinks under 64.
        using (var conv = engine.CreateConversation(new LiteRtConversationOptions { MaxOutputTokens = 64 }))
        {
            // 20 capped turns are far more than the small context can hold; the guard must fire first.
            for (int i = 0; i < 20 && overflow is null; i++)
            {
                // Raw stdout, not ITestOutputHelper: xunit's buffered output dies with the host if the
                // native layer crashes — this line is the last-known-state marker in the CI log (an
                // intermittent testhost crash was seen here on CI win-x64, 2026-07-17).
                Console.WriteLine($"[overflow-guard] turn {i}: TokenCount={conv.TokenCount} IsContextFull={fullSignaled}");
                try
                {
                    conv.Send("Tell me more about the sea and its many storied voyages.");
                    Assert.True(conv.TokenCount <= SmallContext,
                        $"KV cache grew past the limit ({conv.TokenCount} > {SmallContext}) — the decode clamp failed.");
                    // IsContextFull is a same-turn promise: once observed true, the NEXT send must throw.
                    Assert.False(fullSignaled,
                        "IsContextFull was true after the previous send, but this send did not throw.");
                    fullSignaled = conv.IsContextFull;
                    if (fullSignaled)
                    {
                        using LiteRtConversation branch = conv.Clone();
                        Assert.True(branch.IsContextFull, "A clone of a full conversation holds the same tokens.");
                    }
                }
                catch (LiteRtContextOverflowException ex)
                {
                    overflow = ex;
                }
            }
        }

        Assert.NotNull(overflow);
        Assert.Equal(SmallContext, overflow.MaxNumTokens);
        Assert.InRange(overflow.TokenCount, 0, SmallContext);
        // Coherence of the same-turn signal: when the throw was the "context full" path (the ceiling was
        // reached by a previous send), IsContextFull must have said so right after that send — the caller
        // never needs the next-turn exception to learn the conversation is over. (A throw below the
        // ceiling is the "message doesn't fit" path, which is same-call by nature.)
        if (overflow.TokenCount > SmallContext - LiteRtContextGuard.MinPrefillReserve)
            Assert.True(fullSignaled, "The context filled up without IsContextFull signaling it in the same turn.");

        // The whole point of the guard: the engine (and the process) survive the full conversation.
        using var fresh = engine.CreateConversation(new LiteRtConversationOptions { MaxOutputTokens = 16 });
        LiteRtResponse after = fresh.Send("Reply with one short word: hello");
        Assert.False(string.IsNullOrWhiteSpace(after.Text), "Engine unusable after a guarded overflow.");
    }

    /// <summary>A message whose prefill alone cannot fit the remaining context is rejected before any
    /// native call — the failure mode where even a clamped decode could not have saved the send.</summary>
    [SkippableFact]
    public void Send_MessageBiggerThanTheContext_ThrowsUpFront()
    {
        LiteRtEngineOptions? options = SmallContextOptions();
        Skip.If(options is null, "Set LITERTLM_TEST_MODEL to a .litertlm file to run.");

        using var engine = LiteRtEngine.Load(options);
        using var conv = engine.CreateConversation();

        string oversized = string.Join(" ", Enumerable.Repeat("many words that will not fit", 400));
        var ex = Assert.Throws<LiteRtContextOverflowException>(() => conv.Send(oversized));
        Assert.Equal(SmallContext, ex.MaxNumTokens);
        // Nothing was prefilled: the rejection happened before the native send.
        Assert.Equal(0, conv.TokenCount);
    }

    /// <summary>
    /// The same-turn signal through the Extensions.AI connector: a reply clamped by the KV overflow guard
    /// (the context filled up during the turn) must carry <see cref="ChatFinishReason.Length"/> on the
    /// response that was clamped — the caller learns the conversation is over without waiting for the next
    /// call's <see cref="LiteRtContextOverflowException"/>.
    /// </summary>
    [SkippableFact]
    public async Task ChatClient_ClampedTurn_SignalsLengthInTheSameTurn()
    {
        LiteRtEngineOptions? options = SmallContextOptions();
        Skip.If(options is null, "Set LITERTLM_TEST_MODEL to a .litertlm file to run.");

        using var engine = LiteRtEngine.Load(options);
        using var client = new LiteRtLmSharp.Extensions.AI.LiteRtChatClient(engine);

        // A prompt the model will not finish on its own (an open-ended "count and do not stop" is answered
        // with "1" by the Gemma 4 E2B bundle rebuilt in December 2026), with a caller cap far above the context: the
        // guard's clamp — not the model, not the caller — is what ends the reply.
        Microsoft.Extensions.AI.ChatResponse response = await client.GetResponseAsync(
            [new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User,
                "Write the numbers from 1 to 2000, one number per line. Write every number; do not summarize or skip any.")],
            new Microsoft.Extensions.AI.ChatOptions { MaxOutputTokens = 4096 });

        long total = response.Usage?.TotalTokenCount ?? 0;
        Skip.If(total < SmallContext - LiteRtContextGuard.SafetyMargin,
            $"The model stopped on its own at {total} tokens — no clamp happened, nothing to observe.");
        Assert.Equal(Microsoft.Extensions.AI.ChatFinishReason.Length, response.FinishReason);
    }

    /// <summary>
    /// A "message doesn't fit" rejection happens BEFORE any native work, so in the stateful mode it must
    /// NOT evict the live conversation: the thread stays resumable and a shorter message on the same
    /// ConversationId succeeds. (Only the terminal "context is full" rejection evicts.) The same rejection of a
    /// request without a ConversationId, blocking or streaming, leaves no conversation in the store: the caller
    /// never received its id.
    /// </summary>
    [SkippableFact]
    public async Task StatefulThread_SurvivesAMessageThatDoesNotFit()
    {
        LiteRtEngineOptions? options = SmallContextOptions();
        Skip.If(options is null, "Set LITERTLM_TEST_MODEL to a .litertlm file to run.");

        using var engine = LiteRtEngine.Load(options);
        using var client = new LiteRtLmSharp.Extensions.AI.LiteRtChatClient(
            engine, statefulConversations: new LiteRtLmSharp.Extensions.AI.LiteRtStatefulConversationOptions());

        string oversized = string.Join(" ", Enumerable.Repeat("many words that will not fit", 400));
        var chatOptions = new Microsoft.Extensions.AI.ChatOptions { MaxOutputTokens = 16 };

        // Oversized first message of a new conversation, blocking and streaming: rejected up front, and the
        // conversation the request created is not kept.
        await Assert.ThrowsAsync<LiteRtContextOverflowException>(() => client.GetResponseAsync(
            [new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User, oversized)], chatOptions));
        Assert.Equal(0, client.Store!.Count);
        await Assert.ThrowsAsync<LiteRtContextOverflowException>(async () =>
        {
            await foreach (Microsoft.Extensions.AI.ChatResponseUpdate _ in client.GetStreamingResponseAsync(
                [new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User, oversized)], chatOptions))
            {
            }
        });
        Assert.Equal(0, client.Store!.Count);

        Microsoft.Extensions.AI.ChatResponse first = await client.GetResponseAsync(
            [new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User, "Reply with one short word: hello")],
            chatOptions);
        Assert.NotNull(first.ConversationId);

        // Oversized continuation: rejected up front, conversation untouched.
        chatOptions.ConversationId = first.ConversationId;
        await Assert.ThrowsAsync<LiteRtContextOverflowException>(() => client.GetResponseAsync(
            [new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User, oversized)], chatOptions));

        // The SAME id must still be live: a shorter message continues the thread.
        Microsoft.Extensions.AI.ChatResponse retry = await client.GetResponseAsync(
            [new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User, "Reply with one short word: bye")],
            chatOptions);
        Assert.Equal(first.ConversationId, retry.ConversationId);
        Assert.False(string.IsNullOrWhiteSpace(retry.Text), "The preserved thread did not answer.");
    }

    /// <summary>
    /// A "context is full" rejection is terminal in the stateful mode: the checkpoint would be just as full, so
    /// the client evicts the conversation instead of rolling it back, and resuming the id says why.
    /// </summary>
    [SkippableFact]
    public async Task StatefulThread_IsEvictedByAContextFullRejection()
    {
        LiteRtEngineOptions? options = SmallContextOptions();
        Skip.If(options is null, "Set LITERTLM_TEST_MODEL to a .litertlm file to run.");

        using var engine = LiteRtEngine.Load(options);
        using var client = new LiteRtLmSharp.Extensions.AI.LiteRtChatClient(
            engine, statefulConversations: new LiteRtLmSharp.Extensions.AI.LiteRtStatefulConversationOptions());

        Microsoft.Extensions.AI.ChatResponse clamped = await client.GetResponseAsync(
            [new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User,
                "Write the numbers from 1 to 2000, one number per line. Write every number; do not summarize or skip any.")],
            new Microsoft.Extensions.AI.ChatOptions { MaxOutputTokens = 4096 });
        long total = clamped.Usage?.TotalTokenCount ?? 0;
        Skip.If(total < SmallContext - LiteRtContextGuard.SafetyMargin,
            $"The model stopped on its own at {total} tokens — no clamp happened, nothing to observe.");
        Assert.Equal(Microsoft.Extensions.AI.ChatFinishReason.Length, clamped.FinishReason);

        var next = new Microsoft.Extensions.AI.ChatOptions { MaxOutputTokens = 16, ConversationId = clamped.ConversationId };
        Microsoft.Extensions.AI.ChatMessage[] hello = [new(Microsoft.Extensions.AI.ChatRole.User, "Reply with one short word: hello")];
        await Assert.ThrowsAsync<LiteRtContextOverflowException>(() => client.GetResponseAsync(hello, next));

        var gone = await Assert.ThrowsAsync<ArgumentException>(() => client.GetResponseAsync(hello, next));
        Assert.Contains("context is full", gone.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The guard must measure tool-results sends too (the exact path that motivated the guard): a fat tool
    /// result that cannot fit is rejected up front — proving the native render handles the tool role —
    /// and the conversation survives to take the real (small) result afterwards.
    /// </summary>
    [SkippableFact]
    public void SendToolResults_TooFatToFit_ThrowsUpFrontAndConversationSurvives()
    {
        LiteRtEngineOptions? options = SmallContextOptions();
        Skip.If(options is null, "Set LITERTLM_TEST_MODEL to a .litertlm file to run.");

        using var engine = LiteRtEngine.Load(options);
        using var conv = engine.CreateConversation(new LiteRtConversationOptions
        {
            SystemMessage = "Use tools when needed.",
            MaxOutputTokens = 64,
            Tools =
            [
                new LiteRtTool("get_current_weather", "Get the current weather for a city.",
                    """{"type":"object","properties":{"location":{"type":"string"}},"required":["location"]}"""),
            ],
        });

        LiteRtResponse response = conv.Send("What's the weather in Tokyo?");
        Skip.If(!response.IsToolCall, "The model did not call the tool — nothing to continue.");
        int afterCall = conv.TokenCount;

        string fat = string.Join(" ", Enumerable.Repeat("many detailed weather observations follow here", 300));
        var ex = Assert.Throws<LiteRtContextOverflowException>(() => conv.SendToolResults(
            [new LiteRtToolResult("get_current_weather", $"{{\"report\":\"{fat}\"}}")]));
        // Rejected before native: nothing was prefilled and the tool-results render was measurable.
        Assert.Equal(afterCall, conv.TokenCount);

        LiteRtResponse after = conv.SendToolResults(
            [new LiteRtToolResult("get_current_weather", """{"temp":15}""")]);
        Assert.False(string.IsNullOrWhiteSpace(after.Text), "The conversation did not survive the rejection.");
    }
}
