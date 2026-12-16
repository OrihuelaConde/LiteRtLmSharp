using System.Text.Json;
using LiteRtLmSharp;
using LiteRtLmSharp.Native;
using Xunit;
using Xunit.Abstractions;

namespace LiteRtLmSharp.Tests;

public class NativeInteropTests
{
    /// <summary>
    /// Proves the native LiteRtLm library resolves and a C ABI function is callable.
    /// This validates the whole P/Invoke + native-resolution path without needing a model.
    /// </summary>
    [Fact]
    public void NativeLibrary_Loads_And_LogLevelCallSucceeds()
    {
        // Will throw DllNotFoundException / EntryPointNotFoundException if interop is broken.
        var ex = Record.Exception(() => LiteRtEngine.SetMinLogLevel(3));
        Assert.Null(ex);
    }

    [Fact]
    public void Load_WithMissingModel_Throws()
    {
        var options = new LiteRtEngineOptions { ModelPath = "does-not-exist.litertlm" };
        Assert.Throws<ArgumentException>(() => LiteRtEngine.Load(options));
    }
}

/// <summary>
/// Pure unit tests for the multimodal user-message JSON builder
/// (<see cref="LiteRtJson.UserMessage(string, System.Collections.Generic.IReadOnlyList{LiteRtAttachment})"/>),
/// which backs the attachment <c>Send</c> overloads. No model needed, so these always run in CI and
/// pin the exact content-part wire format the native parser expects (verified against
/// <c>runtime/conversation/model_data_processor/data_utils.cc</c>): text part first, then each
/// attachment as <c>{"type":"image"|"audio","blob":&lt;base64&gt;}</c> or <c>{… ,"path":…}</c>, in order.
/// </summary>
/// <summary>Model-free guards on the small value types (validation that must hold at 1.0 — loosening
/// later is safe, tightening later is breaking, so these pin the accepted domain).</summary>
public class ApiGuardsTests
{
    [Fact]
    public void SamplerParams_RejectsInvalidValues()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new LiteRtSamplerParams { TopK = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new LiteRtSamplerParams { TopK = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new LiteRtSamplerParams { TopP = float.NaN });
        Assert.Throws<ArgumentOutOfRangeException>(() => new LiteRtSamplerParams { TopP = 1.5f });
        Assert.Throws<ArgumentOutOfRangeException>(() => new LiteRtSamplerParams { Temperature = float.NaN });
        Assert.Throws<ArgumentOutOfRangeException>(() => new LiteRtSamplerParams { Temperature = -0.1f });
    }

    [Fact]
    public void SamplerParams_DefaultsMatchTheOfficialBindings()
    {
        // TOP_P / 40 / 0.95 / 1.0 / seed 0 — the exact fill values of Google's python binding
        // (litert-lm 0.13.1 utils._sampler_config_to_params) and Kotlin's SamplerConfig seed default.
        var p = new LiteRtSamplerParams();
        Assert.Equal(LiteRtSamplerType.TopP, p.Strategy);
        Assert.Equal(40, p.TopK);
        Assert.Equal(0.95f, p.TopP, 3);
        Assert.Equal(1.0f, p.Temperature, 3);
        Assert.Equal(0, p.Seed);
    }

    [Fact]
    public void BackendParse_NormalizesWhitespaceForCustomValues()
    {
        Assert.Equal(LiteRtBackend.Parse("xpu"), LiteRtBackend.Parse(" xpu "));
        Assert.Equal(LiteRtBackend.Cpu, LiteRtBackend.Parse(" CPU "));
        Assert.Equal("xpu", LiteRtBackend.Parse(" xpu ").Value);
    }

    [Fact]
    public void CacheDirectory_RejectsReservedTokenPrefix()
    {
        Assert.Throws<ArgumentException>(() => LiteRtCache.Directory(":memory"));
        Assert.Throws<ArgumentException>(() => LiteRtCache.Directory(":nocache"));
        Assert.Throws<ArgumentException>(() => LiteRtCache.Directory(":future-token"));
    }

    [Fact]
    public void Attachment_RejectsEmptyBytes()
    {
        Assert.Throws<ArgumentException>(() => LiteRtAttachment.Image(ReadOnlySpan<byte>.Empty));
        Assert.Throws<ArgumentException>(() => LiteRtAttachment.Audio(ReadOnlySpan<byte>.Empty));
    }

    [Fact]
    public void EngineOptions_ThreadCounts_RejectNonPositive()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new LiteRtEngineOptions { NumThreads = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new LiteRtEngineOptions { NumThreads = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new LiteRtEngineOptions { AudioNumThreads = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new LiteRtEngineOptions { AudioNumThreads = -2 });
        // null (default) and positive values are accepted.
        Assert.Null(new LiteRtEngineOptions().NumThreads);
        Assert.Equal(4, new LiteRtEngineOptions { NumThreads = 4 }.NumThreads);
    }

    [Fact]
    public void EngineOptions_LoraRanks_RejectNonPositive()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new LiteRtEngineOptions { LoraRank = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new LiteRtEngineOptions { LoraRank = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new LiteRtEngineOptions { AudioLoraRank = 0 });
        Assert.Equal(16, new LiteRtEngineOptions { LoraRank = 16 }.LoraRank);
    }

    [Fact]
    public void EngineOptions_SupportedLoraRanks_RejectEmptyOrNonPositive()
    {
        // Empty list is meaningless (the native setter returns failure on it) — rejected explicitly.
        Assert.Throws<ArgumentException>(() => new LiteRtEngineOptions { SupportedLoraRanks = [] });
        Assert.Throws<ArgumentException>(() => new LiteRtEngineOptions { SupportedAudioLoraRanks = [] });
        // Any non-positive element is rejected.
        Assert.Throws<ArgumentOutOfRangeException>(() => new LiteRtEngineOptions { SupportedLoraRanks = [4, 0, 16] });
        Assert.Throws<ArgumentOutOfRangeException>(() => new LiteRtEngineOptions { SupportedLoraRanks = [-1] });
        // A valid, positive, non-empty list is accepted; null is the default.
        Assert.Null(new LiteRtEngineOptions().SupportedLoraRanks);
        Assert.Equal([4, 16], new LiteRtEngineOptions { SupportedLoraRanks = [4, 16] }.SupportedLoraRanks!);
    }

    [Fact]
    public void SamplerType_KeepsUnspecifiedMember_ForPublicCompat()
    {
        // The PUBLIC enum keeps "unspecified" at 0 (removing it would be a breaking change); the binding sends
        // no sampler parameters for it, so the engine's default sampler applies.
        Assert.Equal(0, (int)LiteRtSamplerType.Unspecified);
        Assert.Equal(LiteRtSamplerType.Unspecified, default(LiteRtSamplerType));
    }

    [Fact]
    public void SendOptions_MaxOutputTokens_DefaultsToInheritZero()
    {
        // 0 (default) = inherit the conversation-level cap; a positive value is a per-send override.
        Assert.Equal(0, new LiteRtSendOptions().MaxOutputTokens);
        Assert.Equal(64, new LiteRtSendOptions { MaxOutputTokens = 64 }.MaxOutputTokens);
    }

    [Fact]
    public void EngineOptions_DefaultToFloat32Activations()
    {
        // The runtime's GPU default (F16) corrupts structured output; the binding asks for F32 unless the
        // caller opts into F16 or hands the choice back to the runtime with null.
        Assert.Equal(LiteRtActivationDataType.Float32, new LiteRtEngineOptions().ActivationDataType);
        Assert.Null(new LiteRtEngineOptions { ActivationDataType = null }.ActivationDataType);
    }
}

/// <summary>
/// The two native-load failure messages (model-free: the throw path itself cannot run here because the
/// test process always has the natives next to the assembly, so the builders are tested directly).
/// </summary>
public class NativeResolverMessageTests
{
    [Fact]
    public void NotFoundMessage_NamesRidRuntimePackageAndSearchedDirs()
    {
        string msg = NativeLibraryResolver.BuildNotFoundMessage("LiteRtLm.dll", ["C:\\app", "C:\\app\\runtimes\\win-x64\\native"]);

        Assert.Contains("LiteRtLm.dll", msg);
        Assert.Contains(System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier, msg);
        Assert.Contains("C:\\app", msg);
        // On an official RID (this dev/CI box) the message must name the exact runtime package.
        Assert.Contains($"LiteRtLmSharp.runtime.{System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier}", msg);
    }

    [Fact]
    public void FoundButFailedMessage_NamesPathAndPrerequisites()
    {
        string msg = NativeLibraryResolver.BuildFoundButFailedMessage("C:\\app\\LiteRtLm.dll");

        Assert.Contains("C:\\app\\LiteRtLm.dll", msg);
        Assert.Contains("architecture mismatch", msg);
        Assert.Contains("ldd", msg);
        // Must NOT steer the user to the runtime package — it is already installed in this scenario.
        Assert.DoesNotContain("LiteRtLmSharp.runtime.", msg);
    }
}

/// <summary>
/// The Windows companion-preload selection behind the NuGet-layout GPU fix (engine creation failed for
/// NuGet consumers because Dawn's runtime LoadLibrary of the DXC pair never searches the
/// <c>runtimes/&lt;rid&gt;/native</c> folder). Pure selection logic — the actual preload runs
/// in every native-path test on this box via <see cref="NativeLibraryResolver.Initialize"/>.
/// </summary>
public class WindowsCompanionSelectionTests
{
    // The exact win-x64 runtime-package inventory since the official-prebuilt repin (LiteRT-LM v0.16.0):
    // the monolithic engine plus the DirectX Shader Compiler runtime it needs on Direct3D 12.
    private static readonly string[] Win64Natives = ["dxcompiler.dll", "dxil.dll", "LiteRtLm.dll"];

    [Fact]
    public void SelectsEveryCompanion_ExcludingMain()
    {
        // Path.Combine (not literal "C:\..." strings) so the paths parse on every OS — the suite
        // runs the selection logic on linux/macOS CI legs too, where '\' is not a separator.
        var selected = NativeLibraryResolver
            .SelectWindowsCompanions(Win64Natives.Select(n => Path.Combine("runtimes", "win-x64", "native", n)), "LiteRtLm.dll")
            .Select(p => Path.GetFileName(p))
            .ToArray();

        // Dawn loads dxcompiler/dxil lazily at the first shader compile, by base name: both must be
        // preloaded. The main library is loaded right after by absolute path as the P/Invoke target.
        Assert.Equal(["dxcompiler.dll", "dxil.dll"], selected.Order(StringComparer.OrdinalIgnoreCase).ToArray());
        Assert.DoesNotContain("LiteRtLm.dll", selected);
    }

    [Fact]
    public void MainLibraryMatchIsCaseInsensitive()
    {
        string[] files = [Path.Combine("d", "literTLM.DLL"), Path.Combine("d", "somelib.dll")];
        var selected = NativeLibraryResolver.SelectWindowsCompanions(files, "LiteRtLm.dll").ToArray();
        Assert.Equal([Path.Combine("d", "somelib.dll")], selected);
    }

    /// <summary>A 1.1.x companion set left behind in an output folder (a publish over an older publish)
    /// must not be pre-loaded: the official engine would bind those older libraries instead of its
    /// embedded copies. The same rule filters the Linux/macOS sweep.</summary>
    [Fact]
    public void RetiredSelfBuiltCompanions_AreNeverPreloaded()
    {
        string[] stale =
        [
            "libLiteRt.dll", "LiteRt.dll", "libLiteRtWebGpuAccelerator.dll", "libLiteRtTopKWebGpuSampler.dll",
            "libwebgpu_dawn.dll", "webgpu_dawn.dll", "libGemmaModelConstraintProvider.dll", "GemmaModelConstraintProvider.dll",
        ];
        var selected = NativeLibraryResolver
            .SelectWindowsCompanions([.. stale.Concat(Win64Natives).Select(n => Path.Combine("out", n))], "LiteRtLm.dll")
            .Select(p => Path.GetFileName(p))
            .ToArray();
        Assert.Equal(["dxcompiler.dll", "dxil.dll"], selected.Order(StringComparer.OrdinalIgnoreCase).ToArray());

        Assert.False(NativeLibraryResolver.IsPreloadCandidate("libLiteRtTopKOpenClSampler.so", "libLiteRtLm.so"));
        Assert.False(NativeLibraryResolver.IsPreloadCandidate("libLiteRtLm.so", "libLiteRtLm.so"));
        Assert.True(NativeLibraryResolver.IsPreloadCandidate("libsomething.so", "libLiteRtLm.so"));
    }
}

public class MultimodalMessageJsonTests
{
    private static readonly byte[] Bytes = [0xDE, 0xAD, 0xBE, 0xEF];
    private static readonly string Base64 = Convert.ToBase64String(Bytes);

    private static JsonElement Content(string json)
    {
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("user", doc.RootElement.GetProperty("role").GetString());
        return doc.RootElement.GetProperty("content").Clone();
    }

    [Fact]
    public void UserMessage_NullAttachments_FallsBackToTextOnly()
    {
        JsonElement content = Content(LiteRtJson.UserMessage("Hi", null));
        Assert.Equal(1, content.GetArrayLength());
        Assert.Equal("text", content[0].GetProperty("type").GetString());
        Assert.Equal("Hi", content[0].GetProperty("text").GetString());
    }

