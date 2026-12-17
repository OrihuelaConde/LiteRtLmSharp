// Runs one documented behaviour and prints what happened, one RESULT line per observation.
// usage: ComparePublished <case> <model path> [cpu|gpu] [extra]
// Write each case with members that exist in the oldest version you compare, and add cases as you need them.
using LiteRtLmSharp;

if (args.Length == 1 && args[0] == "version")
{
    Console.WriteLine($"RESULT binding {typeof(LiteRtEngine).Assembly.GetName().Version}");
    return 0;
}
if (args.Length < 2)
{
    Console.WriteLine("usage: ComparePublished <case> <model path> [cpu|gpu] [extra]");
    Console.WriteLine("cases: version (needs no model), bench, detok, small <tokens>, inmem");
    return 2;
}

string which = args[0], model = args[1];
LiteRtBackend backend = args.Length > 2 && args[2] == "gpu" ? LiteRtBackend.Gpu : LiteRtBackend.Cpu;
string extra = args.Length > 3 ? args[3] : "";
// TopP with top-k 1 decodes the argmax token on every version, so replies can be compared.
LiteRtSamplerParams argmax = new() { Strategy = LiteRtSamplerType.TopP, TopK = 1 };

void Result(string text) => Console.WriteLine("RESULT " + text.Replace("\r", " ").Replace("\n", " "));
string Short(string? text, int length = 160) => text is null ? "(null)" : text.Length <= length ? text : text[..length] + "...";

try
{
    Result($"binding {typeof(LiteRtEngine).Assembly.GetName().Version}, backend {(backend == LiteRtBackend.Gpu ? "gpu" : "cpu")}");
    switch (which)
    {
        // GetBenchmarkInfo before and after the first send.
        case "bench":
        {
            using var engine = LiteRtEngine.Load(new LiteRtEngineOptions { ModelPath = model, Backend = backend, MaxNumTokens = 2048, EnableBenchmark = true });
            using var conversation = engine.CreateConversation(new LiteRtConversationOptions { Sampler = argmax, MaxOutputTokens = 16 });
            var before = conversation.GetBenchmarkInfo();
            Result("before the first send: " + (before is null ? "null" : $"info, decode turns {before.NumDecodeTurns}"));
            conversation.Send("Say hi.");
            var after = conversation.GetBenchmarkInfo();
            Result("after a send: " + (after is null ? "null" : $"info, decode turns {after.NumDecodeTurns}"));
            break;
        }

        // Tokenize and Detokenize round trip.
        case "detok":
        {
            using var engine = LiteRtEngine.Load(new LiteRtEngineOptions { ModelPath = model, Backend = backend, MaxNumTokens = 2048 });
            int[] ids = engine.Tokenize("The quick brown fox.");
            string back = engine.Detokenize(ids);
            Result($"'{back}', {ids.Length} tokens, has U+2581: {back.Contains('\u2581')}");
            break;
        }

        // A MaxNumTokens below the usual sizes: does the engine load, and what does a send do?
        case "small":
        {
            if (!int.TryParse(extra, out int limit))
            {
                Console.WriteLine("usage: ComparePublished small <model path> <cpu|gpu> <tokens>");
                return 2;
            }
            using var engine = LiteRtEngine.Load(new LiteRtEngineOptions { ModelPath = model, Backend = backend, MaxNumTokens = limit });
            Result($"MaxNumTokens {limit}: engine loaded");
            using var conversation = engine.CreateConversation(new LiteRtConversationOptions { Sampler = argmax });
            Result($"send: '{Short(conversation.Send("Say hi.").Text)}'");
            break;
        }

        // LiteRtCache.InMemory.
        case "inmem":
        {
            using var engine = LiteRtEngine.Load(new LiteRtEngineOptions { ModelPath = model, Backend = backend, MaxNumTokens = 2048, Cache = LiteRtCache.InMemory });
            using var conversation = engine.CreateConversation(new LiteRtConversationOptions { Sampler = argmax, MaxOutputTokens = 16 });
            Result($"loaded, send: '{Short(conversation.Send("Say hi.").Text)}'");
            break;
        }

        default:
            Result($"unknown case '{which}'");
            return 2;
    }
}
catch (Exception e)
{
    Result($"{e.GetType().Name}: {Short(e.Message, 300)}");
}
return 0;
