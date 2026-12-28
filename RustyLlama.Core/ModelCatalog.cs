namespace RustyLlama;

public sealed record ModelOffer(string Name, string Repository, string Revision, string FileName, long Bytes, string Sha256, string Purpose, string Fit,
    string License = "Apache-2.0", string Quantization = "Q4_K_M", string Kind = "Text", string RemotePath = "")
{
    public Uri Source => new($"https://huggingface.co/{Repository}");
    public Uri Download => new($"https://huggingface.co/{Repository}/resolve/{Revision}/{(RemotePath.Length > 0 ? RemotePath : FileName)}");
    public string Summary => $"{Kind} · {Purpose}\n{Bytes / 1_000_000_000d:0.00} GB download · {Quantization} · {License}\nSource: {Repository}\n{Fit}";
    public override string ToString() => Name;
}
public static class ModelCatalog
{
    // Only this runtime-maintainer conversion is added to the existing publisher trust policy.
    // The commit and LFS digest were read from the repository's public metadata, not a moving branch.
    public const string GptOss20BRepository = "ggml-org/gpt-oss-20b-GGUF";
    public static ModelOffer GptOss20B { get; } = new(
        "gpt-oss-20b - reasoning and coding", GptOss20BRepository,
        "41e8a94d15d62070b36cf4553a0250717ecf46b8", "gpt-oss-20b-MXFP4.gguf", 12_109_566_624,
        "27cd6c432c7672cb812a92f611cf3ba7bbc35928262bb1e1253ff4ee6ae35901",
        "OpenAI open-weight 20B reasoning model, converted to GGUF by the llama.cpp maintainers.",
        "Use a current llama.cpp runtime. Start at 4K context with automatic GPU fit, then measure 8K. Tight on a 16 GiB GPU; close games first. Actual offload and response quality must be tested.",
        "Apache-2.0", "MXFP4");

    public static bool IsPinnedGptOss20B(ModelOffer offer) =>
        offer.Repository == GptOss20B.Repository && offer.Revision == GptOss20B.Revision &&
        offer.FileName == GptOss20B.FileName && offer.Bytes == GptOss20B.Bytes &&
        offer.Sha256 == GptOss20B.Sha256 && offer.Kind == "Text" &&
        (offer.RemotePath == "" || offer.RemotePath == GptOss20B.FileName);

    // This creates only a draft profile. It cannot download, launch or overwrite a runtime.
    // Do not silently inherit a different custom or CPU executable from an existing profile.
    public static ModelProfile NewGptOss20BProfile(string path, ModelProfile? template, RuntimeOffer recommended, InstalledRuntime? installed)
    {
        if (recommended.Id is not ("llama-vulkan" or "llama-cpu") || recommended != RuntimeCatalog.Get(recommended.Id))
            throw new ArgumentException("Choose the current pinned text runtime.");
        var runtimeMatches = installed is not null && installed.Id == recommended.Id && installed.Version == recommended.Version &&
            Path.GetFileName(installed.Executable).Equals(recommended.Executable, StringComparison.OrdinalIgnoreCase);
        bool gpu = recommended.Id == "llama-vulkan";
        return new ModelProfile
        {
            Name = GptOss20B.Name, Model = path, Runtime = "llama.cpp",
            Executable = runtimeMatches ? installed!.Executable : "",
            Acceleration = gpu ? "Vulkan" : "CPU",
            Device = gpu && template?.Acceleration == "Vulkan" && template.Device?.StartsWith("Vulkan", StringComparison.Ordinal) == true ? template.Device : "",
            Port = template?.Port ?? 8088, Context = 4096, GpuLayers = gpu ? "auto" : "all"
        };
    }

