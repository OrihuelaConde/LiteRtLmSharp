using System.Diagnostics.CodeAnalysis;
using LiteRtLmSharp.Native;

namespace LiteRtLmSharp;

/// <summary>When the runtime drafts tokens ahead with the model's drafter. Mirrors LiteRT-LM's
/// <c>LiteRtLmSpeculativeDecodingMode</c>.</summary>
public enum LiteRtSpeculativeDecodingMode
{
    /// <summary>Never speculate.</summary>
    Off = 0,

    /// <summary>Speculate on every decode step.</summary>
    On = 1,

    /// <summary>Speculate only while the runtime measures it to be faster than plain decoding. A backend that
    /// does not support adaptive speculation speculates on every decode step, like <see cref="On"/>.</summary>
    Adaptive = 2,
}

/// <summary>
/// Speculative decoding settings for an engine (<see cref="LiteRtEngineOptions.SpeculativeDecoding"/>) or for one
/// conversation (<see cref="LiteRtConversationOptions.SpeculativeDecoding"/>). A field left <c>null</c> on a
/// conversation takes the engine's value, and a field left <c>null</c> on the engine takes the runtime default.
/// </summary>
/// <remarks>Maps to the speculative decoding config object of C API 1.0.0
/// (<c>litert_lm_speculative_decoding_config_create</c>).</remarks>
public sealed record LiteRtSpeculativeDecodingOptions
{
    /// <summary>The mode. <c>null</c> (default) inherits: a conversation takes the engine's mode, and the
    /// engine's default is <see cref="LiteRtSpeculativeDecodingMode.Off"/>.</summary>
    public LiteRtSpeculativeDecodingMode? Mode { get; init; }

    private readonly float? _lenience;

    /// <summary>The lenience as set. The binding reads it here, because <see cref="Lenience"/> is experimental
    /// and reports its diagnostic inside this assembly too.</summary>
    internal float? LenienceSetting => _lenience;

    /// <summary>
    /// The lenience factor of the acceptance test, from 0 to 1. <c>null</c> (default) inherits: a conversation
    /// takes the engine's value, and the engine's default is 0.
    /// </summary>
    /// <remarks>With 0, speculative decoding does not change which tokens the model can emit: a drafted token
    /// is kept only when it passes the exact acceptance test. With a value above 0, a drafted token that fails
    /// the test is still accepted with that probability, so the reply can differ from what the model alone would
    /// produce; 1 accepts every drafted token. Set a value above 0 only if lower quality is an acceptable price
    /// for speed. Experimental (<c>LITERTLM004</c>): the runtime's header warns that a value above 0 gives up the
    /// quality guarantee of speculative decoding, and this member can change or be removed in a later
    /// release.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is below 0, above 1 or not a number.</exception>
    [Experimental(ExperimentalApis.SpeculativeDecodingLenience, UrlFormat = ExperimentalApis.SpeculativeDecodingLenienceUrl)]
    public float? Lenience
    {
        get => _lenience;
        init
        {
            if (value is { } lenience && !(lenience >= 0f && lenience <= 1f))
                throw new ArgumentOutOfRangeException(nameof(value), value, "Lenience must be between 0 and 1.");
            _lenience = value;
        }
    }

    /// <summary>
    /// Builds the native config for <paramref name="mode"/> and <paramref name="lenience"/>, passes it to
    /// <paramref name="apply"/> and frees it. Does nothing when both are <c>null</c>: an absent config and a
    /// config with every field unset inherit the same values.
    /// </summary>
    internal static unsafe void Apply(LiteRtSpeculativeDecodingMode? mode, float? lenience, Func<nint, LiteRtStatusCode> apply, string applyName)
    {
        if (mode is null && lenience is null)
            return;
        nint config = 0;
        NativeError.ThrowIfFailed(LiteRtLmNative.litert_lm_speculative_decoding_config_create(&config),
            nameof(LiteRtLmNative.litert_lm_speculative_decoding_config_create));
        try
        {
            if (mode is { } m)
                NativeError.ThrowIfFailed(LiteRtLmNative.litert_lm_speculative_decoding_config_set_mode(config, (int)m),
                    nameof(LiteRtLmNative.litert_lm_speculative_decoding_config_set_mode));
            if (lenience is { } c)
                NativeError.ThrowIfFailed(LiteRtLmNative.litert_lm_speculative_decoding_config_set_lenience(config, c),
                    nameof(LiteRtLmNative.litert_lm_speculative_decoding_config_set_lenience));
            NativeError.ThrowIfFailed(apply(config), applyName);
        }
        finally
        {
            LiteRtLmNative.litert_lm_speculative_decoding_config_delete(config);
        }
    }

    /// <summary>
    /// The mode that a legacy on/off flag and the new options ask for together. The flag reads as
    /// <see cref="LiteRtSpeculativeDecodingMode.On"/> or <see cref="LiteRtSpeculativeDecodingMode.Off"/>; when the
    /// options name a mode too, the two must agree on whether speculation is on, and the options' mode wins
    /// (so <c>true</c> with <see cref="LiteRtSpeculativeDecodingMode.Adaptive"/> is Adaptive).
    /// </summary>
    /// <exception cref="ArgumentException">The flag and the mode contradict each other.</exception>
    internal static LiteRtSpeculativeDecodingMode? ResolveMode(bool? legacyEnable, LiteRtSpeculativeDecodingOptions? options, string paramName)
    {
        LiteRtSpeculativeDecodingMode? mode = options?.Mode;
        if (legacyEnable is not { } enable)
            return mode;
        if (mode is { } m && enable != (m != LiteRtSpeculativeDecodingMode.Off))
            throw new ArgumentException(
                $"EnableSpeculativeDecoding is {(enable ? "true" : "false")} and SpeculativeDecoding.Mode is {m}: they " +
                "contradict each other. Set one of them.", paramName);
        return mode ?? (enable ? LiteRtSpeculativeDecodingMode.On : LiteRtSpeculativeDecodingMode.Off);
    }
}