    [Fact]
    public void UserMessage_EmptyAttachments_FallsBackToTextOnly()
    {
        JsonElement content = Content(LiteRtJson.UserMessage("Hi", []));
        Assert.Equal(1, content.GetArrayLength());
        Assert.Equal("text", content[0].GetProperty("type").GetString());
    }

    [Fact]
    public void UserMessage_ImageBytes_EmitsBase64Blob_AfterText()
    {
        JsonElement content = Content(LiteRtJson.UserMessage("Describe:", [LiteRtAttachment.Image(Bytes)]));
        Assert.Equal(2, content.GetArrayLength());
        // Text part first, then the image part — order is preserved and significant.
        Assert.Equal("text", content[0].GetProperty("type").GetString());
        Assert.Equal("image", content[1].GetProperty("type").GetString());
        Assert.Equal(Base64, content[1].GetProperty("blob").GetString());
        Assert.False(content[1].TryGetProperty("path", out _));
        // The blob round-trips back to the original bytes (it is base64, not raw).
        Assert.Equal(Bytes, Convert.FromBase64String(content[1].GetProperty("blob").GetString()!));
    }

    [Fact]
    public void UserMessage_AudioBytes_EmitsAudioBlob()
    {
        JsonElement content = Content(LiteRtJson.UserMessage("Transcribe:", [LiteRtAttachment.Audio(Bytes)]));
        Assert.Equal("audio", content[1].GetProperty("type").GetString());
        Assert.Equal(Base64, content[1].GetProperty("blob").GetString());
    }

    [Fact]
    public void UserMessage_ImageFile_EmitsPath_NotBlob()
    {
        JsonElement content = Content(
            LiteRtJson.UserMessage("Describe:", [LiteRtAttachment.ImageFile("/tmp/pic.jpg")]));
        Assert.Equal("image", content[1].GetProperty("type").GetString());
        Assert.Equal("/tmp/pic.jpg", content[1].GetProperty("path").GetString());
        Assert.False(content[1].TryGetProperty("blob", out _));
    }

    [Fact]
    public void UserMessage_EmptyText_OmitsTextPart()
    {
        // No text → the content array carries only the attachment part (matches the upstream shape:
        // an empty text part is not emitted).
        JsonElement content = Content(LiteRtJson.UserMessage("", [LiteRtAttachment.Image(Bytes)]));
        Assert.Equal(1, content.GetArrayLength());
        Assert.Equal("image", content[0].GetProperty("type").GetString());
    }

    [Fact]
    public void UserMessage_MultipleAttachments_PreserveOrder()
    {
        JsonElement content = Content(LiteRtJson.UserMessage("Both:",
            [LiteRtAttachment.Image(Bytes), LiteRtAttachment.Audio(Bytes)]));
        Assert.Equal(3, content.GetArrayLength());
        Assert.Equal("text", content[0].GetProperty("type").GetString());
        Assert.Equal("image", content[1].GetProperty("type").GetString());
        Assert.Equal("audio", content[2].GetProperty("type").GetString());
    }

    [Fact]
    public void MessageHasMedia_DetectsImageAndAudio_NotTextOnly()
    {
        // Backs the multimodal hint on a send failure: true only when a media content part is present.
        Assert.True(LiteRtConversation.MessageHasMedia(LiteRtJson.UserMessage("hi", [LiteRtAttachment.Image(Bytes)])));
        Assert.True(LiteRtConversation.MessageHasMedia(LiteRtJson.UserMessage("hi", [LiteRtAttachment.Audio(Bytes)])));
        Assert.False(LiteRtConversation.MessageHasMedia(LiteRtJson.UserMessage("hi", null)));
        Assert.False(LiteRtConversation.MessageHasMedia("not valid json")); // tolerant of malformed input
    }
}

/// <summary>
/// Pure unit tests for the extra-context JSON builder (<see cref="LiteRtJson.ExtraContext"/>) that
/// backs the EnableThinking / ExtraContext conversation options. No model required, so these always
/// run in CI: they pin the merge rules (typed enable_thinking flag overrides any raw key), the
/// null/empty fast paths, and the JSON-object validation.
/// </summary>
public class ExtraContextJsonTests
{
    [Fact]
    public void ExtraContext_BothNull_ReturnsNull()
        => Assert.Null(LiteRtJson.ExtraContext(null, null));

    [Fact]
    public void ExtraContext_WhitespaceRaw_ReturnsNull()
        => Assert.Null(LiteRtJson.ExtraContext("   ", null));

    [Fact]
    public void ExtraContext_EnableThinkingTrue_SetsBooleanTrue()
    {
        using var doc = JsonDocument.Parse(LiteRtJson.ExtraContext(null, true)!);
        Assert.Equal(JsonValueKind.True, doc.RootElement.GetProperty("enable_thinking").ValueKind);
    }

    [Fact]
    public void ExtraContext_EnableThinkingFalse_SetsBooleanFalse()
    {
        using var doc = JsonDocument.Parse(LiteRtJson.ExtraContext(null, false)!);
        Assert.Equal(JsonValueKind.False, doc.RootElement.GetProperty("enable_thinking").ValueKind);
    }

    [Fact]
    public void ExtraContext_MergesRawKeysWithFlag()
    {
        using var doc = JsonDocument.Parse(LiteRtJson.ExtraContext("""{"user_name":"Alice"}""", true)!);
        JsonElement root = doc.RootElement;
        Assert.Equal("Alice", root.GetProperty("user_name").GetString());
        Assert.True(root.GetProperty("enable_thinking").GetBoolean());
    }

    [Fact]
    public void ExtraContext_TypedFlagOverridesRawKey()
    {
        // Raw says false, the typed flag says true — the flag wins.
        using var doc = JsonDocument.Parse(LiteRtJson.ExtraContext("""{"enable_thinking":false}""", true)!);
        Assert.True(doc.RootElement.GetProperty("enable_thinking").GetBoolean());
    }

    [Fact]
    public void ExtraContext_NullFlag_PreservesRawValue()
    {
        // No typed flag → the raw enable_thinking value passes through unchanged.
        using var doc = JsonDocument.Parse(LiteRtJson.ExtraContext("""{"enable_thinking":true}""", null)!);
        Assert.True(doc.RootElement.GetProperty("enable_thinking").GetBoolean());
    }

    [Fact]
    public void ExtraContext_InvalidJson_Throws()
        => Assert.Throws<ArgumentException>(() => LiteRtJson.ExtraContext("not json", null));

    [Fact]
    public void ExtraContext_NonObjectJson_Throws()
        => Assert.Throws<ArgumentException>(() => LiteRtJson.ExtraContext("[1,2,3]", null));

    [Fact]
    public void ExtraContext_PreservesRawValueBytesVerbatim()
    {
        // Raw object values pass through verbatim (matching the Tools/ToolResults builders) instead
        // of being re-encoded by the default escaper, which would emit < > &.
        const string raw = """{"note":"a & b <tag>"}""";
        string merged = LiteRtJson.ExtraContext(raw, true)!;
        Assert.Contains("a & b <tag>", merged);
        Assert.DoesNotContain("\\u0026", merged);
        // Still valid JSON with the flag merged in, and the value round-trips to the same string.
        using var doc = JsonDocument.Parse(merged);
        Assert.Equal("a & b <tag>", doc.RootElement.GetProperty("note").GetString());
        Assert.True(doc.RootElement.GetProperty("enable_thinking").GetBoolean());
    }
}

/// <summary>
/// Parsing of the assistant response, focused on the reasoning ("thinking") channel: the model's
/// thinking lands in a separate <c>"channels"</c> object, which <see cref="LiteRtResponse"/> exposes
/// via <see cref="LiteRtResponse.Thinking"/> / <see cref="LiteRtResponse.Channels"/> separate from
/// the <c>content</c> answer. Pure parsing — no model needed.
/// </summary>
public class ResponseChannelTests
{
    [Fact]
    public void Parse_AnswerOnly_HasNoThinking()
    {
        var r = LiteRtResponse.Parse("""{"role":"assistant","content":[{"type":"text","text":"Paris"}]}""");
        Assert.Equal("Paris", r.Text);
        Assert.Null(r.Thinking);
        Assert.Empty(r.Channels);
    }

    [Fact]
    public void Parse_ContentAndThinkingChannel_SplitsThem()
    {
        var r = LiteRtResponse.Parse(
            """{"role":"assistant","content":[{"type":"text","text":"Paris."}],"channels":{"thought":"The capital of France is Paris."}}""");
        Assert.Equal("Paris.", r.Text);
        Assert.Equal("The capital of France is Paris.", r.Thinking);
        Assert.Equal("The capital of France is Paris.", r.Channels["thought"]);
    }

    [Fact]
    public void Parse_ThinkingOnlyChunk_HasThinkingAndEmptyText()
    {
        // A streaming reasoning delta: channels populated, no content yet.
        var r = LiteRtResponse.Parse("""{"role":"assistant","channels":{"thought":"Let me think"}}""");
        Assert.True(string.IsNullOrEmpty(r.Text));
        Assert.Equal("Let me think", r.Thinking);
    }

    [Fact]
    public void Parse_EmptyChannelValues_AreDropped()
    {
        var r = LiteRtResponse.Parse("""{"role":"assistant","content":[{"type":"text","text":"Hi"}],"channels":{"thought":""}}""");
        Assert.Null(r.Thinking);
        Assert.Empty(r.Channels);
    }
}

/// <summary>
/// Streaming chunk splitting: <see cref="LiteRtConversation.SplitMessageChunk"/> turns one raw
/// message-chunk JSON into the ordered, tagged <see cref="LiteRtStreamChunk"/> pieces the streaming
/// callback writes. Pure parsing — no model needed.
/// </summary>
public class StreamChunkSplitTests
{
    [Fact]
    public void Split_AnswerOnly_YieldsOneAnswerChunk()
    {
        var chunks = LiteRtConversation.SplitMessageChunk("""{"role":"assistant","content":[{"type":"text","text":"Paris"}]}""");
        var c = Assert.Single(chunks);
        Assert.Equal(LiteRtStreamChunkKind.Answer, c.Kind);
        Assert.Equal("Paris", c.Text);
        Assert.False(c.IsThinking);
        Assert.Empty(c.ToolCalls);
    }

    [Fact]
    public void Split_ThinkingOnly_YieldsOneThinkingChunk()
    {
        var chunks = LiteRtConversation.SplitMessageChunk("""{"role":"assistant","channels":{"thought":"Let me think"}}""");
        var c = Assert.Single(chunks);
        Assert.Equal(LiteRtStreamChunkKind.Thinking, c.Kind);
        Assert.True(c.IsThinking);
        Assert.Equal("Let me think", c.Text);
    }

    [Fact]
    public void Split_ContentAndThinking_YieldsThinkingThenAnswer()
    {
        var chunks = LiteRtConversation.SplitMessageChunk(
            """{"role":"assistant","content":[{"type":"text","text":"Paris."}],"channels":{"thought":"reasoning"}}""");
        Assert.Equal(2, chunks.Count);
        Assert.Equal(LiteRtStreamChunkKind.Thinking, chunks[0].Kind);
        Assert.Equal("reasoning", chunks[0].Text);
        Assert.Equal(LiteRtStreamChunkKind.Answer, chunks[1].Kind);
        Assert.Equal("Paris.", chunks[1].Text);
    }

    [Fact]
    public void Split_ToolCallChannel_RoutedToDeltaNotThinking()
    {
        var chunks = LiteRtConversation.SplitMessageChunk(
            """{"role":"assistant","channels":{"tool_call":"{\"name\":\"get_w"}}""",
            LiteRtConversation.ToolCallStreamChannelName);
        var c = Assert.Single(chunks);
        Assert.Equal(LiteRtStreamChunkKind.ToolCallDelta, c.Kind);
        Assert.Equal("""{"name":"get_w""", c.Text);
        Assert.False(c.IsThinking);
        Assert.Empty(c.ToolCalls);
    }

    [Fact]
    public void Split_ThinkingAndToolCallChannels_SeparatedByKind()
    {
        var chunks = LiteRtConversation.SplitMessageChunk(
            """{"role":"assistant","channels":{"thought":"deciding","tool_call":"partial"}}""",
            LiteRtConversation.ToolCallStreamChannelName);
        Assert.Equal(2, chunks.Count);
        Assert.Equal(LiteRtStreamChunkKind.Thinking, chunks[0].Kind);
        Assert.Equal("deciding", chunks[0].Text);
        Assert.Equal(LiteRtStreamChunkKind.ToolCallDelta, chunks[1].Kind);
        Assert.Equal("partial", chunks[1].Text);
    }

    [Fact]
    public void Split_ToolCallChannelAndParsedCall_DeltaPrecedesToolCall()
    {
        // Native emits the final channel flush and the parsed call as separate callback messages, but
        // the streaming test's "deltas precede the first parsed call" assertion leans on this ordering
        // contract — lock it for the combined-shape case too.
        var chunks = LiteRtConversation.SplitMessageChunk(
            """{"role":"assistant","channels":{"tool_call":"tail"},"tool_calls":[{"function":{"name":"get_weather","arguments":{}}}]}""",
            LiteRtConversation.ToolCallStreamChannelName);
        Assert.Equal(2, chunks.Count);
        Assert.Equal(LiteRtStreamChunkKind.ToolCallDelta, chunks[0].Kind);
        Assert.Equal("tail", chunks[0].Text);
        Assert.Equal(LiteRtStreamChunkKind.ToolCall, chunks[1].Kind);
        Assert.Equal("get_weather", Assert.Single(chunks[1].ToolCalls).Name);
    }

