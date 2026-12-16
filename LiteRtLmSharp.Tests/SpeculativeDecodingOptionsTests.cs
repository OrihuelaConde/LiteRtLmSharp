using LiteRtLmSharp.Native;
using Xunit;

namespace LiteRtLmSharp.Tests;

/// <summary>The managed rules of <see cref="LiteRtSpeculativeDecodingOptions"/> and the native config object behind
/// it. No model is needed: the config object is created and freed without an engine.</summary>
public class SpeculativeDecodingOptionsTests
{
    // Registers the native library resolver, as every test class that calls LiteRtLmNative directly does.
    static SpeculativeDecodingOptionsTests() => LiteRtEngine.SetMinLogLevel(3);

    [Theory]
    [InlineData(-0.01f)]
    [InlineData(1.01f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void Lenience_OutsideZeroToOne_IsRejected(float lenience) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new LiteRtSpeculativeDecodingOptions { Lenience = lenience });

    [Theory]
    [InlineData(0f)]
    [InlineData(0.5f)]
    [InlineData(1f)]
    public void Lenience_FromZeroToOne_IsKept(float lenience) =>
        Assert.Equal(lenience, new LiteRtSpeculativeDecodingOptions { Lenience = lenience }.Lenience);

    /// <summary>The legacy on/off flag and the options' mode combine: the flag alone reads as On or Off, the mode
    /// wins when both agree on whether speculation is on, and a contradiction is rejected.</summary>
    [Theory]
    [InlineData(null, null, null)]
    [InlineData(true, null, LiteRtSpeculativeDecodingMode.On)]
    [InlineData(false, null, LiteRtSpeculativeDecodingMode.Off)]
    [InlineData(null, LiteRtSpeculativeDecodingMode.Adaptive, LiteRtSpeculativeDecodingMode.Adaptive)]
    [InlineData(true, LiteRtSpeculativeDecodingMode.Adaptive, LiteRtSpeculativeDecodingMode.Adaptive)]
    [InlineData(true, LiteRtSpeculativeDecodingMode.On, LiteRtSpeculativeDecodingMode.On)]
    [InlineData(false, LiteRtSpeculativeDecodingMode.Off, LiteRtSpeculativeDecodingMode.Off)]
    public void ResolveMode_CombinesTheLegacyFlagAndTheMode(
        bool? legacy, LiteRtSpeculativeDecodingMode? mode, LiteRtSpeculativeDecodingMode? expected)
    {
        var options = mode is null ? null : new LiteRtSpeculativeDecodingOptions { Mode = mode };
        Assert.Equal(expected, LiteRtSpeculativeDecodingOptions.ResolveMode(legacy, options, "options"));
    }

    [Theory]
    [InlineData(true, LiteRtSpeculativeDecodingMode.Off)]
    [InlineData(false, LiteRtSpeculativeDecodingMode.On)]
    [InlineData(false, LiteRtSpeculativeDecodingMode.Adaptive)]
    public void ResolveMode_RejectsAContradiction(bool legacy, LiteRtSpeculativeDecodingMode mode) =>
        Assert.Throws<ArgumentException>(() => LiteRtSpeculativeDecodingOptions.ResolveMode(
            legacy, new LiteRtSpeculativeDecodingOptions { Mode = mode }, "options"));

    /// <summary>The six functions of the native config object exist in the library and validate their arguments
    /// as the header says: an invalid mode or lenience is INVALID_ARGUMENT, and so is a NULL config.</summary>
    [Fact]
    public unsafe void NativeConfig_SettersValidateTheirArguments()
    {
        nint config = 0, session = 0;
        try
        {
            Assert.Equal(LiteRtStatusCode.Ok, LiteRtLmNative.litert_lm_speculative_decoding_config_create(&config));
            Assert.NotEqual(nint.Zero, config);
            Assert.Equal(LiteRtStatusCode.Ok, LiteRtLmNative.litert_lm_session_config_create(&session));
            Assert.Equal(LiteRtStatusCode.Ok, LiteRtLmNative.litert_lm_speculative_decoding_config_set_mode(config, (int)LiteRtSpeculativeDecodingMode.Adaptive));
            Assert.Equal(LiteRtStatusCode.InvalidArgument, LiteRtLmNative.litert_lm_speculative_decoding_config_set_mode(config, 7));
            Assert.Equal(LiteRtStatusCode.Ok, LiteRtLmNative.litert_lm_speculative_decoding_config_set_lenience(config, 0.5f));
            Assert.Equal(LiteRtStatusCode.InvalidArgument, LiteRtLmNative.litert_lm_speculative_decoding_config_set_lenience(config, 1.5f));
            Assert.Equal(LiteRtStatusCode.InvalidArgument, LiteRtLmNative.litert_lm_speculative_decoding_config_set_lenience(config, float.NaN));
            Assert.Equal(LiteRtStatusCode.Ok, LiteRtLmNative.litert_lm_session_config_set_speculative_decoding_config(session, config));
            Assert.Equal(LiteRtStatusCode.InvalidArgument, LiteRtLmNative.litert_lm_session_config_set_speculative_decoding_config(session, nint.Zero));
            Assert.Equal(LiteRtStatusCode.InvalidArgument, LiteRtLmNative.litert_lm_engine_settings_set_speculative_decoding_config(nint.Zero, config));
        }
        finally
        {
            if (session != 0)
                LiteRtLmNative.litert_lm_session_config_delete(session);
            if (config != 0)
                LiteRtLmNative.litert_lm_speculative_decoding_config_delete(config);
            NativeError.Clear();   // the rejected calls above left a message on this thread
        }
    }
}