    public static IReadOnlyList<ModelOffer> Offers { get; } = Array.AsReadOnly(new[] {
        new ModelOffer("FLUX.2 Klein 4B · image weights (1/3)", "leejet/FLUX.2-klein-4B-GGUF", "3b1f5a9dc3abb32238b053aeb3d823c30afdacbd", "flux-2-klein-4b-Q4_0.gguf", 2460378560,
            "d1023499ef3f2f82ff7c50e6778495195c1b6cc34835741778868428111f9ff4", "Runtime maintainer's quantization of Black Forest Labs image weights.", "Download all three Klein components. Requires a current stable-diffusion.cpp Vulkan runtime; not hardware-tested here.", "Apache-2.0", "Q4_0", "FLUX2"),
        new ModelOffer("FLUX.2 Klein · text encoder (2/3)", "unsloth/Qwen3-4B-GGUF", "22c9fc8a8c7700b76a1789366280a6a5a1ad1120", "Qwen3-4B-Q4_K_M.gguf", 2497281312,
            "f6f851777709861056efcdad3af01da38b31223a3ba26e61a4f8bf3a2195813a", "Qwen3 encoder required by the Klein 4B image pipeline; not an extra chat profile.", "Used on CPU to leave more GPU memory available for diffusion.", "Apache-2.0", "Q4_K_M", "Encoder"),
        new ModelOffer("FLUX.2 Klein · VAE (3/3)", "Comfy-Org/flux2-klein-4B", "5b3abca5c0dc1ecd4eaf3340868d09063fc1c965", "flux2-vae.safetensors", 336211292,
            "868fe7b343cc8f3a19dbcfcafbc3d5f888802be3f89bd81b65b3621a066ce8f3", "Compatible FLUX.2 image autoencoder.", "This component is used on CPU by default.", "Apache-2.0", "safetensors", "VAE", "split_files/vae/flux2-vae.safetensors"),
        new ModelOffer("Phi-4 Mini · lightweight text", "bartowski/microsoft_Phi-4-mini-instruct-GGUF", "7ff82c2aaa4dde30121698a973765f39be5288c0", "microsoft_Phi-4-mini-instruct-Q4_K_M.gguf", 2491874688,
            "01999f17c39cc3074afae5e9c539bc82d45f2dd7faa3917c66cbef76fce8c0c2", "Microsoft model, community GGUF conversion for smaller chat/coding tasks.", "Start with 4K context. Runtime/GPU compatibility must be verified on your PC.", "MIT"),
        new ModelOffer("Phi-4 14B · reasoning", "microsoft/phi-4-gguf", "6edc2ef6664b739a8e11e62f2672ff6afe0c15ac", "phi-4-Q4_K_S.gguf", 8440762560,
            "8a8189132ef70cd737e136d38b706e8cb832f9cdf3c744547694769e9313550e", "Microsoft's official GGUF for reasoning and code explanations.", "Allow runtime and context memory beyond the file size; start at 4K context.", "MIT", "Q4_K_S"),
        new ModelOffer("Granite 3.3 8B · general text", "ibm-granite/granite-3.3-8b-instruct-GGUF", "e40e9dd739c7be00fa965c16ce167088190ce114", "granite-3.3-8b-instruct-Q4_K_M.gguf", 4942873344,
            "77bcee066a76dcdd10d0d123c87e32c8ec2c74e31b6ffd87ebee49c9ac215dca", "IBM's official GGUF for general assistance.", "Start with 4K context. File size is not total VRAM use."),
        new ModelOffer("Mistral NeMo 12B · general text", "bartowski/Mistral-Nemo-Instruct-2407-GGUF", "a2dd64a0a76ea1bdb2bb6ab6fa5496b003c7c908", "Mistral-Nemo-Instruct-2407-Q4_K_M.gguf", 7477208192,
            "7c1a10d202d8788dbe5628dc962254d10654c853cae6aaeca0618f05490d4a46", "Mistral model, community GGUF conversion for writing/chat and coding help.", "Start with 4K context; one GPU workload at a time."),
        new ModelOffer("SDXL Base 1.0 · image generation", "stabilityai/stable-diffusion-xl-base-1.0", "462165984030d82259a11f4367a4eed129e94a7b", "sd_xl_base_1.0.safetensors", 6938078334,
            "31e35c80fc4829d14f90153f4c74cd59c90b779f6afe05a74cd6120b893f7e5b", "Official single-checkpoint image model. Requires stable-diffusion.cpp.", "Start at 512x512, then try 1024x1024 if memory permits. Read the model's usage restrictions.", "CreativeML Open RAIL++-M", "FP16 checkpoint", "SDXL"),
        GptOss20B,
        new ModelOffer("Qwen2.5-Coder 7B · faster coding", "Qwen/Qwen2.5-Coder-7B-Instruct-GGUF", "13fb94bfda8c8cf22497dc57b78f391a9acb426a", "qwen2.5-coder-7b-instruct-q4_k_m.gguf", 4683073536,
            "509287f78cb4d4cf6b3843734733b914b2c158e43e22a7f4bf5e963800894d3c", "Smaller coding assistant with more memory headroom.",
            "Expected to fit a 16 GB RX 9070 XT at 8K context. CPU use is possible but slower. Publisher-compatible format; not yet locally benchmarked."),
        new ModelOffer("Qwen2.5-Coder 14B · tested coding", "Qwen/Qwen2.5-Coder-14B-Instruct-GGUF", "d0a692ef765eefbf2fabb130b3cb2e8917e3d225", "qwen2.5-coder-14b-instruct-q4_k_m.gguf", 8988110272,
            "c1e659736d89ac1065fb495330fb824d94001974a4bfa78e7270e43476a8d940", "The coding model already tested on this PC.",
            "Developer-tested on an RX 9070 XT with 49/49 GPU layers and 8K context. Your hardware/runtime must be verified independently. Use one model at a time."),
        new ModelOffer("Qwen3 8B · general chat", "Qwen/Qwen3-8B-GGUF", "6a569868d07d3bd59e8b97fb001bf8c0b254bb20", "Qwen3-8B-Q4_K_M.gguf", 5027783488,
            "d98cdcbd03e17ce47681435b5150e34c1417f50b5c0019dd560e4882c5745785", "General chat, reasoning, writing, and coding.",
            "Expected to fit 16 GB VRAM at 8K context with the existing native runtime. May include thinking text. Not yet locally benchmarked.")
    });
}
