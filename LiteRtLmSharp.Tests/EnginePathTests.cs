using LiteRtLmSharp.Native;
using Xunit;
using Xunit.Abstractions;

namespace LiteRtLmSharp.Tests;

/// <summary>The rules that give an engine's model and cache paths an ASCII spelling on Windows
/// (<see cref="NarrowPath.PlanEnginePaths(string, string?, Func{string, string?}, Func{string, string, string?})"/>),
/// with the two Windows calls replaced by fakes. Windows only: the rules normalize Windows paths.</summary>
public class EnginePathPlanTests
{
    private sealed class Fakes(bool shortNames = false, bool aliasFails = false)
    {
        public List<string> Aliased { get; } = [];
        public string? Short(string directory) => shortNames ? @"C:\SHORT~1" : null;
        public string? Alias(string target, string suffix)
        {
            if (aliasFails)
                return null;
            Aliased.Add(target + "|" + suffix);
            return @"\\?\Alias" + Aliased.Count + suffix;
        }
    }

    private static NarrowPath.EnginePaths Plan(string model, string? cache, Fakes fakes) =>
        NarrowPath.PlanEnginePaths(model, cache, fakes.Short, fakes.Alias);

    [SkippableFact]
    public void AsciiPaths_GoThroughUnchanged()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows path rules.");
        var fakes = new Fakes();
        NarrowPath.EnginePaths plan = Plan(@"C:\models\m.litertlm", @"C:\cache", fakes);
        Assert.Equal(@"C:\models\m.litertlm", plan.ModelPath);
        Assert.Equal(@"C:\cache", plan.CacheDir);
        Assert.Empty(fakes.Aliased);
    }

    [SkippableFact]
    public void NonAsciiFolder_KeepsTheFileName_ThroughTheShortPathOrAnAlias()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows path rules.");
        var withShort = new Fakes(shortNames: true);
        Assert.Equal(@"C:\SHORT~1\m.litertlm", Plan(@"C:\Users\José\m.litertlm", null, withShort).ModelPath);
        Assert.Empty(withShort.Aliased);

        var withAlias = new Fakes();
        NarrowPath.EnginePaths plan = Plan(@"C:\Users\José\m.litertlm", null, withAlias);
        Assert.Equal(@"\\?\Alias1\m.litertlm", plan.ModelPath);
        Assert.Null(plan.CacheDir);   // the default cache stays next to the model: the file name did not change
        Assert.Equal([@"C:\Users\José|"], withAlias.Aliased);
    }

    [SkippableFact]
    public void NonAsciiFileName_GetsAnAliasWithItsExtension_AndTheDefaultCacheMovesToTheFolder()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows path rules.");
        var fakes = new Fakes();
        NarrowPath.EnginePaths plan = Plan(@"C:\models\josé.litertlm", null, fakes);
        Assert.Equal(@"\\?\Alias1.litertlm", plan.ModelPath);
        Assert.Equal(@"C:\models", plan.CacheDir);
        Assert.Equal([@"C:\models\josé.litertlm|.litertlm"], fakes.Aliased);

        // A cache choice of the caller stays: a token or a folder. The model's folder then needs no name of its
        // own, also when it is outside ASCII.
        Assert.Equal(":nocache", Plan(@"C:\models\josé.litertlm", ":nocache", new Fakes()).CacheDir);
        Assert.Equal(@"C:\cache", Plan(@"C:\models\josé.litertlm", @"C:\cache", new Fakes()).CacheDir);
        var chosenCache = new Fakes();
        plan = Plan(@"C:\Users\José\josé.litertlm", ":nocache", chosenCache);
        Assert.Equal(@"\\?\Alias1.litertlm", plan.ModelPath);
        Assert.Equal([@"C:\Users\José\josé.litertlm|.litertlm"], chosenCache.Aliased);

        // Folder and file name: one alias each, and the cache goes to the folder's alias.
        var both = new Fakes();
        plan = Plan(@"C:\Users\José\josé.litertlm", null, both);
        Assert.Equal(@"\\?\Alias2.litertlm", plan.ModelPath);
        Assert.Equal(@"\\?\Alias1", plan.CacheDir);
    }

    [SkippableFact]
    public void NonAsciiCacheFolder_IsReplaced_AndTokensAreNot()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows path rules.");
        var fakes = new Fakes();
        NarrowPath.EnginePaths plan = Plan(@"C:\models\m.litertlm", @"C:\Users\José\cache", fakes);
        Assert.Equal(@"C:\models\m.litertlm", plan.ModelPath);
        Assert.Equal(@"\\?\Alias1", plan.CacheDir);
        Assert.Equal(":memory", Plan(@"C:\models\m.litertlm", ":memory", new Fakes()).CacheDir);

        // A trailing separator names the same folder, and the model's folder gets one name, not two.
        var shared = new Fakes();
        plan = Plan(@"C:\Users\José\m.litertlm", @"C:\Users\José\", shared);
        Assert.Equal(@"\\?\Alias1\m.litertlm", plan.ModelPath);
        Assert.Equal(@"\\?\Alias1", plan.CacheDir);
        Assert.Equal([@"C:\Users\José|"], shared.Aliased);
    }

    [SkippableFact]
    public void WhenNoAliasCanBeDefined_ThePathsGoThroughUnchanged()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows path rules.");
        NarrowPath.EnginePaths plan = Plan(@"C:\Users\José\josé.litertlm", @"C:\Users\José\cache", new Fakes(aliasFails: true));
        Assert.Equal(@"C:\Users\José\josé.litertlm", plan.ModelPath);
        Assert.Equal(@"C:\Users\José\cache", plan.CacheDir);
    }

    /// <summary>A load that fails leaves no device name behind: the folder's name exists only while a native
    /// engine could use it. The file is not a model, so the runtime refuses it after the name was defined.
    /// Windows without the UTF-8 code page only: elsewhere no name is defined.</summary>
    [SkippableFact]
    public void FailedLoad_RemovesTheDeviceNames()
    {
        Skip.IfNot(OperatingSystem.IsWindows() && NarrowPath.ActiveCodePage != 65001, "Device names are a Windows path rule.");
        LiteRtEngine.SetMinLogLevel(3);
        string dir = Path.Combine(Path.GetTempPath(), $"modelos-José-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string notAModel = Path.Combine(dir, "model.litertlm");
            File.WriteAllText(notAModel, "not a model");
            Assert.ThrowsAny<Exception>(() => LiteRtEngine.Load(new LiteRtEngineOptions
            {
                ModelPath = notAModel, AllowMultipleEngines = true,
            }));
            var buffer = new char[1024];
            Assert.Equal(0u, QueryDosDeviceW(NarrowPath.DeviceName(dir, ""), buffer, (uint)buffer.Length));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDeviceW(string deviceName, [System.Runtime.InteropServices.Out] char[] buffer, uint size);

    [Fact]
    public void DeviceName_IsTheSameForTheSamePath_WhateverItsCase()
    {
        string name = NarrowPath.DeviceName(@"C:\Users\José\models", ".litertlm");
        Assert.Equal(name, NarrowPath.DeviceName(@"c:\users\JOSÉ\Models", ".litertlm"));
        Assert.NotEqual(name, NarrowPath.DeviceName(@"C:\Users\José\other", ".litertlm"));
        Assert.StartsWith("LiteRtLmSharp-", name, StringComparison.Ordinal);
        Assert.EndsWith(".litertlm", name, StringComparison.Ordinal);
        Assert.True(NarrowPath.IsAscii(name));
    }
}

/// <summary>An engine loads a model from a folder and a file name with characters outside ASCII. On Windows, in a
/// process whose ANSI code page is not UTF-8, that load failed on the GPU and left no usable compiled cache on the
/// CPU before the paths got an ASCII spelling.</summary>
public sealed class EnginePathModelTests(ITestOutputHelper output)
{
    private static string? Model => Environment.GetEnvironmentVariable("LITERTLM_TEST_MODEL");
    private static LiteRtBackend Backend => LiteRtBackend.Parse(Environment.GetEnvironmentVariable("LITERTLM_TEST_BACKEND") ?? "cpu");

    /// <summary>On the CPU, with the small LoRA test bundle next to LITERTLM_TEST_MODEL (it does not load on the
    /// GPU from any path): the engine loads twice and answers, and the compiled cache lands in the model's folder
    /// under an ASCII name that starts with the model's name or, for a file name outside ASCII, with the name that
    /// stands in for it. The cache assertion is for Windows without the UTF-8 code page, where it was missing or
    /// garbled before.</summary>
    [SkippableTheory]
    [InlineData("modelos-José", "model.litertlm")]
    [InlineData("models", "modelo-ñ.litertlm")]
    public void Engine_LoadsFromAPathWithNonAsciiCharacters_OnCpu(string folderName, string fileName)
    {
        Skip.If(string.IsNullOrEmpty(Model) || !File.Exists(Model), "Set LITERTLM_TEST_MODEL to run.");
        Skip.If(Backend != LiteRtBackend.Cpu, "Loads its engine on CPU; the CPU pass runs it.");
        string small = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(Model!))!, "test_lm_lora.litertlm");
        Skip.If(!File.Exists(small), "Place test_lm_lora.litertlm next to LITERTLM_TEST_MODEL to run.");
        LiteRtEngine.SetMinLogLevel(3);

        string dir = Path.Combine(Path.GetTempPath(), $"{folderName}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string copy = Path.Combine(dir, fileName);
            File.Copy(small, copy);
            for (int round = 1; round <= 2; round++)
            {
                using var engine = LiteRtEngine.Load(new LiteRtEngineOptions
                {
                    ModelPath = copy, Backend = LiteRtBackend.Cpu, AllowMultipleEngines = true,
                });
                using var conversation = engine.CreateConversation(new LiteRtConversationOptions { MaxOutputTokens = 8 });
                Assert.False(string.IsNullOrEmpty(conversation.Send("Hello").RawJson));
            }

            string[] others = [.. Directory.GetFiles(dir).Select(f => Path.GetFileName(f)!).Where(f => f != fileName)];
            output.WriteLine($"{copy}: {string.Join(", ", others)}");
            if (OperatingSystem.IsWindows() && NarrowPath.ActiveCodePage != 65001)
            {
                string cache = Assert.Single(others);
                Assert.True(NarrowPath.IsAscii(cache), $"The cache file name is not ASCII: {cache}");
                string expectedStart = NarrowPath.IsAscii(fileName)
                    ? fileName + "_"
                    : NarrowPath.DeviceName(copy, Path.GetExtension(fileName)) + "_";
                Assert.StartsWith(expectedStart, cache, StringComparison.Ordinal);
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>On the GPU on Windows, with the chat model itself, reached through a hard link in a sibling folder
    /// whose name has a character outside ASCII (no copy of the file): the engine loads and answers. The cache is
    /// off so that the test writes no cache of several gigabytes. Before the paths got an ASCII spelling, this
    /// load failed with <c>GetFileAttributesExW() failed</c>, with the cache disabled too.</summary>
    [SkippableFact]
    public void Engine_LoadsFromAFolderWithNonAsciiCharacters_OnTheWindowsGpu()
    {
        Skip.If(string.IsNullOrEmpty(Model) || !File.Exists(Model), "Set LITERTLM_TEST_MODEL to run.");
        Skip.IfNot(OperatingSystem.IsWindows(), "The failure this covers is in the Windows path handling.");
        Skip.If(Backend != LiteRtBackend.Gpu, "A GPU load; the GPU pass runs it.");
        LiteRtEngine.SetMinLogLevel(3);

        string full = Path.GetFullPath(Model!);
        string dir = Path.Combine(Path.GetDirectoryName(full)!, $"modelos-José-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            string link = Path.Combine(dir, Path.GetFileName(full));
            Assert.True(CreateHardLinkW(link, full, 0), "Could not create the hard link to the model file.");
            using var engine = LiteRtEngine.Load(new LiteRtEngineOptions
            {
                ModelPath = link, Backend = LiteRtBackend.Gpu, MaxNumTokens = 2048, Cache = LiteRtCache.Disabled,
                AllowMultipleEngines = true,
            });
            using var conversation = engine.CreateConversation(new LiteRtConversationOptions { MaxOutputTokens = 16 });
            string reply = conversation.Send("Reply with one word: hello").RawJson;
            output.WriteLine($"{link}: {reply}");
            Assert.False(string.IsNullOrEmpty(reply));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string newFileName, string existingFileName, nint securityAttributes);
}
