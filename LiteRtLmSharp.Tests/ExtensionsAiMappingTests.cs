using System.Reflection;
using System.Text.Json;
using LiteRtLmSharp.Extensions.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace LiteRtLmSharp.Tests;

/// <summary>
/// Model-free unit tests for the Microsoft.Extensions.AI (IChatClient) connector's pure mapping logic:
/// ChatMessage list → stateless conversation split, and ChatOptions → LiteRtConversationOptions. Run in CI
/// with no native binaries or model; model-backed behavior is in <see cref="ExtensionsAiModelTests"/>.
/// </summary>
public class ExtensionsAiMappingTests
{
    [Fact]
    public void Split_EmptyList_Throws()
    {
        Assert.Throws<ArgumentException>(() => LiteRtChatMapping.Split(new List<ChatMessage>()));
    }

    [Fact]
    public void Split_LastNotUser_Throws()
    {
        var msgs = new List<ChatMessage> { new(ChatRole.User, "hi"), new(ChatRole.Assistant, "hello") };
        Assert.Throws<ArgumentException>(() => LiteRtChatMapping.Split(msgs));
    }

    [Fact]
    public void Split_MapsRolesAndExtractsFinalUserText()
    {
        var msgs = new List<ChatMessage>
        {
            new(ChatRole.System, "sys"),
            new(ChatRole.User, "first"),
            new(ChatRole.Assistant, "ans"),
            new(ChatRole.User, "second"),
        };

        (IReadOnlyList<LiteRtMessage> history, LiteRtChatMapping.SendTrigger trigger) = LiteRtChatMapping.Split(msgs);

        Assert.False(trigger.IsToolResults);
        Assert.Equal("second", trigger.UserText);
        Assert.Equal(3, history.Count);
        Assert.Equal(LiteRtMessageRole.System, history[0].Role);
        Assert.Equal("sys", history[0].Text);
        Assert.Equal(LiteRtMessageRole.User, history[1].Role);
        Assert.Equal(LiteRtMessageRole.Model, history[2].Role);
        Assert.Equal("ans", history[2].Text);
    }

    [Fact]
    public void ToConversationOptions_NoHistoryNoOptions_ReturnsNull()
    {
        Assert.Null(LiteRtChatMapping.ToConversationOptions([], null));
    }

    [Fact]
    public void ToConversationOptions_MapsSampler_AndDoesNotCarryMaxTokens()
    {
        var opts = new ChatOptions { Temperature = 0.3f, TopP = 0.8f, TopK = 20, MaxOutputTokens = 128 };

        LiteRtConversationOptions? conv = LiteRtChatMapping.ToConversationOptions([], opts);

        Assert.NotNull(conv);
        // MaxOutputTokens is a MEAI per-request option and maps to the per-send cap (ToSendOptions), not the
        // conversation-level session config — so the conversation options never carry it.
        Assert.Equal(0, conv!.MaxOutputTokens);
        Assert.NotNull(conv.Sampler);
        Assert.Equal(LiteRtSamplerType.TopP, conv.Sampler!.Strategy);
        Assert.Equal(0.3f, conv.Sampler.Temperature, 3);
        Assert.Equal(0.8f, conv.Sampler.TopP, 3);
        Assert.Equal(20, conv.Sampler.TopK);
    }

    [Fact]
    public void ToConversationOptions_OnlyMaxTokens_ReturnsNull()
    {
        // With no history/sampler/thinking/tools/constrained set, an output cap alone no longer forces a
        // conversation config: the cap rides the per-send options instead, so a plain conversation is created.
        Assert.Null(LiteRtChatMapping.ToConversationOptions([], new ChatOptions { MaxOutputTokens = 256 }));
    }

    [Fact]
    public void ToSendOptions_MapsMaxOutputTokens()
    {
        LiteRtSendOptions? send = LiteRtChatMapping.ToSendOptions(new ChatOptions { MaxOutputTokens = 128 });
        Assert.NotNull(send);
        Assert.Equal(128, send!.MaxOutputTokens);
    }

    [Fact]
    public void ToSendOptions_NoMaxTokens_ReturnsNull()
    {
        Assert.Null(LiteRtChatMapping.ToSendOptions(null));
        Assert.Null(LiteRtChatMapping.ToSendOptions(new ChatOptions()));
        Assert.Null(LiteRtChatMapping.ToSendOptions(new ChatOptions { Temperature = 0.5f }));
    }

    [Fact]
    public void ToConversationOptions_ReadsEnableThinkingFromAdditionalProperties()
    {
        var opts = new ChatOptions { AdditionalProperties = new AdditionalPropertiesDictionary { ["enable_thinking"] = true } };

        LiteRtConversationOptions? conv = LiteRtChatMapping.ToConversationOptions([], opts);

        Assert.NotNull(conv);
        Assert.True(conv!.EnableThinking);
    }

    // ─────────────────────── DI registration ───────────────────────
    // Inspects the registered descriptors only — never builds the provider or loads a model (the lazy engine
    // factory is not invoked), so it runs model-free in CI. The bogus path is only read if the engine loads.

    [Fact]
    public void AddLiteRtChatClient_FromOptions_RegistersOneEngineAndClient_Idempotently()
    {
        var options = new LiteRtEngineOptions { ModelPath = "does-not-exist.litertlm" };

        var services = new ServiceCollection();
        services.AddLiteRtChatClient(options);
        services.AddLiteRtChatClient(options);   // second call must not add a second engine/client

        Assert.Single(services, d => d.ServiceType == typeof(LiteRtEngine));
        Assert.Single(services, d => d.ServiceType == typeof(IChatClient));
    }

    [Fact]
    public void AddLiteRtChatClient_FromEqualOptions_IsANoOp_EvenWithDistinctListInstances()
    {
        // Records compare list members by reference; the registration compares the LoRA ranks by value.
        var first = new LiteRtEngineOptions { ModelPath = "does-not-exist.litertlm", SupportedLoraRanks = [8, 16] };
        var second = new LiteRtEngineOptions { ModelPath = "does-not-exist.litertlm", SupportedLoraRanks = [8, 16] };

        var services = new ServiceCollection();
        services.AddLiteRtChatClient(first);
        services.AddLiteRtChatClient(second);

        Assert.Single(services, d => d.ServiceType == typeof(LiteRtEngine));
        Assert.Single(services, d => d.ServiceType == typeof(IChatClient));
    }