    [Fact]
    public void Split_ToolCallChannelAndAnswerText_DeltaPrecedesAnswer()
    {
        var chunks = LiteRtConversation.SplitMessageChunk(
            """{"role":"assistant","content":[{"type":"text","text":"hi"}],"channels":{"tool_call":"x"}}""",
            LiteRtConversation.ToolCallStreamChannelName);
        Assert.Equal(2, chunks.Count);
        Assert.Equal(LiteRtStreamChunkKind.ToolCallDelta, chunks[0].Kind);
        Assert.Equal("x", chunks[0].Text);
        Assert.Equal(LiteRtStreamChunkKind.Answer, chunks[1].Kind);
        Assert.Equal("hi", chunks[1].Text);
    }

    [Fact]
    public void Split_ToolCallChannel_WithoutOptIn_StaysThinking()
    {
        // With StreamToolCalls off the native side never emits the channel, but if a model's own
        // template used the same channel name the legacy all-channels-are-thinking behavior holds.
        var chunks = LiteRtConversation.SplitMessageChunk(
            """{"role":"assistant","channels":{"tool_call":"partial"}}""");
        var c = Assert.Single(chunks);
        Assert.Equal(LiteRtStreamChunkKind.Thinking, c.Kind);
        Assert.Equal("partial", c.Text);
    }

    [Fact]
    public void Split_ToolCall_YieldsOneToolCallChunk()
    {
        var chunks = LiteRtConversation.SplitMessageChunk(
            """{"role":"assistant","tool_calls":[{"function":{"name":"get_weather","arguments":{"location":"Tokyo"}}}]}""");
        var c = Assert.Single(chunks);
        Assert.Equal(LiteRtStreamChunkKind.ToolCall, c.Kind);
        Assert.Equal("", c.Text);
        var call = Assert.Single(c.ToolCalls);
        Assert.Equal("get_weather", call.Name);
    }

    [Fact]
    public void Split_ToolCallWithThinking_YieldsThinkingThenToolCall()
    {
        var chunks = LiteRtConversation.SplitMessageChunk(
            """{"role":"assistant","channels":{"thought":"need the weather"},"tool_calls":[{"function":{"name":"get_weather","arguments":{}}}]}""");
        Assert.Equal(2, chunks.Count);
        Assert.Equal(LiteRtStreamChunkKind.Thinking, chunks[0].Kind);
        Assert.Equal(LiteRtStreamChunkKind.ToolCall, chunks[1].Kind);
    }

    [Fact]
    public void Split_EmptyContentNoChannels_YieldsNothing()
    {
        var chunks = LiteRtConversation.SplitMessageChunk("""{"role":"assistant","content":[]}""");
        Assert.Empty(chunks);
    }

    [Fact]
    public void DefaultChunk_HasNonNullTextAndToolCalls()
    {
        // A value type's default is always reachable; it must still honor the non-null contract.
        LiteRtStreamChunk d = default;
        Assert.Equal("", d.Text);
        Assert.Empty(d.ToolCalls);
        Assert.False(d.IsThinking);
    }
}

/// <summary>
/// Pure unit tests for the conversation-history (restore) surface: the <see cref="LiteRtMessage"/>
/// model, its wire serialization (<see cref="LiteRtJson.Messages"/>), the
/// <see cref="LiteRtResponse.ToMessage"/> capture, the typed/raw resolution
/// (<see cref="LiteRtJson.ResolveHistory"/>), and the persist/reload round-trip. No model needed, so
/// these always run in CI and pin the wire format the native <c>conversation_config_set_messages</c>
/// expects (roles, content parts, tool calls).
/// </summary>
public class HistoryMessageTests
{
    [Fact]
    public void Serialize_UserAndModel_ProducesWireShape()
    {
        string json = LiteRtMessage.Serialize([LiteRtMessage.User("Hi"), LiteRtMessage.Model("Hello!")]);
        using var doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        Assert.Equal(JsonValueKind.Array, root.ValueKind);
        Assert.Equal(2, root.GetArrayLength());
        Assert.Equal("user", root[0].GetProperty("role").GetString());
        // Assistant turns serialize to the wire role "model" (not "assistant").
        Assert.Equal("model", root[1].GetProperty("role").GetString());
        JsonElement part = root[0].GetProperty("content")[0];
        Assert.Equal("text", part.GetProperty("type").GetString());
        Assert.Equal("Hi", part.GetProperty("text").GetString());
    }

    [Fact]
    public void Deserialize_UnknownRole_Throws()
    {
        // An unknown role must be rejected, not coerced: parsing a foreign/future role as User would
        // silently misattribute the turn in the restored history.
        var ex = Assert.Throws<ArgumentException>(() => LiteRtMessage.Deserialize(
            """[{"role":"function","content":[{"type":"text","text":"hi"}]}]"""));
        Assert.Contains("function", ex.Message);
    }

    [Fact]
    public void Deserialize_MissingRole_Throws()
    {
        Assert.Throws<ArgumentException>(() => LiteRtMessage.Deserialize(
            """[{"content":[{"type":"text","text":"hi"}]}]"""));
    }

    [Fact]
    public void Deserialize_UnknownContentPartType_IsSkippedNotFatal()
    {
        // Unknown PART types degrade gracefully (skipped) — unlike roles, a dropped part does not
        // change who said what; the known parts around it survive.
        IReadOnlyList<LiteRtMessage> msgs = LiteRtMessage.Deserialize(
            """[{"role":"user","content":[{"type":"video","blob":"AAAA"},{"type":"text","text":"what is this?"}]}]""");
        Assert.Equal("what is this?", msgs[0].Text);
        Assert.Empty(msgs[0].Attachments);
    }

    [Fact]
    public void Serialize_ModelToolCall_EmitsFunctionShape()
    {
        var msg = LiteRtMessage.Model("", [new LiteRtToolCall("get_weather", """{"location":"Tokyo"}""")]);
        using var doc = JsonDocument.Parse(LiteRtMessage.Serialize([msg]));
        JsonElement call = doc.RootElement[0].GetProperty("tool_calls")[0];

        Assert.Equal("function", call.GetProperty("type").GetString());
        Assert.Equal("get_weather", call.GetProperty("function").GetProperty("name").GetString());
        // arguments is a raw JSON object, not a string.
        Assert.Equal("Tokyo", call.GetProperty("function").GetProperty("arguments").GetProperty("location").GetString());
        // An empty-text model turn omits the content array (matches the upstream Message.toJson).
        Assert.False(doc.RootElement[0].TryGetProperty("content", out _));
    }

    [Fact]
    public void Serialize_ToolResults_EmitsToolResponseParts()
    {
        var msg = LiteRtMessage.Tool(new LiteRtToolResult("get_weather", """{"temp":15}"""));
        using var doc = JsonDocument.Parse(LiteRtMessage.Serialize([msg]));
        JsonElement m = doc.RootElement[0];

        Assert.Equal("tool", m.GetProperty("role").GetString());
        JsonElement part = m.GetProperty("content")[0];
        Assert.Equal("tool_response", part.GetProperty("type").GetString());
        Assert.Equal("get_weather", part.GetProperty("name").GetString());
        Assert.Equal(15, part.GetProperty("response").GetProperty("temp").GetInt32());
    }

    [Fact]
    public void RoundTrip_PreservesRolesTextAndCalls()
    {
        IReadOnlyList<LiteRtMessage> original =
        [
            LiteRtMessage.System("Be terse."),
            LiteRtMessage.User("Weather in Tokyo?"),
            LiteRtMessage.Model("", [new LiteRtToolCall("get_weather", """{"location":"Tokyo"}""")]),
            LiteRtMessage.Tool(new LiteRtToolResult("get_weather", """{"temp":15}""")),
            LiteRtMessage.Model("It is 15 degrees."),
        ];

        IReadOnlyList<LiteRtMessage> restored = LiteRtMessage.Deserialize(LiteRtMessage.Serialize(original));

        Assert.Equal(5, restored.Count);
        Assert.Equal(LiteRtMessageRole.System, restored[0].Role);
        Assert.Equal("Be terse.", restored[0].Text);
        Assert.Equal(LiteRtMessageRole.User, restored[1].Role);
        Assert.Equal(LiteRtMessageRole.Model, restored[2].Role);
        Assert.Equal("get_weather", restored[2].ToolCalls[0].Name);
        Assert.Equal(LiteRtMessageRole.Tool, restored[3].Role);
        Assert.Equal("get_weather", restored[3].ToolResults[0].Name);
        Assert.Equal("It is 15 degrees.", restored[4].Text);
    }

    [Fact]
    public void Deserialize_AssistantRole_NormalizesToModel()
    {
        var restored = LiteRtMessage.Deserialize(
            """[{"role":"assistant","content":[{"type":"text","text":"hi"}]}]""");
        Assert.Equal(LiteRtMessageRole.Model, restored[0].Role);
        Assert.Equal("hi", restored[0].Text);
    }

    [Fact]
    public void ToMessage_CapturesTextAndCalls_DropsThinking()
    {
        var withThinking = LiteRtResponse.Parse(
            """{"role":"assistant","content":[{"type":"text","text":"42"}],"channels":{"thinking":"let me compute"}}""");
        LiteRtMessage captured = withThinking.ToMessage();

        Assert.Equal(LiteRtMessageRole.Model, captured.Role);
        Assert.Equal("42", captured.Text);
        // The reasoning trace must NOT be replayed into the restored context.
        Assert.DoesNotContain("compute", LiteRtMessage.Serialize([captured]));

        var toolCall = LiteRtResponse.Parse(
            """{"role":"assistant","tool_calls":[{"function":{"name":"f","arguments":{"x":1}}}]}""");
        Assert.Single(toolCall.ToMessage().ToolCalls);
        Assert.Empty(toolCall.ToMessage(includeToolCalls: false).ToolCalls);
    }

    [Fact]
    public void ResolveHistory_TypedWinsOverRaw()
    {
        string? resolved = LiteRtJson.ResolveHistory([LiteRtMessage.User("typed")], """[{"role":"user"}]""");
        Assert.Contains("typed", resolved);
    }

    [Fact]
    public void ResolveHistory_RawArrayPassesThrough_AndBothEmptyIsNull()
    {
        Assert.Null(LiteRtJson.ResolveHistory(null, null));
        Assert.Null(LiteRtJson.ResolveHistory([], "   "));
        Assert.Equal("""[{"role":"user"}]""", LiteRtJson.ResolveHistory(null, """[{"role":"user"}]"""));
    }

    [Fact]
    public void ResolveHistory_NonArrayRaw_Throws()
    {
        Assert.Throws<ArgumentException>(() => LiteRtJson.ResolveHistory(null, """{"role":"user"}"""));
        Assert.Throws<ArgumentException>(() => LiteRtJson.ResolveHistory(null, "not json"));
    }

    [Fact]
    public void Deserialize_NonArray_Throws()
        => Assert.Throws<ArgumentException>(() => LiteRtMessage.Deserialize("""{"role":"user"}"""));

    [Fact]
    public void Deserialize_StringOrObjectContent_PreservesText()
    {
        // Foreign clients (Kotlin/C++/hand-authored) and the C API's raw system message may send content
        // as a bare string or a single object, not only an array — Deserialize must not drop the text.
        var fromString = LiteRtMessage.Deserialize("""[{"role":"system","content":"Be terse."}]""");
        Assert.Equal("Be terse.", fromString[0].Text);

        var fromObject = LiteRtMessage.Deserialize("""[{"role":"user","content":{"type":"text","text":"hi"}}]""");
        Assert.Equal("hi", fromObject[0].Text);
    }
}

/// <summary>
/// Loads the model engine ONCE for the whole test class. Only one engine may be ALIVE at a
/// time (and engine creation is the expensive step), so engine-backed tests share a single
/// <see cref="LiteRtEngine"/> and create per-test conversations from it.
/// Set LITERTLM_TEST_MODEL to a .litertlm file to enable these tests, and optionally
/// LITERTLM_TEST_BACKEND to run them on another backend (e.g. "gpu"; default "cpu").
/// </summary>
public sealed class EngineFixture : IDisposable
{
    public LiteRtEngine? Engine { get; }

    public EngineFixture()
    {
        string? modelPath = Environment.GetEnvironmentVariable("LITERTLM_TEST_MODEL");
        if (!string.IsNullOrEmpty(modelPath) && File.Exists(modelPath))
        {
            LiteRtEngine.SetMinLogLevel(3);
            Engine = LiteRtEngine.Load(new LiteRtEngineOptions
            {
                ModelPath = modelPath,
                Backend = LiteRtBackend.Parse(Environment.GetEnvironmentVariable("LITERTLM_TEST_BACKEND") ?? "cpu"),
                MaxNumTokens = 2048,
            });
        }
    }

    public void Dispose() => Engine?.Dispose();
}

public sealed class ModelTests(EngineFixture fixture) : IClassFixture<EngineFixture>
{
    private readonly EngineFixture _fixture = fixture;

