using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Collections.Concurrent;
using System.Security.AccessControl;
using Microsoft.Win32.SafeHandles;

namespace RustyLlama;

// The wire never carries a path. The approved digest names one ordinary private PNG in the
// local broker's reference inbox; the broker snapshots and verifies exact bytes before any swap.
internal sealed class ManagedImageReference : IDisposable
{
    private readonly byte[] bytes;
    internal ManagedPngMetadata Metadata { get; }
    internal int StrengthPercent { get; }
    public void Dispose()=>CryptographicOperations.ZeroMemory(bytes);
    private ManagedImageReference(byte[] bytes,ManagedPngMetadata metadata,int strength)
    { this.bytes=bytes;Metadata=metadata;StrengthPercent=strength; }

    internal static bool ValidDigest(string? value)=>value is {Length:64} && value.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f');
    internal static string CheckInbox(string localFolder,bool create=false)
    {
        ProfileStore.RequirePrivateFolder(localFolder);
        string root=Path.Combine(localFolder,"ManagedImageReferences");
        if(create)Directory.CreateDirectory(root);
        ManagedPngVerifier.CheckOrdinaryDirectory(root);ProfileStore.RequirePrivateFolder(root,requireProtected:false);
        return root;
    }

    internal static ManagedImageReference Load(string localFolder,string digest,long size,int strength,CancellationToken token)
    {
        if(!ValidDigest(digest) || size is <45 or >ManagedPngVerifier.MaxBytes || strength is <20 or >60)
            throw new IOException("Invalid managed reference declaration.");
        token.ThrowIfCancellationRequested();
        string root=CheckInbox(localFolder);
        string path=Path.Combine(root,digest+".png");
        ManagedPngVerifier.CheckOrdinaryFile(path);
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        ManagedPngVerifier.CheckFinalHandle(input.SafeFileHandle,path);ManagedPngVerifier.CheckSingleLink(input.SafeFileHandle);
        if(!ProfileStore.PrivateAcl(input.GetAccessControl(),requireProtected:false) || input.Length!=size)
            throw new IOException("Managed reference file identity or private ACL mismatch.");
        var bytes=new byte[checked((int)size)];
        try
        {
            int offset=0;
            while(offset<bytes.Length)
            {
                token.ThrowIfCancellationRequested();int count=Math.Min(65536,bytes.Length-offset);
                input.ReadExactly(bytes.AsSpan(offset,count));offset+=count;
            }
            if(input.ReadByte()!=-1 || !string.Equals(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),digest,StringComparison.Ordinal))
                throw new IOException("Managed reference digest mismatch.");
            token.ThrowIfCancellationRequested();
            var metadata=ManagedPngVerifier.VerifyReference(bytes);
            if(metadata.Sha256!=digest || metadata.ByteLength!=size)throw new IOException("Managed reference verification mismatch.");
            token.ThrowIfCancellationRequested();
            return new(bytes,metadata,strength);
        }
        catch{CryptographicOperations.ZeroMemory(bytes);throw;}
    }

    // Only the private app-generated run path is supplied. Hold the resulting READ handle
    // without write/delete sharing until the native process and descendants drain.
    internal async Task<FileStream> StageAsync(string path,CancellationToken token)
    {
        FileStream? locked=null;ManagedPngVerifier.OrdinaryFileIdentity? createdIdentity=null;
        try
        {
            token.ThrowIfCancellationRequested();
            using(var output=ProfileStore.CreatePrivateFile(path,FileOptions.Asynchronous))
            {
                createdIdentity=ManagedPngVerifier.CheckSingleLinkIdentity(output.SafeFileHandle);
                try { await output.WriteAsync(bytes,token).ConfigureAwait(false);output.Flush(true); }
                catch
                {
                    // Delete a partial failed copy using the exact still-open handle rather than
                    // guessing whether a subsequently reopened pathname is our file.
                    if(MarkOwnedHandleForDeletion(output.SafeFileHandle,path))createdIdentity=null;
                    throw;
                }
            }
            ManagedPngVerifier.CheckOrdinaryFile(path);
            locked=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            ManagedPngVerifier.CheckFinalHandle(locked.SafeFileHandle,path);
            if(ManagedPngVerifier.CheckSingleLinkIdentity(locked.SafeFileHandle)!=createdIdentity)throw new IOException("Staged reference was replaced.");
            if(!ProfileStore.PrivateAcl(locked.GetAccessControl())||locked.Length!=Metadata.ByteLength||
                Convert.ToHexString(SHA256.HashData(locked)).ToLowerInvariant()!=Metadata.Sha256)
                throw new IOException("Staged reference did not preserve the approved bytes.");
            locked.Position=0;token.ThrowIfCancellationRequested();
            return locked;
        }
        catch
        {
            locked?.Dispose();
            if(createdIdentity is not null)try { DeleteOwnedStage(path,Metadata,createdIdentity); } catch(IOException) { } catch(UnauthorizedAccessException) { }
            throw;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileDisposition { [MarshalAs(UnmanagedType.U1)] public bool DeleteFile; }
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file,int infoClass,ref FileDisposition info,uint size);
    internal static bool MarkOwnedHandleForDeletion(SafeFileHandle file,string expected)
    {
        try
        {
            ManagedPngVerifier.CheckFinalHandle(file,expected);ManagedPngVerifier.CheckSingleLink(file);
            var disposition=new FileDisposition{DeleteFile=true};
            return SetFileInformationByHandle(file,4,ref disposition,(uint)Marshal.SizeOf<FileDisposition>());
        }
        catch(IOException){return false;}
    }

    private static readonly ConcurrentBag<FileStream> QuarantinedLocks=new();
    internal static void QuarantineLockedCopy(FileStream file)=>QuarantinedLocks.Add(file);
    internal static void CompleteLockedCopy(FileStream file,string path,ManagedPngMetadata metadata,bool verifiedTermination,Action<FileStream>? quarantine=null)
    {
        if(!verifiedTermination){(quarantine??QuarantineLockedCopy)(file);return;}
        ManagedPngVerifier.OrdinaryFileIdentity identity;
        using(file){ManagedPngVerifier.CheckFinalHandle(file.SafeFileHandle,path);identity=ManagedPngVerifier.CheckSingleLinkIdentity(file.SafeFileHandle);}
        DeleteOwnedStage(path,metadata,identity);
    }

    internal static void DeleteOwnedStage(string path,ManagedPngMetadata metadata,ManagedPngVerifier.OrdinaryFileIdentity expectedIdentity)
    {
        ManagedPngVerifier.CheckOrdinaryFile(path);
        // Reopen with DELETE rights but no sharing. File ID, ACL and exact bytes are verified
        // on the same handle that is marked delete-on-close. Never delete by pathname.
        using var file=new FileInfo(path).Create(FileMode.Open,FileSystemRights.Read|FileSystemRights.Delete,FileShare.None,4096,FileOptions.None,null);
        ManagedPngVerifier.CheckFinalHandle(file.SafeFileHandle,path);
        if(ManagedPngVerifier.CheckSingleLinkIdentity(file.SafeFileHandle)!=expectedIdentity||
            !ProfileStore.PrivateAcl(file.GetAccessControl())||file.Length!=metadata.ByteLength||
            Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant()!=metadata.Sha256)
            throw new IOException("Staged reference cleanup identity mismatch.");
        if(!MarkOwnedHandleForDeletion(file.SafeFileHandle,path))throw new IOException("Unable to mark verified staged reference for deletion.");
    }
}
