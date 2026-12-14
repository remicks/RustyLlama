using System.Text.RegularExpressions;
namespace RustyLlama;

/// <summary>
/// Advanced llama.cpp server options for a model profile. Every default adds no argument, so a profile that never
/// touches them starts exactly as before. Extra arguments are limited to an allowlist of tuning flags with plain values:
/// nothing that changes the listening address, authentication, model files, downloads or logging can be added.
/// </summary>
public static partial class LlamaOptions
{
    public static readonly string[] GpuLayerModes = ["all", "auto"];
    public static readonly string[] FlashAttentionModes = ["auto", "on", "off"];
    public static readonly string[] KvCacheTypes = ["f16", "q8_0", "q4_0"];

    /// <summary>Allowed extra flags; true when the flag takes a value.</summary>
    private static readonly Dictionary<string, bool> Allowed = new(StringComparer.Ordinal)
    {
        ["-b"] = true, ["--batch-size"] = true, ["-ub"] = true, ["--ubatch-size"] = true,
        ["-tb"] = true, ["--threads-batch"] = true,
        ["-sm"] = true, ["--split-mode"] = true, ["-ts"] = true, ["--tensor-split"] = true, ["-mg"] = true, ["--main-gpu"] = true,
        ["-fitt"] = true, ["--fit-target"] = true, ["-fitc"] = true, ["--fit-ctx"] = true,
        ["--cache-reuse"] = true, ["--keep"] = true,
        ["--rope-scaling"] = true, ["--rope-freq-base"] = true, ["--rope-freq-scale"] = true, ["--yarn-orig-ctx"] = true,
        ["--reasoning-budget"] = true, ["--reasoning-format"] = true,
        ["--temp"] = true, ["--top-k"] = true, ["--top-p"] = true, ["--min-p"] = true, ["--repeat-penalty"] = true,
        ["-lm"] = true, ["--load-mode"] = true, ["-nkvo"] = false, ["--no-kv-offload"] = false,
        ["--swa-full"] = false, ["--no-warmup"] = false, ["-cmoe"] = false, ["--cpu-moe"] = false, ["--jinja"] = false,
    };
    public static IEnumerable<string> AllowedFlags => Allowed.Keys;

    [GeneratedRegex(@"^[A-Za-z0-9._,:+-]{1,64}$")] private static partial Regex PlainValue();

    /// <summary>Splits and checks the extra-arguments text. Throws <see cref="ArgumentException"/> with a readable reason.</summary>
    public static List<string> ParseExtra(string? text)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(text)) return result;
        if (text.Length > 300) throw new ArgumentException("Extra arguments must be 300 characters or fewer.");
        var tokens = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < tokens.Length; i++)
        {
            var flag = tokens[i];
            if (!Allowed.TryGetValue(flag, out var takesValue))
                throw new ArgumentException($"\"{flag}\" isn't allowed in extra arguments. Allowed: {string.Join(" ", Allowed.Keys)}.");
            if (result.Contains(flag)) throw new ArgumentException($"\"{flag}\" appears twice in extra arguments.");
            result.Add(flag);
            if (!takesValue) continue;
            if (i + 1 >= tokens.Length || tokens[i + 1].StartsWith("--", StringComparison.Ordinal) || !PlainValue().IsMatch(tokens[i + 1]))
                throw new ArgumentException($"\"{flag}\" needs a plain value (letters, digits and . , : + - only).");
            result.Add(tokens[++i]);
        }
        return result;
    }

    public static void Validate(ModelProfile p)
    {
        if (!GpuLayerModes.Contains(p.GpuLayers) && !(int.TryParse(p.GpuLayers, out var layers) && layers is >= 0 and <= 999 && p.GpuLayers == layers.ToString()))
            throw new ArgumentException("GPU layers must be All, Automatic fit or a number from 0 to 999.");
        if (!FlashAttentionModes.Contains(p.FlashAttention)) throw new ArgumentException("Flash attention must be Automatic, On or Off.");
        if (!KvCacheTypes.Contains(p.KvCacheType)) throw new ArgumentException("KV cache must be f16, q8_0 or q4_0.");
        if (p.KvCacheType != "f16" && p.FlashAttention == "off") throw new ArgumentException("A quantized KV cache needs flash attention. Set flash attention to Automatic or On.");
        if (p.Threads is < 0 or > 256) throw new ArgumentException("CPU threads must be blank (automatic) or 1–256.");
        if (p.CpuMoeLayers is < 0 or > 999) throw new ArgumentException("MoE layers on the CPU must be blank or 1–999.");
        _ = ParseExtra(p.ExtraArguments);
        if (p.Runtime != "llama.cpp" && HasAdvanced(p)) throw new ArgumentException("Advanced options need the llama.cpp runtime. Reset them to their defaults for llamafile.");
    }

    public static bool HasAdvanced(ModelProfile p) =>
        p.GpuLayers != "all" || p.FlashAttention != "auto" || p.KvCacheType != "f16" || p.Threads != 0 || p.CpuMoeLayers != 0 || !string.IsNullOrWhiteSpace(p.ExtraArguments);

    /// <summary>The arguments these options add after the base command line (llama.cpp only). GPU layers are handled by the caller.</summary>
    public static IEnumerable<string> Arguments(ModelProfile p)
    {
        if (p.Runtime != "llama.cpp") yield break;
        if (p.FlashAttention != "auto") { yield return "-fa"; yield return p.FlashAttention; }
        if (p.KvCacheType != "f16") { yield return "-ctk"; yield return p.KvCacheType; yield return "-ctv"; yield return p.KvCacheType; }
        if (p.Threads > 0) { yield return "-t"; yield return p.Threads.ToString(); }
        if (p.CpuMoeLayers > 0) { yield return "--n-cpu-moe"; yield return p.CpuMoeLayers.ToString(); }
        foreach (var a in ParseExtra(p.ExtraArguments)) yield return a;
    }
}
