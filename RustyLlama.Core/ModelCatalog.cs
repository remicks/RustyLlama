namespace RustyLlama;

public sealed record ModelOffer(string Name, string Repository, string Revision, string FileName, long Bytes, string Sha256, string Purpose, string Fit)
{
    public Uri Source => new($"https://huggingface.co/{Repository}");
    public Uri Download => new($"https://huggingface.co/{Repository}/resolve/{Revision}/{FileName}");
    public string Summary => $"{Purpose}\n{Bytes / 1_000_000_000d:0.00} GB download · Q4_K_M · Apache 2.0\n{Fit}";
    public override string ToString() => Name;
}
public static class ModelCatalog
{
    public static IReadOnlyList<ModelOffer> Offers { get; } = Array.AsReadOnly(new[] {
        new ModelOffer("Qwen2.5-Coder 7B · faster coding", "Qwen/Qwen2.5-Coder-7B-Instruct-GGUF", "13fb94bfda8c8cf22497dc57b78f391a9acb426a", "qwen2.5-coder-7b-instruct-q4_k_m.gguf", 4683073536,
            "509287f78cb4d4cf6b3843734733b914b2c158e43e22a7f4bf5e963800894d3c", "Smaller coding assistant with more memory headroom.",
            "Expected to fit a 16 GB RX 9070 XT at 8K context. CPU use is possible but slower. Publisher-compatible format; not yet locally benchmarked."),
        new ModelOffer("Qwen2.5-Coder 14B · tested coding", "Qwen/Qwen2.5-Coder-14B-Instruct-GGUF", "d0a692ef765eefbf2fabb130b3cb2e8917e3d225", "qwen2.5-coder-14b-instruct-q4_k_m.gguf", 8988110272,
            "c1e659736d89ac1065fb495330fb824d94001974a4bfa78e7270e43476a8d940", "The coding model already tested on this PC.",
            "Verified on RX 9070 XT with 49/49 GPU layers and 8K context. Use one model at a time. CPU use is possible but slower."),
        new ModelOffer("Qwen3 8B · general chat", "Qwen/Qwen3-8B-GGUF", "6a569868d07d3bd59e8b97fb001bf8c0b254bb20", "Qwen3-8B-Q4_K_M.gguf", 5027783488,
            "d98cdcbd03e17ce47681435b5150e34c1417f50b5c0019dd560e4882c5745785", "General chat, reasoning, writing, and coding.",
            "Expected to fit 16 GB VRAM at 8K context with the existing native runtime. May include thinking text. Not yet locally benchmarked.")
    });
}