    [Fact]
    public void AddLiteRtChatClient_FromDifferentOptions_Throws_InsteadOfIgnoringTheSecond()
    {
        var services = new ServiceCollection();
        services.AddLiteRtChatClient(new LiteRtEngineOptions { ModelPath = "a.litertlm" });

        var ex = Assert.Throws<InvalidOperationException>(
            () => services.AddLiteRtChatClient(new LiteRtEngineOptions { ModelPath = "b.litertlm" }));
        Assert.Contains("AddKeyedLiteRtChatClient", ex.Message, StringComparison.Ordinal);
        Assert.Single(services, d => d.ServiceType == typeof(IChatClient));
    }

    [Fact]
    public void AddKeyedLiteRtChatClient_RegistersOneEngineAndClientPerKey()
    {
        var services = new ServiceCollection();
        services.AddKeyedLiteRtChatClient("fast", new LiteRtEngineOptions { ModelPath = "e2b.litertlm", AllowMultipleEngines = true });
        services.AddKeyedLiteRtChatClient("smart", new LiteRtEngineOptions { ModelPath = "e4b.litertlm", AllowMultipleEngines = true });
        services.AddKeyedLiteRtChatClient("fast", new LiteRtEngineOptions { ModelPath = "e2b.litertlm", AllowMultipleEngines = true });   // repeat: no-op

        Assert.Equal(2, services.Count(d => d.ServiceType == typeof(IChatClient) && d.ServiceKey is not null));
        Assert.Equal(2, services.Count(d => d.ServiceType == typeof(LiteRtEngine) && d.ServiceKey is not null));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IChatClient) && d.ServiceKey is null);

        Assert.Throws<InvalidOperationException>(
            () => services.AddKeyedLiteRtChatClient("fast", new LiteRtEngineOptions { ModelPath = "other.litertlm" }));
    }

    // Resolving a client loads its engine, and Load names a missing model path before any native work, so
    // distinct missing paths show which engine each registration reaches without a model.

    [Fact]
    public void AddKeyedLiteRtChatClient_EachKeyResolvesItsOwnEngine()
    {
        var services = new ServiceCollection();
        services.AddKeyedLiteRtChatClient("fast", new LiteRtEngineOptions { ModelPath = "e2b-missing.litertlm", AllowMultipleEngines = true });
        services.AddKeyedLiteRtChatClient("smart", new LiteRtEngineOptions { ModelPath = "e4b-missing.litertlm", AllowMultipleEngines = true });
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Contains("e4b-missing.litertlm",
            Assert.Throws<ArgumentException>(() => provider.GetRequiredKeyedService<IChatClient>("smart")).Message);
        Assert.Contains("e2b-missing.litertlm",
            Assert.Throws<ArgumentException>(() => provider.GetRequiredKeyedService<IChatClient>("fast")).Message);
    }

    [Fact]
    public void ChatClientsFromEqualOptions_ShareTheFirstRegistrationsEngine()
    {
        // The first registration's engine is the app's, so a load through a later key would name the missing path.
        var services = new ServiceCollection();
        services.AddSingleton<LiteRtEngine>(_ => throw new NotSupportedException("the first registration's engine"));
        services.AddLiteRtChatClient(new LiteRtEngineOptions { ModelPath = "shared-missing.litertlm" });
        services.AddKeyedLiteRtChatClient("chat", new LiteRtEngineOptions { ModelPath = "shared-missing.litertlm" });
        services.AddKeyedLiteRtChatClient("translate", new LiteRtEngineOptions { ModelPath = "shared-missing.litertlm" });
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Equal(3, services.Count(d => d.ServiceType == typeof(LiteRtEngine)));
        foreach (string key in new[] { "chat", "translate" })
            Assert.Equal("the first registration's engine",
                Assert.Throws<NotSupportedException>(() => provider.GetRequiredKeyedService<IChatClient>(key)).Message);
    }

    [Fact]
    public void ReplacingARegistration_RegistersAgain_AfterTheClientWasRemoved()
    {
        var services = new ServiceCollection();
        services.AddLiteRtChatClient(new LiteRtEngineOptions { ModelPath = "a.litertlm" });
        services.RemoveAll<IChatClient>();
        services.RemoveAll<LiteRtEngine>();

        services.AddLiteRtChatClient(new LiteRtEngineOptions { ModelPath = "b.litertlm" });

        Assert.Single(services, d => d.ServiceType == typeof(IChatClient));
        Assert.Single(services, d => d.ServiceType == typeof(LiteRtEngine));
    }

    [Fact]
    public async Task ReplacingARegistration_WorksWithEqualOptions_UnderAnotherKey_AndWithoutACycle()
    {
        // Equal options under another key, after everything was removed: a new registration, not an alias of the old.
        var services = new ServiceCollection();
        services.AddLiteRtChatClient(new LiteRtEngineOptions { ModelPath = "o-missing.litertlm" });
        services.RemoveAll<IChatClient>();
        services.RemoveAll<LiteRtEngine>();
        services.AddKeyedLiteRtChatClient("x", new LiteRtEngineOptions { ModelPath = "o-missing.litertlm" });
        using (ServiceProvider provider = services.BuildServiceProvider())
            Assert.Contains("o-missing.litertlm",
                Assert.Throws<ArgumentException>(() => provider.GetRequiredKeyedService<IChatClient>("x")).Message);

        // The key that provided a shared engine is replaced: it loads again, and the sharing key follows it. An alias
        // back to the sharing key would be a cycle, which the container does not detect: its first resolve hangs.
        services = new ServiceCollection();
        services.AddKeyedLiteRtChatClient("a", new LiteRtEngineOptions { ModelPath = "o-missing.litertlm" });
        services.AddKeyedLiteRtChatClient("b", new LiteRtEngineOptions { ModelPath = "o-missing.litertlm" });
        foreach (ServiceDescriptor d in services.Where(d => Equals(d.ServiceKey, "a") && d.ServiceType != typeof(LiteRtChatClientServiceCollectionExtensions.ChatClientRegistration)).ToList())
            services.Remove(d);
        services.AddKeyedLiteRtChatClient("a", new LiteRtEngineOptions { ModelPath = "o-missing.litertlm" });
        using ServiceProvider replaced = services.BuildServiceProvider();
        // WaitAsync throws TimeoutException if resolving the sharing key never returns.
        ArgumentException missing = await Task.Run(
                () => Assert.Throws<ArgumentException>(() => replaced.GetRequiredKeyedService<IChatClient>("b")))
            .WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Contains("o-missing.litertlm", missing.Message);
    }

    [Fact]
    public void AddKeyedLiteRtChatClient_FromOptions_RejectsAnyKey()
        => Assert.Throws<ArgumentException>(() => new ServiceCollection().AddKeyedLiteRtChatClient(
            KeyedService.AnyKey, new LiteRtEngineOptions { ModelPath = "a.litertlm" }));

    [Fact]
    public void AnAliasOfAnInstanceYouOwn_IsNotDisposedByTheContainer()
    {
        // The unkeyed alias of a key whose client is an instance stays an instance, which the container does not own.
        var services = new ServiceCollection();
        var mine = new CountingChatClient();
        services.AddKeyedSingleton<IChatClient>("local", mine);
        services.AddKeyedLiteRtChatClient("local", new LiteRtEngineOptions { ModelPath = "local.litertlm" });
        LiteRtChatClientServiceCollectionExtensions.AliasUnkeyed(services, "local");

        using (ServiceProvider provider = services.BuildServiceProvider())
            Assert.Same(mine, provider.GetRequiredService<IChatClient>());

        Assert.Equal(0, mine.Disposed);
    }

    private sealed class CountingChatClient : IChatClient
    {
        public int Disposed { get; private set; }
        public void Dispose() => Disposed++;
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    [Fact]
    public void AddLiteRtChatClient_AFailedEagerLoad_LeavesTheKeyFree()
    {
        var services = new ServiceCollection();
        Assert.Contains("first-missing.litertlm", Assert.Throws<ArgumentException>(() => services.AddLiteRtChatClient(
            new LiteRtEngineOptions { ModelPath = "first-missing.litertlm" }, eager: true)).Message);
        Assert.Contains("second-missing.litertlm", Assert.Throws<ArgumentException>(() => services.AddKeyedLiteRtChatClient(
            "chat", new LiteRtEngineOptions { ModelPath = "second-missing.litertlm" }, eager: true)).Message);

        // A retry with other options is a new registration, not a conflict with the failed one.
        Assert.Contains("third-missing.litertlm", Assert.Throws<ArgumentException>(() => services.AddLiteRtChatClient(
            new LiteRtEngineOptions { ModelPath = "third-missing.litertlm" }, eager: true)).Message);
        services.AddLiteRtChatClient(new LiteRtEngineOptions { ModelPath = "first-missing.litertlm" });
        services.AddKeyedLiteRtChatClient("chat", new LiteRtEngineOptions { ModelPath = "second-missing.litertlm" });

        Assert.Equal(2, services.Count(d => d.ServiceType == typeof(IChatClient)));
        Assert.Equal(2, services.Count(d => d.ServiceType == typeof(LiteRtEngine)));
    }

    [Fact]
    public void AddKeyedLiteRtChatClient_KeepsAKeyedClientYouRegistered()
    {
        var services = new ServiceCollection();
        services.AddKeyedSingleton<IChatClient>("local", (_, _) => throw new NotSupportedException("the app's own client"));
        services.AddKeyedLiteRtChatClient("local", new LiteRtEngineOptions { ModelPath = "local.litertlm" });
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.Single(services, d => d.ServiceType == typeof(IChatClient) && Equals(d.ServiceKey, "local"));
        Assert.Equal("the app's own client",
            Assert.Throws<NotSupportedException>(() => provider.GetRequiredKeyedService<IChatClient>("local")).Message);
    }

    [Fact]
    public void LiteRtChatOptions_EnableThinking_BacksAdditionalProperty_AndFlowsThroughMapping()
    {
        var options = new LiteRtChatOptions { MaxOutputTokens = 10, EnableThinking = true };
        Assert.True(options.EnableThinking);
        Assert.Equal(true, options.AdditionalProperties?["enable_thinking"]);   // backed by the bag, like SK's ExtensionData

        // It IS a ChatOptions, so the connector reads the knob the same way as a plain ChatOptions.
        LiteRtConversationOptions? conv = LiteRtChatMapping.ToConversationOptions([], options);
        Assert.True(conv!.EnableThinking);

        Assert.False(new LiteRtChatOptions().EnableThinking);   // unset reads false
    }

    // ─────────────────────── Function calling (tools) ───────────────────────

    [Fact]
    public void ToConversationOptions_MapsFunctionToolsToNativeTools()
    {
        AIFunction fn = AIFunctionFactory.Create(
            (string city) => $"sunny in {city}", name: "get_weather", description: "Gets the weather.");
        var opts = new ChatOptions { Tools = [fn] };

        LiteRtConversationOptions? conv = LiteRtChatMapping.ToConversationOptions([], opts);

        Assert.NotNull(conv);
        LiteRtTool tool = Assert.Single(conv!.Tools!);
        Assert.Equal("get_weather", tool.Name);
        Assert.Equal("Gets the weather.", tool.Description);
        using var schema = JsonDocument.Parse(tool.ParametersJson);
        Assert.True(schema.RootElement.GetProperty("properties").TryGetProperty("city", out _));
    }

    [Fact]
    public void ToFunctionCall_ParsesArgumentsAndSynthesizesCallId()
    {
        FunctionCallContent fcc = LiteRtChatMapping.ToFunctionCall(
            new LiteRtToolCall("get_weather", """{"city":"Paris"}"""), index: 2);

        Assert.Equal("get_weather", fcc.Name);
        Assert.Equal("get_weather_2", fcc.CallId);   // synthesized, stable within a response
        Assert.Equal("Paris", fcc.Arguments!["city"]?.ToString());
    }

    [Fact]
    public void Split_ToolEndedList_ProducesToolResultsTriggerAndPreservesCallTurn()
    {
        var messages = new List<ChatMessage>
        {
            new(ChatRole.User, "weather in Paris?"),
            new(ChatRole.Assistant, (IList<AIContent>)[
                new FunctionCallContent("get_weather_0", "get_weather", new Dictionary<string, object?> { ["city"] = "Paris" })]),
            new(ChatRole.Tool, (IList<AIContent>)[new FunctionResultContent("get_weather_0", "sunny")]),
        };

        (IReadOnlyList<LiteRtMessage> history, LiteRtChatMapping.SendTrigger trigger) = LiteRtChatMapping.Split(messages);

        // Ends in a tool message → the trigger returns tool results, not user text.
        Assert.True(trigger.IsToolResults);
        LiteRtToolResult result = Assert.Single(trigger.ToolResults!);
        Assert.Equal("get_weather", result.Name);   // resolved from the call id, not the raw id
        Assert.Equal("\"sunny\"", result.ResultJson); // string result serialized to a JSON value

        // History keeps the user turn and the assistant tool-call turn (so the model sees the dialogue).
        Assert.Equal(2, history.Count);
        Assert.Equal(LiteRtMessageRole.Model, history[1].Role);
        LiteRtToolCall call = Assert.Single(history[1].ToolCalls);
        Assert.Equal("get_weather", call.Name);
        using var args = JsonDocument.Parse(call.ArgumentsJson);
        Assert.Equal("Paris", args.RootElement.GetProperty("city").GetString());
    }

    [Fact]
    public void ToConversationOptions_ReadsConstrainedDecoding()
    {
        AIFunction fn = AIFunctionFactory.Create((string city) => "x", name: "get_weather", description: "d");
        var opts = new LiteRtChatOptions { EnableConstrainedDecoding = true, Tools = [fn] };
        LiteRtConversationOptions? conv = LiteRtChatMapping.ToConversationOptions([], opts);
        Assert.NotNull(conv);
        Assert.True(conv!.EnableConstrainedDecoding);

        // Without tools the flag is not passed on: constrained decoding only serves tool calls.
        IReadOnlyList<LiteRtMessage> history = [LiteRtMessage.User("hi")];
        var noTools = new LiteRtChatOptions { EnableConstrainedDecoding = true };
        Assert.False(LiteRtChatMapping.ToConversationOptions(history, noTools)!.EnableConstrainedDecoding);
    }

    [Fact]
    public void ToFunctionCall_DistinctIndices_ProduceDistinctCallIds()
    {
        FunctionCallContent a = LiteRtChatMapping.ToFunctionCall(new LiteRtToolCall("get_weather", "{}"), 0);
        FunctionCallContent b = LiteRtChatMapping.ToFunctionCall(new LiteRtToolCall("get_weather", "{}"), 1);
        Assert.Equal("get_weather_0", a.CallId);
        Assert.Equal("get_weather_1", b.CallId);
        Assert.NotEqual(a.CallId, b.CallId);
    }

    [Fact]
    public void ToFunctionCall_MalformedArguments_YieldNoArguments()
    {
        FunctionCallContent fcc = LiteRtChatMapping.ToFunctionCall(new LiteRtToolCall("f", "not json"), 0);
        Assert.True(fcc.Arguments is null || fcc.Arguments.Count == 0);
    }

    [Fact]
    public void Split_ToolResult_PlainTextWithBrackets_IsValidJsonAndSerializesWithoutThrowing()
    {
        // A plain-text tool return that happens to start with '{' or '[' must NOT be forwarded as raw JSON
        // (the native tool_response writer validates and would throw) — it becomes a JSON string instead.
        var messages = new List<ChatMessage>
        {
            new(ChatRole.User, "find user bob"),
            new(ChatRole.Assistant, (IList<AIContent>)[
                new FunctionCallContent("find_0", "find_user", new Dictionary<string, object?> { ["name"] = "bob" })]),
            new(ChatRole.Tool, (IList<AIContent>)[new FunctionResultContent("find_0", "{bob} not found")]),
        };

        (_, LiteRtChatMapping.SendTrigger trigger) = LiteRtChatMapping.Split(messages);
        LiteRtToolResult result = Assert.Single(trigger.ToolResults!);

        Assert.Equal("\"{bob} not found\"", result.ResultJson);   // serialized to a JSON string
        using (JsonDocument.Parse(result.ResultJson)) { }          // valid JSON

        // The native tool-results writer uses WriteRawValue (which validates) — must not throw.
        string wire = LiteRtMessage.Serialize([LiteRtMessage.Tool(result)]);
        Assert.Contains("tool_response", wire);
    }

    // ─────────────────────── Tool choice (ChatOptions.ToolMode) ───────────────────────

    [Fact]
    public void ToTools_None_AdvertisesNoTools()
    {
        AIFunction fn = AIFunctionFactory.Create((string city) => "x", name: "get_weather", description: "d");
        // Temperature keeps the conversation options non-null (the output cap now rides the per-send options,
        // so it no longer forces a config); the point of the test is that None advertises no tools.
        var opts = new ChatOptions { Tools = [fn], ToolMode = ChatToolMode.None, Temperature = 0.5f };

        LiteRtConversationOptions? conv = LiteRtChatMapping.ToConversationOptions([], opts);
        Assert.NotNull(conv);
        Assert.Null(conv!.Tools);   // None → the model is given no tools, so it can't call any
    }

    [Fact]
    public void ToTools_RequireSpecific_AdvertisesOnlyThatTool()
    {
        AIFunction weather = AIFunctionFactory.Create((string city) => "x", name: "get_weather", description: "d");
        AIFunction time = AIFunctionFactory.Create(() => "x", name: "get_time", description: "d");
        var opts = new ChatOptions { Tools = [weather, time], ToolMode = ChatToolMode.RequireSpecific("get_weather") };

        LiteRtConversationOptions? conv = LiteRtChatMapping.ToConversationOptions([], opts);
        LiteRtTool tool = Assert.Single(conv!.Tools!);
        Assert.Equal("get_weather", tool.Name);   // only the required tool is offered
    }

    [Fact]
    public void ToTools_RequireAny_AdvertisesAllTools()
    {
        AIFunction weather = AIFunctionFactory.Create((string city) => "x", name: "get_weather", description: "d");
        AIFunction time = AIFunctionFactory.Create(() => "x", name: "get_time", description: "d");
        var opts = new ChatOptions { Tools = [weather, time], ToolMode = ChatToolMode.RequireAny };

        LiteRtConversationOptions? conv = LiteRtChatMapping.ToConversationOptions([], opts);
        Assert.Equal(2, conv!.Tools!.Count);
    }

    [Fact]
    public void WithRequiredToolInstruction_RequireAny_AddsSystemInstruction()
    {
        AIFunction fn = AIFunctionFactory.Create((string city) => "x", name: "get_weather", description: "d");
        var opts = new ChatOptions { Tools = [fn], ToolMode = ChatToolMode.RequireAny };

        IReadOnlyList<LiteRtMessage> history = LiteRtChatMapping.WithRequiredToolInstruction([], opts);
        LiteRtMessage sys = Assert.Single(history);
        Assert.Equal(LiteRtMessageRole.System, sys.Role);
        Assert.Contains("MUST use one of the available tools", sys.Text!);
    }

    [Fact]
    public void WithRequiredToolInstruction_RequireSpecific_NamesTool_AndMergesIntoExistingSystem()
    {
        AIFunction fn = AIFunctionFactory.Create((string city) => "x", name: "get_weather", description: "d");
        var opts = new ChatOptions { Tools = [fn], ToolMode = ChatToolMode.RequireSpecific("get_weather") };
        IReadOnlyList<LiteRtMessage> baseHistory = [LiteRtMessage.System("Be concise."), LiteRtMessage.User("hi")];

        IReadOnlyList<LiteRtMessage> history = LiteRtChatMapping.WithRequiredToolInstruction(baseHistory, opts);

        Assert.Equal(2, history.Count);   // merged into the existing system message, not added as a second one
        Assert.Equal(LiteRtMessageRole.System, history[0].Role);
        Assert.Contains("Be concise.", history[0].Text!);
        Assert.Contains("get_weather", history[0].Text!);
    }

    [Fact]
    public void WithRequiredToolInstruction_AutoAndNone_LeaveHistoryUnchanged()
    {
        AIFunction fn = AIFunctionFactory.Create((string city) => "x", name: "get_weather", description: "d");
        IReadOnlyList<LiteRtMessage> baseHistory = [LiteRtMessage.User("hi")];

        Assert.Same(baseHistory, LiteRtChatMapping.WithRequiredToolInstruction(
            baseHistory, new ChatOptions { Tools = [fn], ToolMode = ChatToolMode.Auto }));
        Assert.Same(baseHistory, LiteRtChatMapping.WithRequiredToolInstruction(
            baseHistory, new ChatOptions { Tools = [fn], ToolMode = ChatToolMode.None }));
    }

    // ─────────────────────── Bool-flag coercion parity ───────────────────────

    [Fact]
    public void AsBool_ToleratesBool_String_AndJsonElement()
    {
        Assert.True(LiteRtChatMapping.AsBool(true));
        Assert.True(LiteRtChatMapping.AsBool("true"));
        using var jbool = JsonDocument.Parse("true");
        Assert.True(LiteRtChatMapping.AsBool(jbool.RootElement));           // JsonElement true
        using var jstr = JsonDocument.Parse("\"true\"");
        Assert.True(LiteRtChatMapping.AsBool(jstr.RootElement));            // JsonElement "true" (string)
        Assert.Null(LiteRtChatMapping.AsBool(123));                        // unrelated → null
    }

    [Fact]
    public void LiteRtChatOptions_EnableThinking_ReadsBackStringAndJsonElement()
    {
        // The getter must agree with the runtime reader (ToConversationOptions) — both go through AsBool now.
        Assert.True(new LiteRtChatOptions { AdditionalProperties = new() { ["enable_thinking"] = "true" } }.EnableThinking);
        using var doc = JsonDocument.Parse("true");
        var opts = new LiteRtChatOptions { AdditionalProperties = new() { ["enable_thinking"] = doc.RootElement } };
        Assert.True(opts.EnableThinking);
        Assert.True(LiteRtChatMapping.ToConversationOptions([], opts)!.EnableThinking);   // runtime reader agrees
    }

    // ─────────────────────── Token usage (ChatResponse.Usage) ───────────────────────

    [Fact]
    public void BuildUsage_NoBenchmark_SetsTotalOnly()
    {
        UsageDetails u = LiteRtChatMapping.BuildUsage(120, benchmark: null);
        Assert.Equal(120L, u.TotalTokenCount!.Value);
        Assert.Null(u.InputTokenCount);    // no split without benchmark
        Assert.Null(u.OutputTokenCount);
    }

    [Fact]
    public void BuildUsage_WithBenchmark_SplitsInputOutput()
    {
        var bench = new LiteRtBenchmarkInfo { LastPrefillTokenCount = 30, LastDecodeTokenCount = 90 };
        UsageDetails u = LiteRtChatMapping.BuildUsage(120, bench);
        Assert.Equal(120L, u.TotalTokenCount!.Value);
        Assert.Equal(30L, u.InputTokenCount!.Value);
        Assert.Equal(90L, u.OutputTokenCount!.Value);
    }

    /// <summary>After a reply with thinking the last prefill turn is the KV-cache refill, so the input count is
    /// the send's own prefill.</summary>
    [Fact]
    public void BuildUsage_WithBenchmark_ReportsTheSendsOwnPrefill()
    {
        var bench = new LiteRtBenchmarkInfo
        {
            LastPrefillTokenCount = 296, LastSendPrefillTokenCount = 43, LastDecodeTokenCount = 966,
        };
        UsageDetails u = LiteRtChatMapping.BuildUsage(339, bench);
        Assert.Equal(43L, u.InputTokenCount!.Value);
        Assert.Equal(966L, u.OutputTokenCount!.Value);
    }

    // ─────────────────────── Streaming chunk → MEAI content mapping ───────────────────────

    [Fact]
    public void ToStreamingTextContent_AnswerDelta_BecomesTextContent()
    {
        AIContent? content = LiteRtChatMapping.ToStreamingTextContent(LiteRtStreamChunk.Answer("hi"));
        TextContent text = Assert.IsType<TextContent>(content);
        Assert.Equal("hi", text.Text);
    }

    [Fact]
    public void ToStreamingTextContent_ThinkingDelta_BecomesReasoningContent()
    {
        AIContent? content = LiteRtChatMapping.ToStreamingTextContent(LiteRtStreamChunk.Thinking("pondering"));
        TextReasoningContent reasoning = Assert.IsType<TextReasoningContent>(content);
        Assert.Equal("pondering", reasoning.Text);
    }

    [Fact]
    public void ToStreamingTextContent_ToolCallChunk_IsIgnored()
    {
        // ToolCall chunks are surfaced separately by the client (FunctionCallContent + finish reason), so the
        // text-content mapper contributes nothing for them.
        var chunk = LiteRtStreamChunk.Tools([new LiteRtToolCall("get_weather", "{}")]);
        Assert.Null(LiteRtChatMapping.ToStreamingTextContent(chunk));
    }

    [Fact]
    public void ToStreamingTextContent_ToolCallDelta_IsIgnored()
    {
        // Defensive: the opt-in v0.14.0 ToolCallDelta progress fragment must never reach the text stream (the
        // connector never enables StreamToolCalls, but if a ToolCallDelta ever appeared it is dropped, not
        // mis-surfaced as answer/reasoning text — an unknown chunk kind can't break streaming).
        LiteRtStreamChunk delta = LiteRtStreamChunk.ToolCallDelta("""{"name":"get_""");
        Assert.Equal(LiteRtStreamChunkKind.ToolCallDelta, delta.Kind);
        Assert.Null(LiteRtChatMapping.ToStreamingTextContent(delta));
    }

    [Fact]
    public void ToStreamingTextContent_EmptyTextDelta_IsIgnored()
    {
        Assert.Null(LiteRtChatMapping.ToStreamingTextContent(default));   // default(chunk) = Answer with empty text
    }

    // ─────────────────────── Multimodal (image / audio) ───────────────────────

    [Fact]
    public void Split_UserMessageWithImageAndAudio_MapsToAttachmentsInOrder()
    {
        var msg = new ChatMessage(ChatRole.User, (IList<AIContent>)
        [
            new TextContent("describe these"),
            new DataContent(new byte[] { 1, 2, 3 }, "image/png"),
            new DataContent(new byte[] { 4, 5 }, "audio/wav"),
        ]);

        (_, LiteRtChatMapping.SendTrigger trigger) = LiteRtChatMapping.Split([msg]);

        Assert.False(trigger.IsToolResults);
        Assert.True(trigger.HasAttachments);
        Assert.Equal("describe these", trigger.UserText);
        Assert.Equal(2, trigger.Attachments!.Count);
        // Content-part order preserved, inline-bytes carrier wired correctly (the source bytes, not a path).
        Assert.Equal(LiteRtAttachmentKind.Image, trigger.Attachments[0].Kind);
        Assert.Equal(new byte[] { 1, 2, 3 }, trigger.Attachments[0].Bytes);
        Assert.Null(trigger.Attachments[0].Path);
        Assert.Equal(LiteRtAttachmentKind.Audio, trigger.Attachments[1].Kind);
        Assert.Equal(new byte[] { 4, 5 }, trigger.Attachments[1].Bytes);
    }

    [Fact]
    public void Split_UserMessageWithFileUri_MapsToFilePathAttachment()
    {
        var uri = new Uri(OperatingSystem.IsWindows() ? "file:///C:/tmp/pic.jpg" : "file:///tmp/pic.jpg");
        var msg = new ChatMessage(ChatRole.User, (IList<AIContent>)
        [
            new TextContent("describe"),
            new UriContent(uri, "image/jpeg"),
        ]);

        (_, LiteRtChatMapping.SendTrigger trigger) = LiteRtChatMapping.Split([msg]);

        LiteRtAttachment att = Assert.Single(trigger.Attachments!);
        Assert.Equal(LiteRtAttachmentKind.Image, att.Kind);
        // The file-carrier branch (ImageFile -> Path), distinct from the inline-bytes branch.
        Assert.Equal(uri.LocalPath, att.Path);
        Assert.Null(att.Bytes);
    }

    [Theory]
    [InlineData("https://example.com/pic.png")]                 // remote URI: unfetchable on-device, skipped
    [InlineData("pic.png", UriKind.Relative)]                   // relative URI: skipped, must not throw
    public void Split_UserMessageWithNonFileUri_SkipsIt(string uri, UriKind kind = UriKind.Absolute)
    {
        var msg = new ChatMessage(ChatRole.User, (IList<AIContent>)
        [
            new TextContent("describe"),
            new UriContent(new Uri(uri, kind), "image/png"),
        ]);

        (_, LiteRtChatMapping.SendTrigger trigger) = LiteRtChatMapping.Split([msg]);
        Assert.False(trigger.HasAttachments);
    }

    [Fact]
    public void Split_UnsupportedDataContent_IsSkipped_ImageSurvives()
    {
        var msg = new ChatMessage(ChatRole.User, (IList<AIContent>)
        [
            new DataContent(new byte[] { 9 }, "application/pdf"),   // not image/audio -> ignored
            new DataContent(new byte[] { 1, 2, 3 }, "image/png"),
        ]);

        (_, LiteRtChatMapping.SendTrigger trigger) = LiteRtChatMapping.Split([msg]);
        LiteRtAttachment att = Assert.Single(trigger.Attachments!);
        Assert.Equal(LiteRtAttachmentKind.Image, att.Kind);
    }

    [Fact]
    public void Split_UserMessageWithoutMedia_HasNoAttachments()
    {
        var msg = new ChatMessage(ChatRole.User, "just text");
        (_, LiteRtChatMapping.SendTrigger trigger) = LiteRtChatMapping.Split([msg]);
        Assert.False(trigger.HasAttachments);
        Assert.Null(trigger.Attachments);
    }

    // ─────────────────────── Conversation-options template (per-client) ───────────────────────
    // The template carries the conversation-level settings MEAI's ChatOptions does not surface; per-call
    // ChatOptions values win where present. All model-free (ToConversationOptions is pure).

    [Fact]
    public void Template_Null_PreservesExistingBehavior_ReturnsNullWhenNothingSet()
    {
        // No template + no options + no history is still the "plain conversation" null (regression guard).
        Assert.Null(LiteRtChatMapping.ToConversationOptions([], null, template: null));
    }

    [Fact]
    public void Template_TemplateOnlyField_ForcesNonNullOptions()
    {
        var template = new LiteRtConversationOptions { StreamToolCalls = true };
        LiteRtConversationOptions? conv = LiteRtChatMapping.ToConversationOptions([], options: null, template);
        Assert.NotNull(conv);
        Assert.True(conv!.StreamToolCalls);
    }

    /// <summary>A template that sets nothing but <see cref="LiteRtConversationOptions.KeepThinkingInContext"/> still
    /// yields conversation options: the mapping returns null only when nothing at all is set.</summary>
    [Fact]
    public void Template_OnlyKeepThinkingInContext_IsNotDropped()
    {
        LiteRtConversationOptions? conv = LiteRtChatMapping.ToConversationOptions(
            [], options: null, new LiteRtConversationOptions { KeepThinkingInContext = true });

        Assert.NotNull(conv);
        Assert.True(conv!.KeepThinkingInContext);
    }

    /// <summary>The same for a template that sets nothing but
    /// <see cref="LiteRtConversationOptions.SpeculativeDecoding"/>.</summary>
    [Fact]
    public void Template_OnlySpeculativeDecoding_IsNotDropped()
    {
        var speculative = new LiteRtSpeculativeDecodingOptions { Mode = LiteRtSpeculativeDecodingMode.Adaptive };
        LiteRtConversationOptions? conv = LiteRtChatMapping.ToConversationOptions(
            [], options: null, new LiteRtConversationOptions { SpeculativeDecoding = speculative });

        Assert.NotNull(conv);
        Assert.Equal(speculative, conv!.SpeculativeDecoding);
    }

    [Fact]
    public void Template_TemplateOnlyFields_AllFlowThrough()
    {
        var template = new LiteRtConversationOptions
        {
            LoraPath = "text.lora",
            AudioLoraPath = "audio.lora",
            StreamToolCalls = true,
            VisualTokenBudget = 128,
            FilterThinkingFromKvCache = true,
            KeepThinkingInContext = true,   // the mapping copies both; CreateConversation rejects the pair
            ExtraContext = """{"user_name":"Alice"}""",
            MaxOutputTokens = 256,   // template's conversation-level output cap = session default
        };

        LiteRtConversationOptions? conv = LiteRtChatMapping.ToConversationOptions([], options: null, template);

        Assert.NotNull(conv);
        Assert.Equal("text.lora", conv!.LoraPath);
        Assert.Equal("audio.lora", conv.AudioLoraPath);
        Assert.True(conv.StreamToolCalls);
        Assert.Equal(128, conv.VisualTokenBudget);
        Assert.True(conv.FilterThinkingFromKvCache);
        Assert.True(conv.KeepThinkingInContext);
        Assert.Equal("""{"user_name":"Alice"}""", conv.ExtraContext);
        Assert.Equal(256, conv.MaxOutputTokens);
    }

    /// <summary>Every conversation setting on the template reaches the conversation except the history, which
    /// is per call. A setting the connector forgot would be ignored on every call without an error.</summary>
    [Fact]
    public void Template_EverySetting_FlowsThrough()
    {
        var template = new LiteRtConversationOptions
        {
            SystemMessage = "Be brief.",
            Sampler = new LiteRtSamplerParams { Strategy = LiteRtSamplerType.TopP, TopK = 3 },
            MaxOutputTokens = 77,
            Tools = [new LiteRtTool("get_time", "Gets the time.", """{"type":"object","properties":{}}""")],
            EnableConstrainedDecoding = true,
            EnableThinking = true,
            ThinkingTokenBudget = 99,
            PromptTemplate = "{{ messages }}",
            ConstraintProvider = LiteRtConstraintProvider.LlGuidance,
            ExtraContext = """{"user_name":"Alice"}""",
            FilterThinkingFromKvCache = true,
            KeepThinkingInContext = true,   // the mapping copies both; CreateConversation rejects the pair
            StreamToolCalls = true,
            VisualTokenBudget = 70,
            LoraPath = "text.lora",
            AudioLoraPath = "audio.lora",
#pragma warning disable CS0618 // the mapping has to copy the deprecated flag too
            EnableSpeculativeDecoding = false,
#pragma warning restore CS0618
            SpeculativeDecoding = new LiteRtSpeculativeDecodingOptions { Lenience = 0.25f },
        };

        LiteRtConversationOptions conv = LiteRtChatMapping.ToConversationOptions([], options: null, template)!;

        foreach (PropertyInfo property in typeof(LiteRtConversationOptions).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.Name is nameof(LiteRtConversationOptions.History) or nameof(LiteRtConversationOptions.HistoryJson))
                continue;
            object? expected = property.GetValue(template);
            object? unset = property.PropertyType.IsValueType && Nullable.GetUnderlyingType(property.PropertyType) is null
                ? Activator.CreateInstance(property.PropertyType) : null;
            Assert.False(Equals(expected, unset), $"Set {property.Name} on the template so this test covers it.");
            Assert.Equal(expected, property.GetValue(conv));
        }
    }

    [Fact]
    public void Template_MaxOutputTokens_IsSessionDefault_PerSendStillFromChatOptions()
    {
        // The template's MaxOutputTokens is the session default on the conversation options; ChatOptions
        // continues to map per-send (ToSendOptions), so the two scopes coexist.
        var template = new LiteRtConversationOptions { MaxOutputTokens = 256 };
        var options = new ChatOptions { MaxOutputTokens = 64 };

        LiteRtConversationOptions? conv = LiteRtChatMapping.ToConversationOptions([], options, template);
        Assert.Equal(256, conv!.MaxOutputTokens);                                 // session default from template
        Assert.Equal(64, LiteRtChatMapping.ToSendOptions(options)!.MaxOutputTokens); // per-send from ChatOptions
    }

    [Fact]
    public void Template_Sampler_PerCallWins_TemplateOtherwise()
    {
        var template = new LiteRtConversationOptions
        {
            Sampler = new LiteRtSamplerParams { Strategy = LiteRtSamplerType.TopP, Temperature = 0.9f, TopK = 5 },
        };

        // No sampler in the request → template's sampler applies.
        LiteRtConversationOptions? fromTemplate = LiteRtChatMapping.ToConversationOptions([], new ChatOptions(), template);
        Assert.Equal(0.9f, fromTemplate!.Sampler!.Temperature, 3);
        Assert.Equal(5, fromTemplate.Sampler.TopK);

        // Request supplies a sampler knob → per-call sampler wins entirely (template sampler is not merged in).
        LiteRtConversationOptions? fromCall = LiteRtChatMapping.ToConversationOptions(
            [], new ChatOptions { Temperature = 0.2f }, template);
        Assert.Equal(0.2f, fromCall!.Sampler!.Temperature, 3);
    }

    [Fact]
    public void Template_EnableThinking_PerCallWins_TemplateOtherwise()
    {
        var template = new LiteRtConversationOptions { EnableThinking = true };

        // No per-call flag → template's true applies.
        Assert.True(LiteRtChatMapping.ToConversationOptions([], new ChatOptions(), template)!.EnableThinking);

        // Per-call false explicitly overrides the template's true.
        var off = new ChatOptions { AdditionalProperties = new() { ["enable_thinking"] = false } };
        Assert.False(LiteRtChatMapping.ToConversationOptions([], off, template)!.EnableThinking);
    }

    [Fact]
    public void Template_EnableConstrainedDecoding_PerCallWins_TemplateOtherwise()
    {
        var template = new LiteRtConversationOptions
        {
            EnableConstrainedDecoding = true,
            Tools = [new LiteRtTool("get_weather", "d", "{\"type\":\"object\",\"properties\":{}}")],
        };

        // No per-call flag → template's true applies (the template carries the tools the flag needs).
        Assert.True(LiteRtChatMapping.ToConversationOptions([], new ChatOptions(), template)!.EnableConstrainedDecoding);

        // Per-call false explicitly overrides the template's true (history keeps the options non-null so the
        // resolved-to-false flag is observable rather than collapsing to a plain conversation).
        IReadOnlyList<LiteRtMessage> history = [LiteRtMessage.User("hi")];
        var off = new ChatOptions { AdditionalProperties = new() { ["enable_constrained_decoding"] = false } };
        Assert.False(LiteRtChatMapping.ToConversationOptions(history, off, template)!.EnableConstrainedDecoding);
    }

    [Fact]
    public void Template_Tools_UsedWhenRequestHasNone_PerCallWinsWhenPresent()
    {
        LiteRtTool templateTool = new("template_tool", "d", LiteRtTool.NoParameters);
        var template = new LiteRtConversationOptions { Tools = [templateTool] };

        // Request carries no tools → template's tools apply.
        LiteRtConversationOptions? fromTemplate = LiteRtChatMapping.ToConversationOptions([], new ChatOptions(), template);
        Assert.Equal("template_tool", Assert.Single(fromTemplate!.Tools!).Name);

        // Request carries tools → per-call tools win (template tools are not merged in).
        AIFunction fn = AIFunctionFactory.Create((string city) => "x", name: "get_weather", description: "d");
        LiteRtConversationOptions? fromCall = LiteRtChatMapping.ToConversationOptions(
            [], new ChatOptions { Tools = [fn] }, template);
        Assert.Equal("get_weather", Assert.Single(fromCall!.Tools!).Name);
    }

    [Fact]
    public void Template_Tools_NoneMode_DoesNotFallBackToTemplate()
    {
        // A request that carries tools but sets ToolMode.None advertises NO tools — it must not fall back to
        // the template's tools (None means "the model gets nothing to call").
        LiteRtTool templateTool = new("template_tool", "d", LiteRtTool.NoParameters);
        var template = new LiteRtConversationOptions { Tools = [templateTool] };
        AIFunction fn = AIFunctionFactory.Create((string city) => "x", name: "get_weather", description: "d");
        var opts = new ChatOptions { Tools = [fn], ToolMode = ChatToolMode.None };

        LiteRtConversationOptions? conv = LiteRtChatMapping.ToConversationOptions([], opts, template);
        Assert.Null(conv?.Tools);   // no tools advertised (whether the options collapse to null or carry null Tools)
    }

    [Fact]
    public void Template_SystemMessage_AppliedWhenRequestHasNoSystemTurn()
    {
        var template = new LiteRtConversationOptions { SystemMessage = "You are terse." };
        IReadOnlyList<LiteRtMessage> historyNoSystem = [LiteRtMessage.User("hi")];

        LiteRtConversationOptions? conv = LiteRtChatMapping.ToConversationOptions(historyNoSystem, new ChatOptions(), template);
        Assert.Equal("You are terse.", conv!.SystemMessage);
    }

    [Fact]
    public void Template_SystemMessage_SuppressedWhenRequestCarriesSystemTurn_NoDoubleSystem()
    {
        // The client folds a request system message into history as a leading System turn. When one is present,
        // the template's SystemMessage must NOT also be sent (never two system turns).
        var template = new LiteRtConversationOptions { SystemMessage = "You are terse." };
        IReadOnlyList<LiteRtMessage> historyWithSystem = [LiteRtMessage.System("Be a pirate."), LiteRtMessage.User("hi")];

        LiteRtConversationOptions? conv = LiteRtChatMapping.ToConversationOptions(historyWithSystem, new ChatOptions(), template);

        Assert.Null(conv!.SystemMessage);   // template SystemMessage dropped — the request's system turn wins
        // The request's system message survives in history (the single system turn).
        Assert.Equal(LiteRtMessageRole.System, conv.History![0].Role);
        Assert.Equal("Be a pirate.", conv.History[0].Text);
    }

    // ─────────────────────── Template validation ───────────────────────

    [Fact]
    public void ValidateTemplate_Null_Ok()
    {
        LiteRtChatMapping.ValidateTemplate(null);   // no throw
    }

    [Fact]
    public void ValidateTemplate_WithHistory_Throws()
    {
        var template = new LiteRtConversationOptions { History = [LiteRtMessage.User("nope")] };
        ArgumentException ex = Assert.Throws<ArgumentException>(() => LiteRtChatMapping.ValidateTemplate(template));
        Assert.Contains("History", ex.Message);
    }

    [Fact]
    public void ValidateTemplate_WithHistoryJson_Throws()
    {
        var template = new LiteRtConversationOptions { HistoryJson = "[]" };
        Assert.Throws<ArgumentException>(() => LiteRtChatMapping.ValidateTemplate(template));
    }

    // ─────────────────────── DI registration with a template ───────────────────────

    [Fact]
    public void AddLiteRtChatClient_FromOptions_WithTemplate_RegistersClient()
    {
        var options = new LiteRtEngineOptions { ModelPath = "does-not-exist.litertlm" };
        var template = new LiteRtConversationOptions { SystemMessage = "You are terse." };

        var services = new ServiceCollection();
        services.AddLiteRtChatClient(options, optionsTemplate: template);   // lazy engine; never loaded here

        Assert.Single(services, d => d.ServiceType == typeof(LiteRtEngine));
        Assert.Single(services, d => d.ServiceType == typeof(IChatClient));
    }

    [Fact]
    public void AddLiteRtChatClient_FromOptions_BadTemplate_ThrowsAtRegistration()
    {
        var options = new LiteRtEngineOptions { ModelPath = "does-not-exist.litertlm" };
        var badTemplate = new LiteRtConversationOptions { HistoryJson = "[]" };

        var services = new ServiceCollection();
        Assert.Throws<ArgumentException>(() => services.AddLiteRtChatClient(options, optionsTemplate: badTemplate));
    }

    // ─────────────────────── ToolCallDelta surfacing (opt-in via template) ───────────────────────

    [Fact]
    public void ToToolCallDeltaUpdate_ToolCallDelta_SurfacedUnderAdditionalPropertyKey()
    {
        LiteRtStreamChunk delta = LiteRtStreamChunk.ToolCallDelta("""{"name":"get_""");
        ChatResponseUpdate? update = LiteRtChatMapping.ToToolCallDeltaUpdate(delta, modelId: "m");

        Assert.NotNull(update);
        Assert.Empty(update!.Contents);   // content-less: the fragment is not answer/reasoning text
        Assert.Equal("m", update.ModelId);
        Assert.True(update.AdditionalProperties!.TryGetValue(LiteRtChatMapping.ToolCallDeltaKey, out object? raw));
        Assert.Equal("""{"name":"get_""", raw);
    }

    [Fact]
    public void ToToolCallDeltaUpdate_OtherKinds_ReturnNull()
    {
        // Answer / Thinking / ToolCall chunks (and an empty delta) contribute no tool-call-delta update — the
        // surfacing is exclusive to a non-empty ToolCallDelta, so it stays invisible unless StreamToolCalls is on.
        Assert.Null(LiteRtChatMapping.ToToolCallDeltaUpdate(LiteRtStreamChunk.Answer("hi"), "m"));
        Assert.Null(LiteRtChatMapping.ToToolCallDeltaUpdate(LiteRtStreamChunk.Thinking("t"), "m"));
        Assert.Null(LiteRtChatMapping.ToToolCallDeltaUpdate(LiteRtStreamChunk.Tools([new LiteRtToolCall("f", "{}")]), "m"));
        Assert.Null(LiteRtChatMapping.ToToolCallDeltaUpdate(LiteRtStreamChunk.ToolCallDelta(""), "m"));
    }
}