    /// <summary>
    /// Mid-generation cancellation of a blocking SendAsync: the token must cut the native generation
    /// short (OperationCanceledException well before a 512-token reply completes). Contract: the
    /// cancelled conversation is consumed — dispose it and continue on a FRESH one (reusing it hangs in
    /// the native runtime at v0.13.1, reproduced with Google's own binaries — do not "fix" this test by
    /// sending on the cancelled conversation). Also covers CancelProcess as a safe idle no-op.
    /// </summary>
    [SkippableFact]
    public async Task SendAsync_CancelMidGeneration_ThrowsAndEngineSurvives()
    {
        Skip.If(_fixture.Engine is null, "Set LITERTLM_TEST_MODEL to a .litertlm file to run.");

        // Under using so a failed assert below cannot leave a conversation holding the engine's slot.
        using var conv = _fixture.Engine.CreateConversation(
            new LiteRtConversationOptions { MaxOutputTokens = 512 });

        // Idle cancel is a no-op — must not fault the conversation or the send that follows.
        conv.CancelProcess();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => conv.SendAsync(
            "Write a very long, detailed story about a sea voyage, at least 400 words.", cts.Token));
        sw.Stop();

        // A full 512-token reply takes far longer than this on CPU; returning early proves the native
        // decode was actually cancelled rather than left to run to completion.
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15),
            $"Cancellation did not cut generation short (took {sw.Elapsed.TotalSeconds:F1}s).");

        // Dispose-after-cancel must not hang, and the engine must stay healthy for new conversations.
        conv.Dispose();
        using var fresh = _fixture.Engine.CreateConversation(
            new LiteRtConversationOptions { MaxOutputTokens = 16 });
        LiteRtResponse after = fresh.Send("Reply with one short word: hello");
        Assert.False(string.IsNullOrWhiteSpace(after.Text), "Engine unusable after a cancelled send.");
    }

    /// <summary>
    /// Streaming teardown on early exit: cancelling the token and breaking out of the await-foreach must
    /// both return promptly (the teardown cancels the native inference and DRAINS the channel — before
    /// the drain fix, unread buffered chunks kept the channel's Completion from ever transitioning and
    /// the teardown deadlocked). Contract after a cancel: dispose and use a fresh conversation.
    /// </summary>
    [SkippableFact]
    public async Task Streaming_CancelAndEarlyBreak_TeardownCompletes()
    {
        Skip.If(_fixture.Engine is null, "Set LITERTLM_TEST_MODEL to a .litertlm file to run.");

        const string prompt = "Write a very long, detailed story about a sea voyage, at least 400 words.";
        var sw = System.Diagnostics.Stopwatch.StartNew();

        // Token cancellation mid-stream.
        using var conv = _fixture.Engine.CreateConversation();
        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                await foreach (LiteRtStreamChunk _ in conv.SendStreamingAsync(prompt, cts.Token)) { }
            });
        }
        conv.Dispose();

        // Early break (no token) — same teardown path.
        using (var conv2 = _fixture.Engine.CreateConversation())
        {
            int chunks = 0;
            await foreach (LiteRtStreamChunk _ in conv2.SendStreamingAsync(prompt))
                if (++chunks >= 10) break;
            Assert.True(chunks >= 10);
        }

        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30),
            $"Streaming teardown did not complete promptly (took {sw.Elapsed.TotalSeconds:F1}s).");
    }

    /// <summary>Plain blocking chat. The fixture engine is loaded without
    /// <see cref="LiteRtEngineOptions.EnableBenchmark"/>, so <see cref="LiteRtConversation.GetBenchmarkInfo"/>
    /// returns <c>null</c> after the send. Skipped unless LITERTLM_TEST_MODEL is set.</summary>
    [SkippableFact]
    public void Chat_Blocking_ProducesText()
    {
        Skip.If(_fixture.Engine is null, "Set LITERTLM_TEST_MODEL to a .litertlm file to run.");

        using var conversation = _fixture.Engine!.CreateConversation();
        var response = conversation.Send("Reply with one short sentence: what is the capital of France?");

        Assert.False(string.IsNullOrWhiteSpace(response.Text),
            $"Expected a non-empty blocking response. Raw: {response.RawJson}");
        Assert.Null(conversation.GetBenchmarkInfo());
    }

    /// <summary>Reasoning mode via extra context: a conversation created with EnableThinking = true and
    /// the thinking channel filtered from the KV cache sends a message and gets a real response back,
    /// proving the extra_context + filter_channel_content_from_kv_cache bindings wire through (Send
    /// throws if the native call returns null). We assert on the raw response rather than the parsed
    /// answer text on purpose: reasoning mode changes how much text the model emits (a thinking block
    /// precedes the answer) and where it lands, so over-fitting to content[0].text would be flaky
    /// under the shared 2048-token budget. The CI model (gemma-4-E2B-it) supports reasoning mode.
    /// Skipped unless LITERTLM_TEST_MODEL is set.</summary>
    [SkippableFact]
    public void Chat_WithThinkingEnabled_ProducesResponse()
    {
        Skip.If(_fixture.Engine is null, "Set LITERTLM_TEST_MODEL to a .litertlm file to run.");

        using var conversation = _fixture.Engine!.CreateConversation(new LiteRtConversationOptions
        {
            EnableThinking = true,
            FilterThinkingFromKvCache = true,
        });
        var response = conversation.Send("Reply with one short sentence: what is the capital of France?");

        Assert.False(string.IsNullOrWhiteSpace(response.RawJson),
            "Expected a non-empty native response with thinking enabled.");
    }

    /// <summary><see cref="LiteRtConversationOptions.KeepThinkingInContext"/> turns the runtime's filter off: after
    /// the same reply with reasoning, the conversation that keeps it holds more tokens than the one that does
    /// not, and its clone holds the same count. Both conversations decode with argmax, so they generate the same
    /// reply and the difference is the reasoning. Setting it together with
    /// <see cref="LiteRtConversationOptions.FilterThinkingFromKvCache"/> is rejected. Skipped unless
    /// LITERTLM_TEST_MODEL is set.</summary>
    [SkippableFact]
    public void KeepThinkingInContext_LeavesTheReasoningInTheContext()
    {
        Skip.If(_fixture.Engine is null, "Set LITERTLM_TEST_MODEL to a .litertlm file to run.");
        const string prompt = "Think it through, then answer in one sentence: is 91 a prime number?";
        var greedy = new LiteRtSamplerParams { Strategy = LiteRtSamplerType.Greedy };

        int filtered, kept, cloned;
        string? reasoning;
        using (var conversation = _fixture.Engine!.CreateConversation(new LiteRtConversationOptions
               { EnableThinking = true, Sampler = greedy }))
        {
            reasoning = conversation.Send(prompt).Thinking;
            filtered = conversation.TokenCount;
        }
        Skip.If(string.IsNullOrEmpty(reasoning), "The model wrote no reasoning for this prompt, so there is nothing to keep.");
        using (var conversation = _fixture.Engine.CreateConversation(new LiteRtConversationOptions
               { EnableThinking = true, Sampler = greedy, KeepThinkingInContext = true }))
        {
            conversation.Send(prompt);
            kept = conversation.TokenCount;
            using LiteRtConversation clone = conversation.Clone();
            cloned = clone.TokenCount;
        }

        Assert.True(kept > filtered, $"Expected the kept reasoning to add tokens (filtered {filtered}, kept {kept}).");
        Assert.Equal(kept, cloned);
        Assert.Throws<ArgumentException>(() => _fixture.Engine.CreateConversation(new LiteRtConversationOptions
            { EnableThinking = true, FilterThinkingFromKvCache = true, KeepThinkingInContext = true }));
    }

    /// <summary>End-to-end streaming generation. Skipped unless LITERTLM_TEST_MODEL is set.
    /// (Validated on v0.13.1; the async path crashed on the interim commit 032334d8.)</summary>
    [SkippableFact]
    public async Task Streaming_Generation_ProducesText()
    {
        Skip.If(_fixture.Engine is null, "Set LITERTLM_TEST_MODEL to a .litertlm file to run.");

        using var conversation = _fixture.Engine!.CreateConversation();
        var sb = new System.Text.StringBuilder();
        await foreach (LiteRtStreamChunk chunk in conversation.SendStreamingAsync("Count from 1 to 3."))
            if (chunk.Kind == LiteRtStreamChunkKind.Answer)
                sb.Append(chunk.Text);

        Assert.True(sb.Length > 0, "Expected a non-empty streamed response.");
    }

    /// <summary>
    /// Restore: a conversation created with <see cref="LiteRtConversationOptions.History"/> re-prefills
    /// the prior turns, so it carries more context than a fresh one. Deterministic proof that the
    /// history wires through native (<c>conversation_config_set_messages</c>): after sending the same
    /// probe to a fresh conversation and to one seeded with a multi-turn history, the restored
    /// conversation's KV cache holds strictly more tokens. Also asserts the restored reply is non-empty.
    /// Skipped unless LITERTLM_TEST_MODEL is set.
    /// </summary>
    [SkippableFact]
    public void Restore_History_PrefillsPriorTurns()
    {
        Skip.If(_fixture.Engine is null, "Set LITERTLM_TEST_MODEL to a .litertlm file to run.");
        const string probe = "Reply with one short sentence.";

        using var fresh = _fixture.Engine!.CreateConversation();
        fresh.Send(probe);
        int freshCount = fresh.TokenCount;

        // A round-trip through Serialize/Deserialize, exactly as an app would persist and reload it.
        IReadOnlyList<LiteRtMessage> history = LiteRtMessage.Deserialize(LiteRtMessage.Serialize(
        [
            LiteRtMessage.User("My name is Ada and I love astronomy."),
            LiteRtMessage.Model("Nice to meet you, Ada. Astronomy is fascinating."),
        ]));
        using var restored = _fixture.Engine!.CreateConversation(new LiteRtConversationOptions { History = history });
        var response = restored.Send(probe);
        int restoredCount = restored.TokenCount;

        Assert.False(string.IsNullOrWhiteSpace(response.RawJson), "Expected a non-empty reply after restore.");
        Assert.True(restoredCount > freshCount,
            $"Restored conversation should hold the prefilled history (got {restoredCount} tokens vs {freshCount} fresh).");
    }

    /// <summary>
    /// Clone: <see cref="LiteRtConversation.Clone"/> duplicates the prefilled KV-cache state into an
    /// independent conversation. Deterministic checks: right after cloning the clone holds the same
    /// token count as the parent; sending on the clone advances only the clone (the parent is
    /// untouched). Skipped if the engine/backend does not implement cloning (the native call throws).
    /// Skipped unless LITERTLM_TEST_MODEL is set.
    /// </summary>
    [SkippableFact]
    public void Clone_Conversation_ForksIndependentState()
    {
        Skip.If(_fixture.Engine is null, "Set LITERTLM_TEST_MODEL to a .litertlm file to run.");

        using var baseConv = _fixture.Engine!.CreateConversation();
        baseConv.Send("Remember this secret word: banana.");
        int baseCount = baseConv.TokenCount;

        LiteRtConversation clone;
        try { clone = baseConv.Clone(); }
        catch (LiteRtException ex) { Skip.If(true, $"Clone not supported on this engine/backend: {ex.Message}"); return; }

        using (clone)
        {
            Assert.Equal(baseCount, clone.TokenCount); // clone copied the parent's prefilled state

            var reply = clone.Send("What was the secret word? Answer with one word.");
            Assert.False(string.IsNullOrWhiteSpace(reply.RawJson), "Expected a non-empty reply from the clone.");
            Assert.True(clone.TokenCount > baseCount, "Sending on the clone should advance its own KV cache.");
            Assert.Equal(baseCount, baseConv.TokenCount); // the parent is untouched by the clone
        }
    }

    /// <summary>
    /// Clone of a conversation that has not advanced yet is rejected up front: a freshly created
    /// conversation (system message only, no send) has no prefilled state, and cloning it produced a
    /// branch that silently continued whatever conversation ran last on the engine (LiteRT-LM v0.15.0
    /// and v0.16.0, CPU and GPU). The guard turns that into an InvalidOperationException naming the fix.
    /// Skipped unless LITERTLM_TEST_MODEL is set.
    /// </summary>
    [SkippableFact]
    public void Clone_OfNeverAdvancedConversation_ThrowsInvalidOperation()
    {
        Skip.If(_fixture.Engine is null, "Set LITERTLM_TEST_MODEL to a .litertlm file to run.");

        using var fresh = _fixture.Engine!.CreateConversation(new LiteRtConversationOptions
        {
            History = [LiteRtMessage.System("Reply with exactly one word.")],
        });
        Assert.Equal(0, fresh.TokenCount); // creation prefills nothing

        var ex = Assert.Throws<InvalidOperationException>(() => fresh.Clone());
        Assert.Contains("has not advanced", ex.Message);

        // After one real turn the same conversation clones normally.
        fresh.Send("Say hi.");
        Assert.True(fresh.TokenCount > 0);
        using var clone = fresh.Clone();
        Assert.Equal(fresh.TokenCount, clone.TokenCount);
    }

    /// <summary>
    /// Tokenizer round-trip: the engine's tokenizer turns text into ids and back. Asserts a non-empty
    /// id set for real text and that detokenizing those ids recovers the words — the tokenizer may add
    /// or normalize whitespace/special markers, so we check containment, not byte-equality. Proves the
    /// engine_tokenize / engine_detokenize / tokenize_result_* bindings wire through.
    /// Skipped unless LITERTLM_TEST_MODEL is set.
    /// </summary>
    [SkippableFact]
    public void Tokenizer_RoundTrips_TextToIdsAndBack()
    {
        Skip.If(_fixture.Engine is null, "Set LITERTLM_TEST_MODEL to a .litertlm file to run.");
        const string text = "The quick brown fox.";

        int[] ids = _fixture.Engine!.Tokenize(text);
        Assert.NotEmpty(ids);

        string restored = _fixture.Engine!.Detokenize(ids);
        // SentencePiece-style tokenizers normalize leading-space markers, so assert the words survive
        // rather than exact equality. "quick" and "fox" are common single tokens.
        Assert.Contains("quick", restored, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("fox", restored, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Token counting is pure and monotone: the same text always tokenizes to the same ids, a longer
    /// prompt yields at least as many ids as a strict prefix, and the empty string tokenizes without
    /// error. This is the prompt-budgeting use case — measure a prompt's token cost before sending,
    /// no inference required. Skipped unless LITERTLM_TEST_MODEL is set.
    /// </summary>
    [SkippableFact]
    public void Tokenizer_TokenCount_IsDeterministicAndMonotone()
    {
        Skip.If(_fixture.Engine is null, "Set LITERTLM_TEST_MODEL to a .litertlm file to run.");
        LiteRtEngine engine = _fixture.Engine!;

        int[] shortIds = engine.Tokenize("Hello");
        int[] longIds = engine.Tokenize("Hello, world, this is a longer sentence.");

        Assert.NotEmpty(shortIds);
        Assert.Equal(shortIds, engine.Tokenize("Hello")); // pure: same input → same ids
        Assert.True(longIds.Length > shortIds.Length,
            $"A longer prompt should not tokenize to fewer ids (short {shortIds.Length}, long {longIds.Length}).");

        // The empty string must not throw; it yields zero or only special tokens.
        int[] empty = engine.Tokenize("");
        Assert.True(empty.Length >= 0);
    }

    /// <summary>
    /// Start/stop tokens: a chat model reports its stop (EOS / end-of-turn) tokens, each carrying a
    /// non-empty value (a literal string or a token-id sequence). The start (BOS) token is optional;
    /// the call must not throw and, when present, must also carry a value. Proves the
    /// engine_get_start_token / engine_get_stop_tokens / token_union(s)_* bindings wire through.
    /// Skipped unless LITERTLM_TEST_MODEL is set.
    /// </summary>
    [SkippableFact]
    public void Tokenizer_StopTokens_AreReported()
    {
        Skip.If(_fixture.Engine is null, "Set LITERTLM_TEST_MODEL to a .litertlm file to run.");
        LiteRtEngine engine = _fixture.Engine!;

        IReadOnlyList<LiteRtTokenUnion> stops = engine.GetStopTokens();
        Assert.NotEmpty(stops);
        Assert.All(stops, s => Assert.True(HasValue(s), $"A stop token should carry a non-empty value (kind={s.Kind})."));

        // The start token is optional; the call must not throw and, if present, must carry a value.
        LiteRtTokenUnion? start = engine.GetStartToken();
        if (start is not null)
            Assert.True(HasValue(start), $"A reported start token should carry a value (kind={start.Kind}).");

        static bool HasValue(LiteRtTokenUnion t) =>
            (t.Kind == LiteRtTokenKind.String && !string.IsNullOrEmpty(t.Text)) ||
            (t.Kind == LiteRtTokenKind.Ids && t.Ids.Count > 0);
    }

    /// <summary>
    /// Prompt rendering: <see cref="LiteRtConversation.RenderMessage"/> returns the exact templated
    /// prompt for a message without sending it (conversation state is unchanged), and the rendered text
    /// contains the user's words. Tokenizing the rendered prompt then gives its exact cost — the
    /// render + tokenize combo for prompt budgeting. Skipped unless LITERTLM_TEST_MODEL is set.
    /// </summary>
    [SkippableFact]
    public void RenderMessage_ReturnsTemplatedPrompt_WithoutSending()
    {
        Skip.If(_fixture.Engine is null, "Set LITERTLM_TEST_MODEL to a .litertlm file to run.");

        using var conv = _fixture.Engine!.CreateConversation();
        int before = conv.TokenCount;

        string rendered = conv.RenderMessage("Hello, world!");
        Assert.False(string.IsNullOrEmpty(rendered));
        Assert.Contains("Hello, world!", rendered);
        // Rendering only templates the message; it does not prefill, so the KV cache is untouched.
        Assert.Equal(before, conv.TokenCount);

        // The render + tokenize combo measures the exact templated cost (chat template included).
        Assert.NotEmpty(_fixture.Engine!.Tokenize(rendered));
    }

    /// <summary>
    /// Preface rendering: <see cref="LiteRtConversation.RenderPreface"/> returns the templated preamble
    /// (system message + tools + history) without sending, and does not change conversation state. A
    /// conversation created with a system message renders a non-empty preface that includes the system
    /// text; a bare conversation renders without throwing. Skipped
    /// unless LITERTLM_TEST_MODEL is set.
    /// </summary>
    [SkippableFact]
    public void RenderPreface_ReturnsTemplatedPreamble_WithoutSending()
    {
        Skip.If(_fixture.Engine is null, "Set LITERTLM_TEST_MODEL to a .litertlm file to run.");

        using var conv = _fixture.Engine!.CreateConversation(new LiteRtConversationOptions
        {
            SystemMessage = "You are a helpful pirate. Always answer in pirate speak.",
        });
        int before = conv.TokenCount;

        string preface = conv.RenderPreface();
        Assert.False(string.IsNullOrEmpty(preface));
        // The system message should appear (verbatim or reworded by the template — assert on a distinctive
        // word that the template cannot drop without losing the instruction).
        Assert.Contains("pirate", preface, StringComparison.OrdinalIgnoreCase);
        // Rendering only templates the preface; it does not prefill, so the KV cache is untouched.
        Assert.Equal(before, conv.TokenCount);
    }

    /// <summary>
    /// LoRA negative coverage: a conversation created with a <see cref="LiteRtConversationOptions.LoraPath"/>
    /// pointing at a nonexistent file must fail with a coherent <see cref="LiteRtException"/> at creation
    /// (the native side opens the adapter file at set time), not crash the process. The success path is
    /// asserted by <see cref="LoraTextAdapterTests"/>. Skipped unless LITERTLM_TEST_MODEL is set.
    /// </summary>
    [SkippableFact]
    public void Lora_NonexistentAdapterPath_ThrowsCoherentException()
    {
        Skip.If(_fixture.Engine is null, "Set LITERTLM_TEST_MODEL to a .litertlm file to run.");

        string bogus = Path.Combine(Path.GetTempPath(), $"no-such-lora-{Guid.NewGuid():N}.litertlm");
        var ex = Assert.Throws<LiteRtException>(() => _fixture.Engine!.CreateConversation(
            new LiteRtConversationOptions { LoraPath = bogus }));

        // The message must name the failing native call and the offending path so the cause is obvious.
        Assert.Contains("lora", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(bogus, ex.Message);
    }

    /// <summary>
    /// Sending an image to an engine that was NOT loaded with a vision backend fails with the runtime's
    /// own reason ("Vision executor should not be null", with its status) plus the binding's actionable
    /// guidance. The shared fixture engine has no vision backend (and a small context), so this is the
    /// exact misuse a developer hits first; the message must name the likely causes (VisionBackend,
    /// MaxNumTokens). A real PNG keeps the failure on the missing encoder: since v0.18.0 the runtime
    /// decodes the image first, so invalid bytes fail earlier with their own reason. Skipped unless
    /// LITERTLM_TEST_MODEL is set.
    /// </summary>
    [SkippableFact]
    public void Multimodal_SendWithoutVisionBackend_ThrowsHelpfulError()
    {
        Skip.If(_fixture.Engine is null, "Set LITERTLM_TEST_MODEL to a .litertlm file to run.");

        using var conv = _fixture.Engine!.CreateConversation();
        var ex = Assert.Throws<LiteRtException>(() => conv.Send(
            "Describe this image.", [LiteRtAttachment.Image(Convert.FromBase64String(MultimodalModelTests.RedPngBase64))]));

        Assert.NotNull(ex.StatusCode);
        Assert.Contains("executor should not be null", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("VisionBackend", ex.Message);
        Assert.Contains("MaxNumTokens", ex.Message);
    }

    /// <summary>
    /// Per-send MaxOutputTokens override (v0.14.0 optional_args): with the same long-generation prompt,
    /// a send capped at 8 tokens must consume clearly fewer KV tokens than an uncapped send under a
    /// generous conversation-level cap — the prompt-token cost is identical on both sides, so the
    /// TokenCount difference isolates the decode length and proves the per-send value overrode the
    /// session value (session_advanced resolves per-send over session config).
    /// </summary>
    [SkippableFact]
    public void SendOptions_MaxOutputTokens_CapsSingleSend()
    {
        Skip.If(_fixture.Engine is null, "Set LITERTLM_TEST_MODEL to a .litertlm file to run.");

        const string prompt = "Write a very long, detailed story about a sea voyage, at least 400 words.";
        var options = new LiteRtConversationOptions { MaxOutputTokens = 256 };

        int uncappedTokens;
        using (var uncapped = _fixture.Engine!.CreateConversation(options))
        {
            uncapped.Send(prompt);
            uncappedTokens = uncapped.TokenCount;
        }

        int cappedTokens;
        using (var capped = _fixture.Engine!.CreateConversation(options))
        {
            var response = capped.Send(prompt, attachments: null, new LiteRtSendOptions { MaxOutputTokens = 8 });
            cappedTokens = capped.TokenCount;
            Assert.False(string.IsNullOrEmpty(response.Text), "Capped send produced no text at all.");
        }

        // The uncapped side decodes toward 256 tokens; the capped side stops at 8. Requiring a ≥64-token
        // gap keeps the assertion robust to template/count noise while being impossible if the per-send
        // cap was ignored (both sides would then decode to the same 256 ceiling).
        Assert.True(uncappedTokens - cappedTokens >= 64,
            $"Per-send cap had no effect: uncapped={uncappedTokens}, capped={cappedTokens}.");
    }

    /// <summary>
    /// Function-calling loop WITHOUT constrained decoding: the model's free-form tool call is parsed
    /// and executed (arguments are not grammar-constrained on this path).
    /// </summary>
    [SkippableFact]
    public void ToolCalling_Unconstrained_Loop_ExecutesTool()
    {
        SkipUnlessToolTestsEnabled();
        RunToolCallingLoop(constrainedDecoding: false);
    }

    /// <summary>
    /// Function-calling loop WITH constrained decoding, end to end on every OS. Until the official
    /// v0.16.0 prebuilts this asserted a <c>PlatformNotSupportedException</c> on linux-x64 (the
    /// separately shipped constraint provider crashed there, LiteRT-LM#2149); the official build
    /// embeds the provider and the guard is gone.
    /// </summary>
    [SkippableFact]
    public void ToolCalling_Constrained_Loop_ExecutesTool()
    {
        SkipUnlessToolTestsEnabled();
        RunToolCallingLoop(constrainedDecoding: true);
    }

    /// <summary>
    /// StreamToolCalls: with the flag on, the streaming path yields raw ToolCallDelta progress
    /// fragments while the model generates the tool call, and the complete parsed ToolCall chunk
    /// still arrives after them; concatenated deltas must correspond to the same call.
    /// </summary>
    [SkippableFact]
    public async Task ToolCalling_StreamToolCalls_YieldsDeltasBeforeCompleteCall()
    {
        SkipUnlessToolTestsEnabled();

        using var conv = _fixture.Engine!.CreateConversation(new LiteRtConversationOptions
        {
            SystemMessage = "Use tools when needed.",
            MaxOutputTokens = 128,
            StreamToolCalls = true,
            Tools =
            [
                new LiteRtTool("get_current_weather", "Get the current weather for a city.",
                    """{"type":"object","properties":{"location":{"type":"string"}},"required":["location"]}"""),
            ],
        });

        // Contract-guaranteed: within one tool-call block the native side flushes the channel deltas
        // BEFORE emitting the parsed call (two separate callback invocations). NOT guaranteed: a model
        // may emit several tool-call blocks in one turn, in which case later deltas legitimately follow
        // an earlier complete call — so assert "the FIRST parsed call was preceded by ≥1 delta" rather
        // than "no delta ever follows a call".
        var deltas = new System.Text.StringBuilder();
        LiteRtStreamChunk? firstCall = null;
        int deltasBeforeFirstCall = 0;
        await foreach (var chunk in conv.SendStreamingAsync("What's the weather in Tokyo?"))
        {
            if (chunk.Kind == LiteRtStreamChunkKind.ToolCallDelta)
            {
                deltas.Append(chunk.Text);
                if (firstCall is null)
                    deltasBeforeFirstCall++;
            }
            else if (chunk.Kind == LiteRtStreamChunkKind.ToolCall)
            {
                firstCall ??= chunk;
            }
        }

        Assert.NotNull(firstCall);
        Assert.Equal("get_current_weather", firstCall.Value.ToolCalls[0].Name);
        Assert.True(deltasBeforeFirstCall > 0, "Expected at least one ToolCallDelta chunk before the first parsed call.");
        // Model-dependent (not a native guarantee): typical templates serialize the call as JSON that
        // names the function, so the concatenated raw deltas should mention it.
        Assert.Contains("get_current_weather", deltas.ToString());
    }

    /// <summary>
    /// Gated on LITERTLM_TEST_TOOLS=1 because the conversation-config path access-violates on
    /// version-skewed binaries (e.g. community native-v0.12.0-a) — only run with a
    /// version-matched build in runtimes/&lt;rid&gt;/native.
    /// </summary>
    private void SkipUnlessToolTestsEnabled()
        => Skip.If(_fixture.Engine is null || Environment.GetEnvironmentVariable("LITERTLM_TEST_TOOLS") != "1",
            "Set LITERTLM_TEST_TOOLS=1 (and LITERTLM_TEST_MODEL with a version-matched binary) to run.");

    private void RunToolCallingLoop(bool constrainedDecoding)
    {
        using var conv = _fixture.Engine!.CreateConversation(new LiteRtConversationOptions
        {
            SystemMessage = "Use tools when needed.",
            EnableConstrainedDecoding = constrainedDecoding,
            MaxOutputTokens = 128,
            Tools =
            [
                new LiteRtTool("get_current_weather", "Get the current weather for a city.",
                    """{"type":"object","properties":{"location":{"type":"string"}},"required":["location"]}"""),
            ],
        });

        var response = conv.Send("What's the weather in Tokyo?");
        Assert.True(response.IsToolCall, $"Expected a tool call. Raw: {response.RawJson}");
        Assert.Equal("get_current_weather", response.ToolCalls[0].Name);

        var final = conv.SendToolResults(
            [new LiteRtToolResult("get_current_weather", """{"temperature":15,"unit":"celsius"}""")]);
        Assert.False(string.IsNullOrWhiteSpace(final.Text), $"Expected a final text answer. Raw: {final.RawJson}");
    }
}

/// <summary>
/// A/B benchmark for speculative decoding: measures decode throughput (via the native benchmark
/// API) with the MTP drafter OFF vs ON, on the same fixed prompt, and confirms both runs still
/// produce coherent, non-empty text. The speedup ratio is logged for the docs/CI record.
/// <para>
/// Sampler note: both runs use the same seeded TopP sampler, and with speculative decoding a sampled
/// reply can differ from the plain one for the same seed (measured on LiteRT-LM v0.20.0, CPU), so the test
/// asserts coherence and measured throughput (the real deliverable) and logs both outputs rather than
/// asserting equality.
/// </para>
/// <para>
/// This class loads its OWN engines (it does NOT take <see cref="EngineFixture"/>) and disposes each
/// before loading the next, so only one engine is ever alive — required because these engines do not
/// opt in to coexisting (<see cref="LiteRtEngineOptions.AllowMultipleEngines"/>). Safe to coexist with <see cref="ModelTests"/>: the assembly disables test
/// parallelization (see AssemblyInfo.cs), so classes run one at a time and the shared fixture engine
/// is never alive while this runs.
/// </para>
/// Gated on <c>LITERTLM_TEST_BENCH=1</c> (in addition to <c>LITERTLM_TEST_MODEL</c>) because it loads
/// the model twice — only worth it against a known MTP-capable model such as gemma-4-E2B-it.
/// </summary>
public sealed class SpeculativeDecodingBenchmarkTests(ITestOutputHelper output)
{
    private readonly ITestOutputHelper _output = output;

    // Reliably generates a sustained answer so decode throughput is measurable over many tokens.
    private const string Prompt = "Write a detailed paragraph about the history of the printing press.";
    private const int MaxOutputTokens = 128;

    [SkippableFact]
    public void SpeculativeDecoding_MeasuresDecode_AndProducesText()
    {
        string? model = Environment.GetEnvironmentVariable("LITERTLM_TEST_MODEL");
        Skip.If(string.IsNullOrEmpty(model) || !File.Exists(model)
                || Environment.GetEnvironmentVariable("LITERTLM_TEST_BENCH") != "1",
            "Set LITERTLM_TEST_BENCH=1 and LITERTLM_TEST_MODEL to an MTP-capable .litertlm file to run.");

        string backend = Environment.GetEnvironmentVariable("LITERTLM_TEST_BACKEND") ?? "cpu";

        Result baseline = Measure(model!, backend, speculative: false);
        Result spec = Measure(model!, backend, speculative: true);

        double ratio = baseline.DecodeTps > 0 ? spec.DecodeTps / baseline.DecodeTps : 0;

        // Emit a Markdown row so the weekly CI log (and a copy/paste into docs/speculative-decoding.md)
        // captures the measured speedup per backend.
        string table =
            "| backend | spec off decode tok/s | spec on decode tok/s | speedup | TTFT off | TTFT on |\n"
            + "|---|---:|---:|---:|---:|---:|\n"
            + $"| {backend} | {baseline.DecodeTps:F1} | {spec.DecodeTps:F1} | {ratio:F2}x | {baseline.Ttft:F2}s | {spec.Ttft:F2}s |";
        _output.WriteLine(table);
        _output.WriteLine($"spec OFF output: {baseline.Text}");
        _output.WriteLine($"spec ON  output: {spec.Text}");

        // On GitHub Actions, also append the row to the job's step summary: the CI runs at
        // verbosity=normal, which swallows ITestOutputHelper output for passing tests, so the numbers
        // would otherwise be lost. This lands them on the run's Summary page instead.
        string? stepSummary = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY");
        if (!string.IsNullOrEmpty(stepSummary))
            File.AppendAllText(stepSummary, $"### Speculative decoding A/B — {backend}\n\n{table}\n\n");

        // The benchmark API must actually report decode throughput on both runs (proves the binding
        // and that benchmark instrumentation is wired through engine creation).
        Assert.True(baseline.DecodeTps > 0, "No decode throughput recorded with speculative decoding OFF.");
        Assert.True(spec.DecodeTps > 0, "No decode throughput recorded with speculative decoding ON.");

        // Coherence: speculative decoding must still produce real text (not empty, not a degenerate
        // single-character repetition). We do NOT assert equality — TopP sampling is stochastic.
        AssertCoherent(baseline.Text, "speculative OFF");
        AssertCoherent(spec.Text, "speculative ON");

        // Effectiveness is informational: on desktop CPU and GPU the drafter costs more than it saves for
        // gemma-4-E2B (docs/speculative-decoding.md), so a ratio below 1x is expected there.
        if (ratio < 1.0)
            _output.WriteLine(
                $"Speculative decoding slowed decode down (ratio {ratio:F2}x), as measured on desktop CPU and GPU.");
    }

    private static Result Measure(string model, string backend, bool speculative)
    {
        LiteRtEngine.SetMinLogLevel(3);
        using var engine = LiteRtEngine.Load(new LiteRtEngineOptions
        {
            ModelPath = model,
            Backend = LiteRtBackend.Parse(backend),
            MaxNumTokens = 2048,
            EnableBenchmark = true,
            SpeculativeDecoding = speculative ? new() { Mode = LiteRtSpeculativeDecodingMode.On } : null,
            // The default disk cache on both legs, as an app would run (the v0.13.1 drafter cache
            // collision on WebGPU, upstream #2572, is fixed since v0.14.0).
        });
        using var conv = engine.CreateConversation(new LiteRtConversationOptions
        {
            // A fixed seed keeps each run reproducible. The speculative and plain replies can differ for
            // one seed, so coherence, not byte-equality, is what the test checks.
            Sampler = new LiteRtSamplerParams { Strategy = LiteRtSamplerType.TopP, TopK = 40, TopP = 0.95f, Temperature = 1.0f, Seed = 42 },
            MaxOutputTokens = MaxOutputTokens,
        });

        LiteRtResponse response = conv.Send(Prompt);
        LiteRtBenchmarkInfo? bench = conv.GetBenchmarkInfo();
        return new Result(
            response.Text ?? string.Empty,
            bench?.LastDecodeTokensPerSecond ?? 0,
            bench?.TimeToFirstTokenSeconds ?? 0);
    } // engine disposed here → the next Measure may load its own

    private static void AssertCoherent(string text, string label)
    {
        Assert.False(string.IsNullOrWhiteSpace(text), $"Empty response ({label}).");
        Assert.True(text.Trim().Length >= 16, $"Response too short to be coherent ({label}): {text}");
        Assert.True(text.Distinct().Count() > 3, $"Degenerate response ({label}): {text}");
    }

    private readonly record struct Result(string Text, double DecodeTps, double Ttft);
}

/// <summary>
/// Model-backed multimodal tests: send an image (and, gated separately, audio) attachment through the
/// high-level conversation API and prove it is actually ingested by the model's vision/audio encoder.
/// <para>
/// The proof is <b>deterministic and model-agnostic</b>: an image/audio attachment expands to a block
/// of encoder tokens, so a turn that carries one prefills strictly more tokens than the same text-only
/// prompt. We cap <see cref="LiteRtConversationOptions.MaxOutputTokens"/> small so decode can't mask
/// the difference, and we assert on the token delta + a non-empty reply rather than on the model's
/// exact words (a tiny model's description is not reliable enough to hard-assert). The actual reply is
/// logged for the record.
/// </para>
/// <para>
/// Loads its OWN engine (with the vision/audio backend enabled), like
/// <see cref="SpeculativeDecodingBenchmarkTests"/> — the shared <see cref="EngineFixture"/> has no
/// modality configured, and only one engine may be alive at a time (the assembly disables test
/// parallelization, so this never races the fixture engine). Gated on <c>LITERTLM_TEST_VISION=1</c> (in
/// addition to <c>LITERTLM_TEST_MODEL</c>) because it needs a vision/audio-capable model such as
/// gemma-4-E2B-it; on a text-only model the engine load would not configure the encoder.
/// </para>
/// </summary>
public sealed class MultimodalModelTests(ITestOutputHelper output)
{
    private readonly ITestOutputHelper _output = output;

    // A 64x64 solid red PNG (246 bytes), generated once and embedded so the test is self-contained
    // and runs cross-platform in CI with no fixture file.
    internal const string RedPngBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAEAAAABACAYAAACqaXHeAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJ" +
        "cEhZcwAADsMAAA7DAcdvqGQAAACLSURBVHhe7dAhAQBADIDAJVn/UN9l76kA4gySebtnNgw2DWCwaQCDTQMYbBrA" +
        "YNMABpsGMNg0gMGmAQw2DWCwaQCDTQMYbBrAYNMABpsGMNg0gMGmAQw2DWCwaQCDTQMYbBrAYNMABpsGMNg0gMGm" +
        "AQw2DWCwaQCDTQMYbBrAYNMABpsGMNg0gMHmA+xncfBUukEyAAAAAElFTkSuQmCC";

    private const string Prompt = "What is the main color of this image? Answer with a single word.";

    [SkippableFact]
    public void Vision_ImageAttachment_IsIngestedByTheEncoder()
    {
        string? model = Environment.GetEnvironmentVariable("LITERTLM_TEST_MODEL");
        Skip.If(string.IsNullOrEmpty(model) || !File.Exists(model)
                || Environment.GetEnvironmentVariable("LITERTLM_TEST_VISION") != "1",
            "Set LITERTLM_TEST_VISION=1 and LITERTLM_TEST_MODEL to a vision-capable .litertlm (e.g. gemma-4-E2B-it) to run.");

        byte[] image = Convert.FromBase64String(RedPngBase64);
        (int textTokens, int mediaTokens, string reply) =
            RunModalityProbe(model!, vision: true, audio: false, "Describe this. ", LiteRtAttachment.Image(image));

        _output.WriteLine($"vision: text-only prefill={textTokens} tokens, with-image={mediaTokens} tokens");
        _output.WriteLine($"vision reply: {reply}");
        if (reply.Contains("red", StringComparison.OrdinalIgnoreCase))
            _output.WriteLine("vision reply correctly identified the color (informational).");

        Assert.True(mediaTokens > textTokens,
            $"Expected the image to add vision tokens (text {textTokens} vs image {mediaTokens}). " +
            "If equal, the image did not reach the vision encoder — check VisionBackend / the native build.");
    }

    [SkippableFact]
    public void Vision_ImageInRestoredHistory_IsReEncoded()
    {
        string? model = Environment.GetEnvironmentVariable("LITERTLM_TEST_MODEL");
        Skip.If(string.IsNullOrEmpty(model) || !File.Exists(model)
                || Environment.GetEnvironmentVariable("LITERTLM_TEST_VISION") != "1",
            "Set LITERTLM_TEST_VISION=1 and LITERTLM_TEST_MODEL to a vision-capable .litertlm to run.");

        LiteRtEngine.SetMinLogLevel(3);
        using var engine = LiteRtEngine.Load(new LiteRtEngineOptions
        {
            ModelPath = model!, Backend = LiteRtBackend.Cpu, VisionBackend = LiteRtBackend.Cpu, MaxNumTokens = 4096,
        });

        byte[] redPng = Convert.FromBase64String(RedPngBase64);
        // Two histories differing only by an image attachment on the first user turn, restored via the
        // TYPED History (LiteRtMessage.User(text, attachments)). History prefill is lazy (runs on the first
        // send), so compare the post-send KV-cache size: a ~256-token delta proves the typed Attachments
        // are serialized into history and re-encoded by the vision encoder.
        var imgHistory = new List<LiteRtMessage>
        {
            LiteRtMessage.User("Here is a picture, please remember it.", [LiteRtAttachment.Image(redPng)]),
            LiteRtMessage.Model("Okay."),
        };
        var textHistory = new List<LiteRtMessage>
        {
            LiteRtMessage.User("Here is a picture, please remember it."),
            LiteRtMessage.Model("Okay."),
        };
        const string followUp = "What is the main color of the picture I showed you? Answer with one word.";

        int withImage, textOnly;
        string imgReply;
        using (var c1 = engine.CreateConversation(new LiteRtConversationOptions { History = imgHistory }))
        {
            imgReply = c1.Send(followUp).Text ?? "";
            withImage = c1.TokenCount;
        }
        using (var c2 = engine.CreateConversation(new LiteRtConversationOptions { History = textHistory }))
        {
            c2.Send(followUp);
            textOnly = c2.TokenCount;
        }

        _output.WriteLine($"image-history tokens={withImage} (reply: {imgReply}); text-history tokens={textOnly}; delta={withImage - textOnly}");
        Assert.True(withImage > textOnly + 100,
            $"Expected the restored history image to add ~256 vision tokens (image {withImage} vs text {textOnly}); " +
            "the typed Attachments were not re-encoded into the restored history.");
    }

    [SkippableFact]
    public void Audio_AudioAttachment_IsIngestedByTheEncoder()
    {
        string? model = Environment.GetEnvironmentVariable("LITERTLM_TEST_MODEL");
        Skip.If(string.IsNullOrEmpty(model) || !File.Exists(model)
                || Environment.GetEnvironmentVariable("LITERTLM_TEST_VISION") != "1",
            "Set LITERTLM_TEST_VISION=1 and LITERTLM_TEST_MODEL to an audio-capable .litertlm (e.g. gemma-4-E2B-it) to run.");

        byte[] mp3 = LoadEmbedded("countdown.mp3"); // a real spoken 5->0 countdown (embedded resource)
        string backend = Environment.GetEnvironmentVariable("LITERTLM_TEST_BACKEND") ?? "cpu";

        int textTokens, mediaTokens;
        string reply;
        try
        {
            (textTokens, mediaTokens, reply) = RunModalityProbe(model!, vision: false, audio: true,
                "Transcribe the spoken words in this audio clip.", LiteRtAttachment.Audio(mp3));
        }
        catch (LiteRtException ex) when (backend == "gpu")
        {
            // The gemma-4 files published until 2026-12-13 allow audio on CPU only ("Audio backend constraint
            // mismatch. Model requires one of [cpu]"), so audio=gpu fails engine creation with them on any
            // platform. Record it as a skip rather than failing the GPU leg. The E2B file rebuilt on
            // 2026-12-14 declares GPU too, and this test passes with it on win-x64.
            Skip.If(true, $"audio on the GPU backend did not initialize (expected when the model allows audio on CPU only): {ex.Message}");
            return;
        }

        _output.WriteLine($"audio (backend={backend}): text-only prefill={textTokens} tokens, with-audio={mediaTokens} tokens");
        _output.WriteLine($"audio reply: {reply}");
        bool referencesCountdown =
            new[] { "5", "4", "3", "2", "1", "0", "five", "four", "three", "two", "one", "zero", "count" }
                .Any(t => reply.Contains(t, StringComparison.OrdinalIgnoreCase));
        _output.WriteLine(referencesCountdown
            ? "audio reply references the spoken countdown (informational)."
            : "audio reply did not clearly transcribe the countdown (informational).");

        Assert.True(mediaTokens > textTokens,
            $"Expected the audio to add encoder tokens (text {textTokens} vs audio {mediaTokens}). " +
            "If equal, the audio did not reach the audio encoder — check AudioBackend / the native build.");
    }

    /// <summary>
    /// Regression guard for the multimodal footgun: a conversation created with NO options
    /// (<c>CreateConversation()</c>) on a vision-enabled engine must still ingest an image. The binding
    /// auto-attaches a session config when the engine is multimodal (the vision executor only loads when
    /// one is present), so a plain conversation can send an image without the caller setting
    /// <see cref="LiteRtConversationOptions.MaxOutputTokens"/> or a sampler. Before the fix this threw
    /// "Vision executor should not be null". Asserts a non-empty reply and that the image's ~256 vision
    /// tokens reached the KV cache. Gated on LITERTLM_TEST_VISION=1.
    /// </summary>
    [SkippableFact]
    public void Vision_BareConversation_AutoAttachesSessionConfig()
    {
        string? model = Environment.GetEnvironmentVariable("LITERTLM_TEST_MODEL");
        Skip.If(string.IsNullOrEmpty(model) || !File.Exists(model)
                || Environment.GetEnvironmentVariable("LITERTLM_TEST_VISION") != "1",
            "Set LITERTLM_TEST_VISION=1 and LITERTLM_TEST_MODEL to a vision-capable .litertlm to run.");

        string backend = Environment.GetEnvironmentVariable("LITERTLM_TEST_BACKEND") ?? "cpu";
        byte[] image = Convert.FromBase64String(RedPngBase64);

        LiteRtEngine.SetMinLogLevel(3);
        using var engine = LiteRtEngine.Load(new LiteRtEngineOptions
        {
            ModelPath = model!,
            Backend = LiteRtBackend.Parse(backend),
            VisionBackend = LiteRtBackend.Parse(backend),
            MaxNumTokens = 4096,
            Cache = backend == "gpu" ? LiteRtCache.Disabled : LiteRtCache.Default,
        });

        using var conv = engine.CreateConversation(); // NO options — would have thrown before the fix
        LiteRtResponse reply = conv.Send("What is the main color? Answer with one word.", [LiteRtAttachment.Image(image)]);

        Assert.False(string.IsNullOrWhiteSpace(reply.Text), $"Expected a reply. Raw: {reply.RawJson}");
        Assert.True(conv.TokenCount > 100,
            $"Expected the image's vision tokens in the KV cache (got {conv.TokenCount}); the encoder did not run.");
    }

    /// <summary>
    /// Loads an engine with the requested modality enabled, then prefills the same prompt twice in two
    /// fresh conversations — once text-only, once with the media attachment — and returns each turn's
    /// accumulated token count plus the multimodal reply. Output is capped so decode cannot mask the
    /// encoder-token delta. The engine is disposed before returning (one engine alive at a time).
    /// </summary>
    private static (int textTokens, int mediaTokens, string reply) RunModalityProbe(
        string model, bool vision, bool audio, string prompt, LiteRtAttachment attachment)
    {
        string backend = Environment.GetEnvironmentVariable("LITERTLM_TEST_BACKEND") ?? "cpu";

        LiteRtEngine.SetMinLogLevel(3);
        using var engine = LiteRtEngine.Load(new LiteRtEngineOptions
        {
            ModelPath = model,
            Backend = LiteRtBackend.Parse(backend),
            // Both encoders follow the main backend so a GPU run actually exercises vision/audio on GPU.
            // Vision on GPU works. Audio on GPU fails for gemma-4: the model's audio sub-model declares a
            // CPU backend constraint ("Audio backend constraint mismatch. Model requires one of [cpu]"),
            // so engine_create returns null with audio=gpu — on ANY platform, not just win-x64. The audio
            // test treats that GPU-load failure as a recorded skip; the macOS GPU CI leg confirms the
            // constraint is the model's, not platform-specific.
            VisionBackend = vision ? LiteRtBackend.Parse(backend) : null,
            AudioBackend = audio ? LiteRtBackend.Parse(backend) : null,
            MaxNumTokens = 4096,
            // Desktop GPU + multimodal: keep the disk cache off (same shared-cache family as the MTP
            // weight-cache bug); harmless on CPU.
            Cache = backend == "gpu" ? LiteRtCache.Disabled : LiteRtCache.Default,
        });

        // Small output cap so the attachment's encoder-token block dominates any decode-length
        // difference between the two replies.
        var opts = new LiteRtConversationOptions { MaxOutputTokens = 16 };

        int textTokens;
        using (var textOnly = engine.CreateConversation(opts))
        {
            textOnly.Send(prompt);
            textTokens = textOnly.TokenCount;
        }

        using var withMedia = engine.CreateConversation(opts);
        LiteRtResponse reply = withMedia.Send(prompt, [attachment]);
        return (textTokens, withMedia.TokenCount, reply.Text ?? string.Empty);
    }

    /// <summary>Reads an embedded test resource (by its <c>LogicalName</c>) into a byte array.</summary>
    private static byte[] LoadEmbedded(string logicalName)
    {
        using Stream s = typeof(MultimodalModelTests).Assembly.GetManifestResourceStream(logicalName)
            ?? throw new InvalidOperationException($"Embedded resource '{logicalName}' not found.");
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }
}

/// <summary>
/// Engine tuning settings (`LiteRtEngineOptions.ParallelFileSectionLoading` / `ActivationDataType` /
/// `PrefillChunkSize`) wire through engine creation and the model still loads and generates coherent
/// text with them applied. The effects (load speed, prefill memory, precision) are not deterministically
/// assertable, so this is a smoke test that the bindings are correct and harmless. Loads its OWN engine
/// (one engine alive at a time; the assembly disables parallelization). Skipped unless
/// LITERTLM_TEST_MODEL is set; runs on LITERTLM_TEST_BACKEND (the CPU-only knobs only on CPU).
/// </summary>
public sealed class EngineTuningTests(ITestOutputHelper output)
{
    /// <summary>The opt-outs from the Float32 default: Float16, and <c>null</c> (no native call, the runtime's
    /// choice). The GPU backend reads the setting; the CPU backend ignores it.</summary>
    [SkippableTheory]
    [InlineData(LiteRtActivationDataType.Float16)]
    [InlineData(null)]
    public void TuningSettings_Apply_AndInferenceStillWorks(LiteRtActivationDataType? activation)
    {
        string? model = Environment.GetEnvironmentVariable("LITERTLM_TEST_MODEL");
        Skip.If(string.IsNullOrEmpty(model) || !File.Exists(model),
            "Set LITERTLM_TEST_MODEL to a .litertlm file to run.");
        LiteRtBackend backend = LiteRtBackend.Parse(Environment.GetEnvironmentVariable("LITERTLM_TEST_BACKEND") ?? "cpu");
        bool cpu = backend == LiteRtBackend.Cpu;

        LiteRtEngine.SetMinLogLevel(3);
        using var engine = LiteRtEngine.Load(new LiteRtEngineOptions
        {
            ModelPath = model!,
            Backend = backend,
            MaxNumTokens = 2048,
            ParallelFileSectionLoading = false,                 // load sections sequentially
            PrefillChunkSize = cpu ? 128 : 0,                   // CPU prefill chunking
            ActivationDataType = activation,
            NumThreads = cpu ? 4 : null,                        // explicit CPU executor thread count (v0.14.0)
        });

        using var conv = engine.CreateConversation();
        var reply = conv.Send("Reply with one short sentence: what is the capital of France?");
        Assert.True(reply.Text?.Contains("Paris", StringComparison.OrdinalIgnoreCase) == true,
            $"Expected Paris with tuning settings applied. Raw: {reply.RawJson}");
    }

    /// <summary>
    /// Synthetic benchmark: <see cref="LiteRtEngineOptions.BenchmarkPrefillTokens"/> /
    /// <see cref="LiteRtEngineOptions.BenchmarkDecodeTokens"/> make a send measure throughput at FIXED
    /// token counts (the prompt is padded/truncated to the prefill count; decode runs exactly the decode
    /// count, ignoring the stop token), so <see cref="LiteRtConversation.GetBenchmarkInfo"/> reports those
    /// counts regardless of the prompt — a content-independent device benchmark. The reply is not a real
    /// answer. Loads its own engine. Skipped unless LITERTLM_TEST_MODEL is set.
    /// </summary>
    [SkippableFact]
    public void SyntheticBenchmark_FakeTokens_DriveFixedCounts()
    {
        string? model = Environment.GetEnvironmentVariable("LITERTLM_TEST_MODEL");
        Skip.If(string.IsNullOrEmpty(model) || !File.Exists(model),
            "Set LITERTLM_TEST_MODEL to a .litertlm file to run.");

        LiteRtEngine.SetMinLogLevel(3);
        using var engine = LiteRtEngine.Load(new LiteRtEngineOptions
        {
            ModelPath = model!,
            Backend = LiteRtBackend.Cpu,
            MaxNumTokens = 2048,
            EnableBenchmark = true,
            BenchmarkPrefillTokens = 256,   // the prompt is padded/truncated to 256 tokens for prefill
            BenchmarkDecodeTokens = 64,     // decode exactly 64 tokens (ignores the stop token)
        });

        using var conv = engine.CreateConversation();
        conv.Send("Hi"); // a synthetic benchmark run, not a real reply

        LiteRtBenchmarkInfo? bench = conv.GetBenchmarkInfo();
        Assert.NotNull(bench);
        // The benchmark reflects the fixed synthetic counts, not the tiny "Hi" prompt.
        Assert.Equal(256, bench!.LastPrefillTokenCount);
        Assert.Equal(64, bench.LastDecodeTokenCount);
        Assert.True(bench.LastDecodeTokensPerSecond > 0, "Expected a decode throughput measurement.");
    }

    /// <summary>
    /// <see cref="LiteRtConversation.GetBenchmarkInfo"/> on a benchmark engine returns an info with zero turns
    /// before the first send and one prefill and one decode turn after it (the <c>null</c> of an engine loaded
    /// without <see cref="LiteRtEngineOptions.EnableBenchmark"/> is checked in
    /// <see cref="ModelTests.Chat_Blocking_ProducesText"/>). If the runtime created no
    /// benchmark info until a turn completed, the first read would be <c>null</c>; if the binding read a turn
    /// at a zero turn count, the runtime's <c>OUT_OF_RANGE</c> would make it throw <see cref="LiteRtException"/>.
    /// Skipped unless LITERTLM_TEST_MODEL is set.
    /// </summary>
    [SkippableFact]
    public void GetBenchmarkInfo_BeforeTheFirstSend_ReportsZeroTurns()
    {
        string? model = Environment.GetEnvironmentVariable("LITERTLM_TEST_MODEL");
        Skip.If(string.IsNullOrEmpty(model) || !File.Exists(model),
            "Set LITERTLM_TEST_MODEL to a .litertlm file to run.");
        LiteRtEngine.SetMinLogLevel(3);

        using (var engine = LiteRtEngine.Load(new LiteRtEngineOptions
        {
            ModelPath = model!, Backend = LiteRtBackend.Cpu, MaxNumTokens = 2048, EnableBenchmark = true,
        }))
        {
            using var conv = engine.CreateConversation(new LiteRtConversationOptions { MaxOutputTokens = 16 });

            LiteRtBenchmarkInfo? before = conv.GetBenchmarkInfo();
            output.WriteLine($"before any send: {before}");
            Assert.NotNull(before);
            Assert.Equal(0, before!.NumPrefillTurns);
            Assert.Equal(0, before.NumDecodeTurns);
            Assert.Equal(0, before.LastPrefillTokenCount);
            Assert.Equal(0, before.LastDecodeTokenCount);
            Assert.Equal(0d, before.TimeToFirstTokenSeconds);
            Assert.True(before.TotalInitTimeSeconds > 0, "Expected the init time to be set before any send.");

            conv.Send("Reply with one word: OK");
            LiteRtBenchmarkInfo? after = conv.GetBenchmarkInfo();
            output.WriteLine($"after one send: {after}");
            Assert.NotNull(after);
            Assert.Equal(1, after!.NumPrefillTurns);
            Assert.Equal(1, after.NumDecodeTurns);
            Assert.True(after.LastPrefillTokenCount > 0, "Expected the send's prefill token count.");
            Assert.True(after.LastDecodeTokenCount > 0, "Expected the send's decode token count.");
        }
    }
}

/// <summary>
/// A CANARY for suspended-conversation state preservation at the core <see cref="LiteRtEngine"/> /
/// <see cref="LiteRtConversation"/> level, no MEAI involved. Upstream LiteRT-LM v0.15.0 fixed the
/// interleaved-conversation state loss (the resource manager's context save/restore now preserves the
/// suspended conversation's KV — before that, interleaved use silently corrupted the parked one, which kept
/// our stateful mode pinned to one live conversation and the forking hatch internal from 2026-07-10 to the
/// v0.15.0 repin). This test asserts the FIXED behavior; if it ever fails again, upstream regressed and the
/// multi-conversation surface (<see cref="LiteRtLmSharp.Extensions.AI.LiteRtStatefulConversationOptions.MaxLiveConversations"/>,
/// <see cref="LiteRtLmSharp.Extensions.AI.LiteRtConversationBranching"/>) must be re-parked — see the
/// 382e369 parking commit for the shape of that mitigation. Loads its own engine (one engine alive at a
/// time; the assembly disables parallelization). Skipped unless LITERTLM_TEST_MODEL is set.
/// </summary>
public sealed class UpstreamSuspendedStateSentinelTests
{
    /// <summary>
    /// Interleave two live conversations from one engine: seed a fact on A, advance B, then ask A for the
    /// fact. With suspended-state preservation working, A recalls the number even though B
    /// advanced in between. (Until v0.15.0 this test asserted the OPPOSITE — the loss — as the tripwire that
    /// told us the day upstream fixed it. It fired on 2026-08-09.)
    /// </summary>
    [SkippableFact]
    public void Upstream_InterleavedConversations_PreserveSuspendedState_Canary()
    {
        string? model = Environment.GetEnvironmentVariable("LITERTLM_TEST_MODEL");
        Skip.If(string.IsNullOrEmpty(model) || !File.Exists(model),
            "Set LITERTLM_TEST_MODEL to a .litertlm file to run.");

        LiteRtEngine.SetMinLogLevel(3);
        using var engine = LiteRtEngine.Load(new LiteRtEngineOptions
        {
            ModelPath = model!,
            Backend = LiteRtBackend.Cpu,
            MaxNumTokens = 2048,
        });

        // Two live conversations on the same engine.
        using var convA = engine.CreateConversation();
        using var convB = engine.CreateConversation();

        // Seed a fact on A, then ADVANCE B (the interleaving that corrupts A's suspended state upstream).
        convA.Send("Remember this: my lucky number is 42. Acknowledge briefly.");
        convB.Send("Hello — please introduce yourself in one short sentence.");

        // Ask A for the fact: with suspended state preserved, A recalls it despite B's interleaved turn.
        var reply = convA.Send("What is my lucky number? Answer with just the number.");

        Assert.Contains("42", reply.Text, StringComparison.Ordinal);
    }
}

/// <summary>
/// Text LoRA end to end on the upstream LoRA test bundle: with a LoRA-enabled model and a valid adapter,
/// <see cref="LiteRtConversationOptions.LoraPath"/> is accepted at conversation creation and changes what the
/// model generates. Until LiteRT-LM v0.15.0 the runtime rejected every text adapter at the first generation
/// ("Lora is not supported", b/462499294) and this class pinned that stub; v0.16.0 implements it, so the test
/// now asserts the positive path. Complements <c>Lora_NonexistentAdapterPath_ThrowsCoherentException</c>
/// (the bad-path failure). Requires the upstream artifacts <c>test_lm_lora.litertlm</c>,
/// <c>test_lora_rank32_f16_all_ones.tflite</c> and <c>test_lora_rank32_f16_all_twos.tflite</c> NEXT TO the
/// LITERTLM_TEST_MODEL file (gitignored); skipped unless all three exist. Loads its own engines.
/// </summary>
public sealed class LoraTextAdapterTests
{
    private const string Prompt = "Say hello in four words.";
    private const string MissingArtifacts =
        "Place test_lm_lora.litertlm, test_lora_rank32_f16_all_ones.tflite and test_lora_rank32_f16_all_twos.tflite " +
        "(upstream runtime/testdata) next to LITERTLM_TEST_MODEL to run.";

    /// <summary>Upstream's LoRA test artifacts next to the configured test model (gitignored; CI downloads them
    /// from runtime/testdata at the pinned tag): a small LoRA-enabled bundle and two rank-32 adapters.</summary>
    private static (string LoraModel, string Ones, string Twos, string ChatModel)? Artifacts()
    {
        string? model = Environment.GetEnvironmentVariable("LITERTLM_TEST_MODEL");
        if (string.IsNullOrEmpty(model) || !File.Exists(model))
            return null;
        string dir = Path.GetDirectoryName(Path.GetFullPath(model))!;
        string loraModel = Path.Combine(dir, "test_lm_lora.litertlm");
        string ones = Path.Combine(dir, "test_lora_rank32_f16_all_ones.tflite");
        string twos = Path.Combine(dir, "test_lora_rank32_f16_all_twos.tflite");
        return File.Exists(loraModel) && File.Exists(ones) && File.Exists(twos) ? (loraModel, ones, twos, model) : null;
    }

    // The test bundle is a static 32-token model: MaxNumTokens stays unset so the engine sizes the context
    // from the model.
    private static LiteRtEngine LoadLoraEngine(string loraModel) => LiteRtEngine.Load(new LiteRtEngineOptions
    {
        ModelPath = loraModel, Backend = LiteRtBackend.Cpu, LoraRank = 32,
    });

    private static string Generate(LiteRtEngine engine, string? adapter)
    {
        using var conversation = engine.CreateConversation(new LiteRtConversationOptions { LoraPath = adapter, MaxOutputTokens = 16 });
        return conversation.Send(Prompt).Text ?? "";
    }

    /// <summary>An adapter changes the deterministic (seed-0 default sampling) continuation of the same prompt,
    /// and two different adapters change it differently. The second adapter runs on a second engine, a
    /// structure kept from LiteRT-LM v0.18.0, which applied an adapter to the whole engine; v0.20.0 applies it
    /// to its conversation only (pinned below), but the three replies on one engine were not measured.
    /// No explicit sampler: the default
    /// sampling is deterministic (see <c>DecodingModelTests</c>).</summary>
    [SkippableFact]
    public void Lora_ValidTextAdapter_IsAppliedAndChangesGeneration()
    {
        Skip.If(Artifacts() is null, MissingArtifacts);
        var (loraModel, ones, twos, _) = Artifacts()!.Value;
        LiteRtEngine.SetMinLogLevel(3);

        string baseline, withOnes, withTwos;
        using (var engine = LoadLoraEngine(loraModel))
        {
            baseline = Generate(engine, adapter: null);
            withOnes = Generate(engine, ones);
        }
        using (var engine = LoadLoraEngine(loraModel))
            withTwos = Generate(engine, twos);

        Assert.NotEqual(baseline, withOnes);
        Assert.NotEqual(baseline, withTwos);
        Assert.NotEqual(withOnes, withTwos);
    }

    /// <summary>
    /// The adapter applies to its conversation only (LiteRT-LM v0.20.0; v0.18.0 applied it to the whole engine,
    /// so later conversations without one kept generating the adapted text). The control first shows that
    /// generation without an adapter repeats across conversations on this bundle.
    /// </summary>
    [SkippableFact]
    public void Lora_AdapterAppliesOnlyToItsConversation()
    {
        Skip.If(Artifacts() is null, MissingArtifacts);
        var (loraModel, ones, _, _) = Artifacts()!.Value;
        LiteRtEngine.SetMinLogLevel(3);
        using var engine = LoadLoraEngine(loraModel);

        string baseline = Generate(engine, adapter: null);
        Assert.Equal(baseline, Generate(engine, adapter: null));
        string adapted = Generate(engine, ones);
        string afterwards = Generate(engine, adapter: null);

        Assert.NotEqual(baseline, adapted);
        Assert.Equal(baseline, afterwards);
    }

    /// <summary>
    /// While a conversation with an adapter exists, a conversation without one still generates its own text,
    /// blocking or streamed, and the adapted conversation keeps its adapter (LiteRT-LM v0.20.0; v0.18.0 failed
    /// the conversation without an adapter with INTERNAL "No LoRA ID is set").
    /// </summary>
    [SkippableFact]
    public async Task Lora_SendWithoutAdapter_WorksWhileAnAdapterConversationExists()
    {
        Skip.If(Artifacts() is null, MissingArtifacts);
        var (loraModel, ones, _, _) = Artifacts()!.Value;
        LiteRtEngine.SetMinLogLevel(3);
        using var engine = LoadLoraEngine(loraModel);
        string baseline = Generate(engine, adapter: null);
        using var plain = engine.CreateConversation(new LiteRtConversationOptions { MaxOutputTokens = 16 });
        using var adapted = engine.CreateConversation(new LiteRtConversationOptions { LoraPath = ones, MaxOutputTokens = 16 });

        Assert.Equal(baseline, plain.Send(Prompt).Text ?? "");
        string adaptedText = adapted.Send(Prompt).Text ?? "";
        Assert.NotEqual(baseline, adaptedText);

        using var streamedPlain = engine.CreateConversation(new LiteRtConversationOptions { MaxOutputTokens = 16 });
        string streamed = "";
        await foreach (LiteRtStreamChunk chunk in streamedPlain.SendStreamingAsync(Prompt))
            if (chunk.Kind == LiteRtStreamChunkKind.Answer)
                streamed += chunk.Text;
        Assert.Equal(baseline, streamed);
    }

    /// <summary>
    /// PINS AN UPSTREAM LIMITATION (LiteRT-LM v0.18.0, google-ai-edge/LiteRT-LM#3173): on a bundle without
    /// LoRA slots (the published gemma-4 conversions) an adapter is accepted and has no effect.
    /// </summary>
    [SkippableFact]
    public void Lora_OnABundleWithoutLoraSlots_IsAcceptedAndHasNoEffect()
    {
        Skip.If(Artifacts() is null, MissingArtifacts);
        var (_, ones, _, chatModel) = Artifacts()!.Value;
        LiteRtEngine.SetMinLogLevel(3);
        using var engine = LiteRtEngine.Load(new LiteRtEngineOptions
        {
            ModelPath = chatModel, Backend = LiteRtBackend.Cpu, MaxNumTokens = 1024, LoraRank = 32,
        });
        string baseline = Generate(engine, adapter: null);
        Assert.Equal(baseline, Generate(engine, ones));
    }
}
