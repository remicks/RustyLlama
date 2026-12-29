using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace RustyLlama;

/// <summary>Hold the reviewed local SDXL runtime entire reviewed bundle read-locked
/// for the complete reference job. OS and GPU-driver binaries are outside this manifest.</summary>
internal sealed class ManagedImageRuntimePin : IDisposable
{
    // Local runtime installed from the SHA-pinned master-1163-0915ceb Vulkan package.
    // Pin observed exact extracted bundle bytes, not arbitrary later versions of the runtime.
    internal static readonly IReadOnlyDictionary<string,string> ReviewedManifest=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase)
    {
        [".rustyllama-runtime.json"]="bf21d64814ce750b38dcacff0feffaf713048ec5fa7e7c146c740b550915557d",
        ["ggml-base.dll"]="fa6d8e1de101956ae9ff7b1203b12956bbd0940c512b0118a497465490f76619",
        ["ggml-cpu-alderlake.dll"]="9a19fa89ee16a23eccb255e150764d12bc90cde3f7cfa2ba7e92ec09d9d025a3",
        ["ggml-cpu-cannonlake.dll"]="92bdc0c46077445e7cc248190a6f5c2d7b51f964b0e5b735c49c79d971b947b2",
        ["ggml-cpu-cascadelake.dll"]="f783cd4122aebb5ed7b5d812ee5c4b2a253178d893e18edb772c0fc4fb64bc82",
        ["ggml-cpu-haswell.dll"]="89ba4ad03d16aa7d674842ac8781d6347797be87ecaa8f86aa6f38969e392822",
        ["ggml-cpu-icelake.dll"]="766145448d7493a825f2b565df1e1ac650c493d0699131bae3e07f88de48670c",
        ["ggml-cpu-sandybridge.dll"]="9dfd29a87b7497ceb725271c8316ebee20ccd7baa85a0e2bbea6b93ecc0c7002",
        ["ggml-cpu-skylakex.dll"]="49c53b17362662061143747f09399f81b75fb0ad62dd8343fbdd14aace771037",
        ["ggml-cpu-sse42.dll"]="acb2b9fa1430e59976a5134be8b3b02eb9773555622efffe40f58b17fd43bef1",
        ["ggml-cpu-x64.dll"]="b2210144a7a2946386743a2d68fd8a46090a1e7fcb1984fb19acf27cef5067aa",
        ["ggml-vulkan.dll"]="65a306522c2765c3befbbde0ae5e840003224312e14c34d18cf8d5dff6332388",
        ["ggml.dll"]="a3c980d69115d02277cdffb9cf981fdfb441ef89a5174a3bffc7e1103955b40f",
        ["ggml.txt"]="bcd8ec749126d45cb06737d0690295d73df4b6e7e194205bcf91190368f27285",
        ["libsharpyuv.dll"]="58d603fad6e5caea521a9e44c442c7b308c616f432db2bcf04038c4c0565759d",
        ["libwebm.txt"]="17c029a902ad45a199dfe8e3a1c39305ab28d302b0703360c4a27351a4673dcb",
        ["libwebp.dll"]="387334c63ed9e9534b72e0270e4bc5d29a778f439ab4c5589cee0a7ba6b10e3d",
        ["libwebp.txt"]="17c029a902ad45a199dfe8e3a1c39305ab28d302b0703360c4a27351a4673dcb",
        ["libwebpdemux.dll"]="5f880c79e1703f27798da79a470410b4e61989caab4f9557fb7b2d1786ca8e48",
        ["libwebpmux.dll"]="d808f9384633bbfb8fcb80b0c28308638c0dcd583137a7d6467851340357bf27",
        ["sd-cli.exe"]="9c5483df50e102bbda0f56140a317b86b004aa33d3978e570b47dde5b27dc93d",
        ["sd-server.exe"]="8bc820cadce974eb599f6d38fb56feb2dbead73bb2a3b6650d9adf6e624f8923",
        ["stable-diffusion.cpp.txt"]="4e76049398df734a97db46f3bd4b5cbc460cb5f6bfaf737cdc3d6fbb8ab3de27",
        ["stable-diffusion.dll"]="c04c4a5f42170df783458043fcfb02a5e97101e51066704ac2be587ac32c3cd0",
        ["start-server.bat"]="5b30356ccffc41b74843a5136b545db8591eef1672e6b997b7e25399b6e45510",
        ["start-server.sh"]="3d409c246e2002a8028cac6ca8b67b87a6eab1a1ddcb93f5ebf62c0c92c6991f",
        ["webm.dll"]="c8219a708db0bb98174553c4d7135d3a285621d98f94d385be24e9e8c4f0b8bf",
    };
    private static readonly ConcurrentBag<ManagedImageRuntimePin> Quarantined=new();
    private readonly List<FileStream> files=new();
    internal string Executable { get; }
    private bool quarantined;
    private readonly IReadOnlyDictionary<string,string> manifest;
    private ManagedImageRuntimePin(string executable,IReadOnlyDictionary<string,string> manifest){Executable=Path.GetFullPath(executable);this.manifest=manifest;}
    private static string[] CheckLayout(string executable,IReadOnlyDictionary<string,string> manifest)
    {
        var directory=Path.GetDirectoryName(Path.GetFullPath(executable))!;
        if(!string.Equals(Path.GetFileName(executable),"sd-cli.exe",StringComparison.OrdinalIgnoreCase))throw new IOException("Unexpected managed image runtime filename.");
        ManagedPngVerifier.CheckOrdinaryDirectory(directory);ProfileStore.RequirePrivateFolder(directory,requireProtected:false);
        var paths=Directory.EnumerateFileSystemEntries(directory).ToArray();
        if(paths.Length!=manifest.Count||!paths.Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(manifest.Keys))throw new IOException("Unreviewed managed image runtime bundle layout.");
        foreach(var path in paths)ManagedPngVerifier.CheckOrdinaryFile(path);
        return paths;
    }
    // Capability probe is cheap. Full sidecar hashing/locking is mandatory after lease admission,
    // before the text swap; capability alone does not authorize an image runtime launch.
    internal static bool Probe(string executable,IReadOnlyDictionary<string,string> manifest)
    {
        try{CheckLayout(executable,manifest);using var file=Open(executable,manifest["sd-cli.exe"]);return true;}catch{return false;}
    }
    private static FileStream Open(string path,string digest)
    {
        var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        try
        {
            ManagedPngVerifier.CheckFinalHandle(file.SafeFileHandle,path);ManagedPngVerifier.CheckSingleLink(file.SafeFileHandle);
            if(!ProfileStore.PrivateAcl(file.GetAccessControl(),requireProtected:false)||!ManagedImageReference.ValidDigest(digest)||
                Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant()!=digest)throw new IOException("Reference image runtime file identity mismatch.");
            file.Position=0;return file;
        }
        catch{file.Dispose();throw;}
    }
    internal static ManagedImageRuntimePin Acquire(string executable,IReadOnlyDictionary<string,string> manifest,CancellationToken token)
    {
        var pin=new ManagedImageRuntimePin(executable,manifest);
        try
        {
            foreach(var path in CheckLayout(executable,manifest))
            {
                token.ThrowIfCancellationRequested();pin.files.Add(Open(path,manifest[Path.GetFileName(path)]));
            }
            token.ThrowIfCancellationRequested();CheckLayout(executable,manifest);return pin;
        }
        catch{pin.Dispose();throw;}
    }
    internal void RequireExecutable(string executable)
    {
        if(files.Count==0||!string.Equals(Path.GetFullPath(executable),Executable,StringComparison.OrdinalIgnoreCase))throw new IOException("Reviewed runtime lease unavailable.");
        CheckLayout(executable,manifest);
    }
    internal void Quarantine(){if(quarantined)return;quarantined=true;Quarantined.Add(this);}
    public void Dispose(){if(quarantined)return;foreach(var file in files)file.Dispose();files.Clear();}
}
