# Semantic Kernel integration

`LiteRtLmSharp.SemanticKernel` is a **separate, optional companion package** that plugs a LiteRtLmSharp
on-device model into [Microsoft Semantic Kernel](https://learn.microsoft.com/semantic-kernel/overview/) as a
standard `IChatCompletionService`, and an embedding model as the `IEmbeddingGenerator` that Semantic Kernel's
vector stores consume (see [Embeddings](embeddings.md#semantic-kernel)).

It is a **thin layer over the [Microsoft.Extensions.AI `IChatClient`](extensions-ai.md)**: it registers the
LiteRtLmSharp `IChatClient` and exposes it to Semantic Kernel through SK's own
[`AsChatCompletionService`](https://learn.microsoft.com/dotnet/api/microsoft.semantickernel.chatcompletion.chatcompletionserviceextensions.aschatcompletionservice)
adapter. So all of Semantic Kernel's chat machinery — message conversion and function calling — flows
through that one chat client, and the underlying model is simultaneously available to
Microsoft Agent Framework and plain MEAI from the same registration.

| Package | Depends on | Target |
|---|---|---|
| `LiteRtLmSharp.SemanticKernel` | `LiteRtLmSharp` + `LiteRtLmSharp.Extensions.AI` (same version) + `Microsoft.SemanticKernel.Abstractions` 1.77.0 + `Microsoft.Extensions.AI` 10.7.0 | `net10.0` |

```xml
<PackageReference Include="LiteRtLmSharp" Version="1.4.0" />
<PackageReference Include="LiteRtLmSharp.runtime.win-x64" Version="1.4.0" />
<PackageReference Include="LiteRtLmSharp.SemanticKernel" Version="1.4.0" />
```

## Quick start

```csharp
using LiteRtLmSharp;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;

// One call is the whole integration: the container loads/owns/disposes the engine and exposes
// the model as an IChatCompletionService (and, underneath, as a Microsoft.Extensions.AI IChatClient).
var builder = Kernel.CreateBuilder();
builder.AddLiteRtChatCompletion(new LiteRtEngineOptions
{
    ModelPath = "gemma-4-E2B-it.litertlm",
    Backend = LiteRtBackend.Cpu,
    MaxNumTokens = 4096,
});
Kernel kernel = builder.Build();

// From here it is ordinary Semantic Kernel.
Console.WriteLine(await kernel.InvokePromptAsync("Write one upbeat sentence about on-device AI."));
```

A service registered from options loads its engine on its first call, so a bad model path or backend fails at that
call. `eager: true` loads the weights at registration and fails there instead. It has no effect when an engine from
equal options, or one you registered, already serves the service. An eager engine that is never resolved lives until
the process ends.

To use an engine you already loaded and will dispose yourself, pass it instead of options:
`builder.AddLiteRtChatCompletion(engine, modelId: "gemma-4-E2B-it")`. Both overloads exist on `IKernelBuilder`
and `IServiceCollection`.

### Register several models

To register several on-device models, or an on-device service next to a cloud one, give each one a `serviceId`:

```csharp
using LiteRtLmSharp;
using LiteRtLmSharp.SemanticKernel;
using Microsoft.SemanticKernel;

var builder = Kernel.CreateBuilder();
builder.AddLiteRtChatCompletion(new LiteRtEngineOptions
{
    ModelPath = "gemma-4-E2B-it.litertlm", MaxNumTokens = 4096, AllowMultipleEngines = true,
}, serviceId: "fast");
builder.AddLiteRtChatCompletion(new LiteRtEngineOptions
{
    ModelPath = "gemma-4-E4B-it.litertlm", MaxNumTokens = 4096, AllowMultipleEngines = true,
}, serviceId: "smart");
Kernel kernel = builder.Build();

// Pick the service per prompt. A prompt with no ServiceId uses the last service registered.
var settings = new LiteRtPromptExecutionSettings { ServiceId = "smart" };
Console.WriteLine(await kernel.InvokePromptAsync("Explain tides in one line.", new KernelArguments(settings)));
```

A `serviceId` works like a key in the Microsoft.Extensions.AI connector: the chat client, and from options its
engine, are registered under it. Service ids with equal options share one engine, and different options load one
engine each, so set `AllowMultipleEngines` on each of them.
[Register several models](extensions-ai.md#register-several-models) compares the two cases and lists the rules for
registering a key again.

Semantic Kernel adds these rules:

- **A service's engine loads when the service first runs.** That includes a prompt with no `ServiceId`, which runs the
  last service registered. Building the kernel or looking up an `IChatCompletionService` loads nothing, but resolving
  a service's `IChatClient` or `LiteRtEngine` does load its engine. To load one ahead of time, pass `eager: true`, as in
  `builder.AddLiteRtChatCompletion(options, serviceId: "smart", eager: true)`.
- **The first `serviceId` is also registered without a key.** When no client or engine is registered without a key,
  the first `serviceId`'s client and, from options, its engine also answer `GetRequiredService<IChatClient>()` and
  `GetRequiredService<LiteRtEngine>()`. A prompt with no `ServiceId` still runs the last service registered. A later
  `AddLiteRtChatClient` or `AddLiteRtChatCompletion` without a key and with a different engine or different options
  then throws `InvalidOperationException`, so register that one first. With equal options, the first `serviceId`'s
  client stays, with its template and stateful settings.
- **What you registered yourself is used.** A `LiteRtEngine` you registered without a key, before these calls, serves
  every `serviceId` from options: the options load no other engine, whatever they say. An `IChatClient` you registered
  under a `serviceId` isn't replaced.

### Chat with history (streaming)

```csharp
IChatCompletionService chat = kernel.GetRequiredService<IChatCompletionService>();
var settings = new LiteRtPromptExecutionSettings { Temperature = 0.8f, MaxTokens = 256 };

var history = new ChatHistory("You are a concise, friendly assistant.");
history.AddUserMessage("Hi! What are you good at?");

var reply = new StringBuilder();
await foreach (var chunk in chat.GetStreamingChatMessageContentsAsync(history, settings, kernel))
{
    Console.Write(chunk.Content);
    reply.Append(chunk.Content);
}
history.AddAssistantMessage(reply.ToString());   // record the turn so the next call sees it
```

### Execution settings

`LiteRtPromptExecutionSettings` carries the sampler/output knobs. Every property is optional; unset values
fall back to the engine/model defaults. The values are stored in `ExtensionData` under the well-known keys
below, so they flow through Semantic Kernel's `PromptExecutionSettings → ChatOptions` conversion to the
chat client — and a plain `PromptExecutionSettings` whose `ExtensionData` holds the same keys (e.g. from a
prompt template's YAML) works equally well.

| Property | Key | Maps to |
|---|---|---|
| `Temperature` | `temperature` | sampler temperature |
| `TopP` | `top_p` | sampler top-p (selects the TopP sampler) |
| `TopK` | `top_k` | sampler top-k |
| `MaxTokens` | `max_tokens` | max output tokens |
| `Seed` | `seed` | sampler seed |
| `EnableThinking` | `enable_thinking` | reasoning mode (see below) |
| `EnableConstrainedDecoding` | `enable_constrained_decoding` | force schema-constrained tool-call arguments ([Function calling](#function-calling)) |
| `NoRepeatNgramSize` | `no_repeat_ngram_size` | ban repeating any n-gram of that size within the reply |
| `SuppressTokens` | `suppress_tokens` | token ids that can never be sampled — an `int[]` (a JSON array works from prompt templates); find ids with `LiteRtEngine.Tokenize` |

### Conversation-options template (per-service)

`LiteRtPromptExecutionSettings` covers the per-request sampler/output knobs, but a few conversation-level
settings have no execution-settings surface: `SystemMessage`, `LoraPath` / `AudioLoraPath`, `StreamToolCalls`,
`VisualTokenBudget`, `FilterThinkingFromKvCache`, `KeepThinkingInContext`, `ExtraContext`,
`SpeculativeDecoding` (and the deprecated `EnableSpeculativeDecoding`), and a
session-default `MaxOutputTokens`.
Pass them once as a `LiteRtConversationOptions` template on the registration and they apply to every call:

```csharp
using LiteRtLmSharp;
using Microsoft.SemanticKernel;

var template = new LiteRtConversationOptions
{
    SystemMessage = "You are a terse, on-device assistant.",
    VisualTokenBudget = 70,          // ~70 tokens per image instead of ~260
};

var builder = Kernel.CreateBuilder();
builder.AddLiteRtChatCompletion(new LiteRtEngineOptions
{
    ModelPath = "gemma-4-E2B-it.litertlm", Backend = LiteRtBackend.Cpu, MaxNumTokens = 4096,
}, optionsTemplate: template);
```

The merge is per-call-wins: anything the request's execution settings supply (sampler, thinking, constrained
decoding, function choice) overrides the template, and the template fills the rest. A `ChatHistory` system
message on the request always wins, and the template's `SystemMessage` is used only when the request carries
none, so there are never two system turns. The template must not carry `History` / `HistoryJson` (history is
per-call); doing so throws at registration. The parameter is available on every `AddLiteRtChatCompletion`
overload, on both `IKernelBuilder` and `IServiceCollection`.

## Design: a stateless connector over a stateful engine

Semantic Kernel's `IChatCompletionService` (and the `IChatClient` underneath) is **stateless**: the caller
passes the full `ChatHistory` on every call. A `LiteRtConversation`, by contrast, is **stateful** — it holds
a KV cache that accumulates across turns.

The connector bridges the two by being **stateless on every call**: it builds a *fresh* conversation each
time, restoring all-but-last messages as [`History`](conversation-state.md) (replayed through prefill) and
sending the final user turn to trigger generation.

```
ChatHistory:  [System, User₁, Assistant₁, User₂]   (what SK hands the connector)
                 └──────── History ────────┘  └ Send ┘
                 (re-prefilled each call)     (generates)
```

This keeps SK's history and the model's KV cache in lockstep (SK owns the history and can edit it), and a
`ChatHistory` system message is restored through that same History path. The cost is an `O(history)` prefill
per turn — fine for typical chats; for very long conversations, drive the native
[`LiteRtConversation`](conversation-state.md) API directly.

Calls are **serialized per engine**, which is the binding's choice (see [Design](extensions-ai.md#design) in
the Extensions.AI guide), and the engine lifecycle is handled by the
[Extensions.AI registration](extensions-ai.md) the connector builds on. Any `LiteRtEngineOptions` you pass to
`AddLiteRtChatCompletion`, including `NumThreads`, the LoRA ranks, and `ActivationDataType` (`Float32` by
default since 1.3.0), flows straight through: engine-level settings are fixed when the engine loads, so they go
in those options rather than in the execution settings.

## Function calling

Set a `FunctionChoiceBehavior` on the execution settings and Semantic Kernel's functions are offered to the
model; when the model calls one, it is auto-invoked and the result fed back so the model answers from it —
the standard SK function-calling experience.

```csharp
using System.ComponentModel;
using Microsoft.SemanticKernel;

// A plugin the model may call.
sealed class WeatherPlugin
{
    [KernelFunction, Description("Gets the current weather for a city.")]
    public string GetWeather([Description("The city.")] string city) => $"22°C and sunny in {city}";
}

kernel.Plugins.AddFromObject(new WeatherPlugin());

var settings = new LiteRtPromptExecutionSettings
{
    FunctionChoiceBehavior = FunctionChoiceBehavior.Auto(),
    EnableConstrainedDecoding = true,   // recommended for small models (see note); off by default
};

var answer = await kernel.InvokePromptAsync(
    "What's the weather in Paris? Use the weather tool.", new KernelArguments(settings));
Console.WriteLine(answer);              // "The weather in Paris is 22°C and sunny."
```

**How it works.** Semantic Kernel's `AsChatCompletionService` adapter passes the kernel's functions to the
chat client as tools but does **not** run the auto-invoke loop itself, so the connector wraps the `IChatClient`
with MEAI's function-invocation middleware (`UseFunctionInvocation`). That wrapping is built into
`AddLiteRtChatCompletion`, so `FunctionChoiceBehavior.Auto()` just works; it is a no-op when a request carries
no functions. Under the hood this is the same bridge the [Microsoft.Extensions.AI integration](extensions-ai.md#function-calling-tools)
exposes (the model's tool calls become `FunctionCallContent`).

**Constrained decoding.** `LiteRtPromptExecutionSettings.EnableConstrainedDecoding = true` makes the model emit
valid, schema-shaped tool-call arguments — recommended for small on-device models. It is off by default and
works on every platform (the linux-x64 restriction of earlier releases is gone with the official LiteRT-LM
v0.16.0 prebuilts, which embed the constraint provider). Tools still work without it; arguments are just not
grammar-constrained.

**Function choice (`FunctionChoiceBehavior`).** `Auto()` (the model decides), `None()` (no functions offered)
and `Required()` (the model must call one) flow through to the chat client's `ChatOptions.ToolMode`. `Required`
is **best-effort** on-device — the connector instructs the model to call a function and narrows the offered set,
but cannot *force* a call the way a cloud API's server-enforced `tool_choice: "required"` does. See
[Tool choice](extensions-ai.md#function-calling-tools) for the per-mode behavior.

## Structured output (`response_format`)

A raw JSON-Schema `JsonElement` under the standard `response_format` execution-settings key is
**enforced during sampling**: SK's adapter converts it into a
Microsoft.Extensions.AI schema `ResponseFormat`, and the connector arms the LlGuidance constraint
provider so the reply is guaranteed to be a conforming JSON document.

```csharp
using JsonDocument schema = JsonDocument.Parse(
    """{"type":"object","properties":{"city":{"type":"string"}},"required":["city"]}""");

var settings = new LiteRtPromptExecutionSettings
{
    MaxTokens = 64,
    ExtensionData = new Dictionary<string, object> { ["response_format"] = schema.RootElement },
};
// result[0].Content parses as JSON conforming to the schema — enforced, not prompted.
```

Supported shapes (verified against a real model): the **raw schema element** shown above works; an
OpenAI-style `{"type":"json_schema","json_schema":{...}}` envelope does **not** (SK forwards the
whole envelope as the schema and the constraint compiler rejects it — the send fails); a plain
`"json_object"` string is JSON *mode*, which is not enforced (prompt-driven only). The same rules
and caveats as the MEAI connector apply — most importantly, **not combinable with function calling
on the same request** (see the [structured output section](extensions-ai.md#structured-output-responseformat)
of the Extensions.AI guide).

## Reasoning (thinking) and the output-token budget

With `EnableThinking = true` the model emits a reasoning trace **before** the answer, and that trace shares
the `MaxTokens` output budget with the answer. So **give thinking models headroom**: with too small a budget
the reasoning can consume it all and the answer comes back **empty**. For example, on gemma-4 the reasoning
for a simple prompt runs ~200 tokens, so `MaxTokens = 200` with thinking on leaves nothing for the answer,
whereas `MaxTokens = 512` works. This affects both blocking and streaming equally — it is a budget effect,
not a connector bug.

A caveat specific to the Semantic Kernel path: SK's `IChatCompletionService` adapter does **not** surface the
reasoning trace or a truncation signal — `kernel.InvokePromptAsync` / `GetChatMessageContentsAsync` return
just the answer text (empty when the reasoning ate the budget). (Token usage, by contrast, *does* flow through —
SK exposes it on the result's metadata; see [Token usage](extensions-ai.md#token-usage).) The underlying
[Microsoft.Extensions.AI `IChatClient`](extensions-ai.md) does surface both: the reasoning as a
`TextReasoningContent` (excluded from `ChatResponse.Text`), and a `ChatResponse.FinishReason` of `Length`
when the answer was truncated. The same registration provides it, so resolve it from the kernel when you need
rich reasoning / truncation handling:

```csharp
using LiteRtLmSharp.Extensions.AI;   // for LiteRtChatOptions
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

IChatClient chatClient = kernel.Services.GetRequiredService<IChatClient>();
ChatResponse response = await chatClient.GetResponseAsync(messages,
    new LiteRtChatOptions { MaxOutputTokens = 512, EnableThinking = true });

string? reasoning = response.Messages.SelectMany(m => m.Contents).OfType<TextReasoningContent>().FirstOrDefault()?.Text;
if (response.FinishReason == ChatFinishReason.Length && string.IsNullOrWhiteSpace(response.Text))
    Console.WriteLine("(no answer — the reasoning consumed the budget; raise MaxOutputTokens)");
```

## Multimodal (image / audio)

On a multimodal model, add an `ImageContent` or `AudioContent` (with inline data) to a chat message — Semantic
Kernel's adapter forwards it to the model as an attachment through the underlying `IChatClient`:

```csharp
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;

byte[] png = File.ReadAllBytes("photo.png");
var history = new ChatHistory();
history.Add(new ChatMessageContent(AuthorRole.User, new ChatMessageContentItemCollection
{
    new TextContent("What is in this image?"),
    new ImageContent(png, "image/png"),
}));

IChatCompletionService chat = kernel.GetRequiredService<IChatCompletionService>();
var reply = await chat.GetChatMessageContentsAsync(history);
```

The engine must have been loaded with the matching modality enabled (`LiteRtEngineOptions.VisionBackend` /
`AudioBackend`) on a multimodal model. Images on earlier turns of the `ChatHistory` are sent too, so the model
can answer about a picture from an earlier turn: with the picture on the first user turn and the question on
the third, the reply named the picture's color (LiteRT-LM v0.20.0, win-x64, CPU, gemma-4 E2B). See [docs/extensions-ai.md](extensions-ai.md#multimodal-image--audio) for the details.

## Scope

- **Function calling** is supported (see [Function calling](#function-calling)) via `FunctionChoiceBehavior`.
- **Multimodal** (image / audio) is supported (see [Multimodal](#multimodal-image--audio)).
- **Text generation** (`ITextGenerationService`) is not provided — Semantic Kernel and the wider .NET AI
  stack are chat-centric; use chat completion.
- **Embeddings**: `AddLiteRtEmbeddingGenerator` registers an `IEmbeddingGenerator<string, Embedding<float>>`
  over an embedding model, keyed when you pass a `serviceId` (see [Embeddings](embeddings.md#semantic-kernel)).
- **Not AOT/trim-clean.** Semantic Kernel itself is not; the core `LiteRtLmSharp` package stays
  AOT/trim-friendly, this companion does not carry that guarantee.

## Sample

A runnable console sample is in [`samples/SemanticKernel`](https://github.com/OrihuelaConde/LiteRtLmSharp/tree/master/samples/SemanticKernel): it builds a kernel with
`AddLiteRtChatCompletion` and demonstrates a prompt function, a streaming prompt, a multi-turn streaming
chat, and function calling (a `[KernelFunction]` plugin) — pass `--interactive` for a chat loop. See its [README](https://github.com/OrihuelaConde/LiteRtLmSharp/blob/master/samples/SemanticKernel/README.md) for how to
run it. The broader Microsoft.Extensions.AI / Agent Framework story is in [docs/extensions-ai.md](extensions-ai.md).
