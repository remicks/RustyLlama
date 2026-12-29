using System.Buffers.Binary;
using System.Security.Cryptography;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using System.Windows.Media.Imaging;

namespace RustyLlama;

/// <summary>Managed image output must be complete, bounded and confined to an app-created ordinary directory.</summary>
public sealed record ManagedPngMetadata(string Sha256, long ByteLength, int Width, int Height);

internal static class ManagedPngVerifier
{
    internal const int MaxBytes = 16 * 1024 * 1024;
    internal static void CheckOrdinaryDirectory(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal))
            throw new IOException("Managed image directory is not local.");
        if(new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).DriveType is not (DriveType.Fixed or DriveType.Removable))throw new IOException("Managed image directory is not on a local drive.");
        for (var dir = new DirectoryInfo(path); dir is not null; dir = dir.Parent)
            if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Managed image directory is not ordinary.");
    }
    internal static FileInfo CheckOrdinaryFile(string path)
    {
        var f = new FileInfo(path);
        if (!f.Exists || f.Attributes.HasFlag(FileAttributes.ReparsePoint) || f.DirectoryName is null)
            throw new IOException("Managed file is not ordinary.");
        CheckOrdinaryDirectory(f.DirectoryName);
        return f;
    }
    internal static string EnsureOutputRoot(string localFolder)
    {
        CheckOrdinaryDirectory(localFolder);
        ProfileStore.RequirePrivateFolder(localFolder);
        string root = Path.Combine(localFolder, "ManagedImages");
        Directory.CreateDirectory(root);
        CheckOrdinaryDirectory(root);
        ProfileStore.RequirePrivateFolder(root, requireProtected:false);
        return root;
    }
    internal static string CheckOutputPath(string root, string path)
    {
        string full = Path.GetFullPath(path);
        string? run = Path.GetDirectoryName(full);
        string id = Path.GetFileName(run) ?? "";
        if (run is null || Path.GetDirectoryName(run) is not { } parent ||
            !string.Equals(parent, Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetFileName(full), "image.png", StringComparison.Ordinal) ||
            id.Length != 32 || !Guid.TryParseExact(id,"N",out _) || id != id.ToLowerInvariant())
            throw new IOException("Managed image path is outside its run.");
        CheckOrdinaryDirectory(root);
        ProfileStore.RequirePrivateFolder(root, requireProtected:false);
        ProfileStore.RequirePrivateFolder(run, requireProtected:false);
        CheckOrdinaryFile(full);
        return id;
    }

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file,StringBuilder name,uint size,uint flags);
    internal static void CheckFinalHandle(SafeFileHandle file,string expected)
    {
        var name=new StringBuilder(512);
        uint n=GetFinalPathNameByHandle(file,name,(uint)name.Capacity,0);
        if(n>=name.Capacity && n<32768){name=new StringBuilder((int)n+1);n=GetFinalPathNameByHandle(file,name,(uint)name.Capacity,0);}
        if(n==0 || n>=name.Capacity)throw new IOException("Unable to verify managed file handle.");
        string actual=name.ToString();
        if(!actual.StartsWith(@"\\?\",StringComparison.Ordinal)||actual.StartsWith(@"\\?\UNC\",StringComparison.OrdinalIgnoreCase)||
            !string.Equals(actual[4..],Path.GetFullPath(expected),StringComparison.OrdinalIgnoreCase))
            throw new IOException("Managed file handle resolved outside its expected path.");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HandleInformation
    {
        public uint Attributes,CreationLow,CreationHigh,AccessLow,AccessHigh,WriteLow,WriteHigh,
            VolumeSerial,SizeHigh,SizeLow,NumberOfLinks,IndexHigh,IndexLow;
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file,out HandleInformation information);
    internal sealed record OrdinaryFileIdentity(uint Volume,uint High,uint Low);
    internal static OrdinaryFileIdentity CheckSingleLinkIdentity(SafeFileHandle file)
    {
        if(!GetFileInformationByHandle(file,out var info)||info.NumberOfLinks!=1||
            (info.Attributes&(uint)FileAttributes.ReparsePoint)!=0)
            throw new IOException("Managed file is not a single ordinary file.");
        return new(info.VolumeSerial,info.IndexHigh,info.IndexLow);
    }
    internal static void CheckSingleLink(SafeFileHandle file)=>_ = CheckSingleLinkIdentity(file);

    // Inflater normally reads ahead in chunks. Near the end, supply only one byte per read
    // so compressed bytes after the unique zlib stream cannot disappear into an inflater buffer.
    private sealed class ExactTailStream(MemoryStream input) : Stream
    {
        public override bool CanRead=>true;public override bool CanSeek=>false;public override bool CanWrite=>false;
        public override long Length=>throw new NotSupportedException();public override long Position {get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
        public override int Read(byte[] buffer,int offset,int count)=>Read(buffer.AsSpan(offset,count));
        public override int Read(Span<byte> buffer)
        {
            long remaining=input.Length-input.Position;if(remaining<=0||buffer.Length==0)return 0;
            int take=remaining<=65536?1:(int)Math.Min(buffer.Length,remaining-65536);
            return input.Read(buffer[..take]);
        }
        public override void Flush()=>throw new NotSupportedException();
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
    }
    private static void VerifyZlib(MemoryStream compressed,int width,int height,int channels)
    {
        if(compressed.Length<6)throw new IOException("Insufficient PNG zlib stream.");
        var bytes=compressed.GetBuffer();
        int cmf=bytes[0],flg=bytes[1];
        if((cmf&15)!=8||(cmf>>4)>7||((cmf<<8)|flg)%31!=0||(flg&32)!=0)throw new IOException("Invalid PNG zlib header.");
        uint expectedAdler=BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan((int)compressed.Length-4,4));
        compressed.Position=0;
        using var source=new ExactTailStream(compressed);
        using var z=new ZLibStream(source,CompressionMode.Decompress,true);
        var row=new byte[checked(width*channels+1)];
        uint s1=1,s2=0;
        for(int y=0;y<height;y++)
        {
            z.ReadExactly(row);
            if(row[0]>4)throw new IOException("Invalid PNG scanline filter.");
            foreach(byte b in row){s1=(s1+b)%65521;s2=(s2+s1)%65521;}
        }
        if(z.ReadByte()!=-1||compressed.Position!=compressed.Length||((s2<<16)|s1)!=expectedAdler)
            throw new IOException("PNG compressed stream has wrong length, trailing bytes or checksum.");
    }

    private static readonly byte[] Signature = [137,80,78,71,13,10,26,10];
    private static readonly uint[] CrcTable = BuildCrc();
    private static uint[] BuildCrc()
    {
        var t = new uint[256];
        for (uint n=0;n<256;n++) { uint c=n; for(int k=0;k<8;k++) c=(c&1)!=0?0xedb88320U^(c>>1):c>>1; t[n]=c; }
        return t;
    }
    private static uint Crc(uint crc, ReadOnlySpan<byte> bytes)
    { foreach(byte b in bytes) crc=CrcTable[(crc^b)&255]^(crc>>8); return crc; }

    internal static ManagedPngMetadata Verify(string root, string path, int expectedWidth, int expectedHeight)
    {
        CheckOutputPath(root,path);
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        CheckFinalHandle(f.SafeFileHandle,path);CheckSingleLink(f.SafeFileHandle);
        return VerifyStream(f,expectedWidth,expectedHeight);
    }

    // The reference snapshot uses the same complete CRC, zlib and decoded-pixel verification as
    // generated output. Only bounded, ordinary 8-bit RGB/RGBA noninterlaced PNG is admitted.
    internal static ManagedPngMetadata VerifyReference(byte[] bytes)
    {
        if(bytes.Length is <45 or >MaxBytes)throw new IOException("Reference image byte limit exceeded.");
        uint width=BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16,4)),height=BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(20,4));
        if(width is <1 or >4096 || height is <1 or >4096 || (ulong)width*height>4_194_304)
            throw new IOException("Reference image pixel limit exceeded.");
        using var stream=new MemoryStream(bytes,writable:false);
        return VerifyStream(stream,(int)width,(int)height);
    }

    private static ManagedPngMetadata VerifyStream(Stream f,int expectedWidth,int expectedHeight)
    {
        if (f.Length < 45 || f.Length > MaxBytes) throw new IOException("Managed image byte limit exceeded.");
        Span<byte> sig = stackalloc byte[8]; f.ReadExactly(sig);
        if (!sig.SequenceEqual(Signature)) throw new IOException("Invalid PNG signature.");
        Span<byte> header = stackalloc byte[8];
        Span<byte> crcBytes = stackalloc byte[4];
        Span<byte> ihdrData = stackalloc byte[13];
        byte[] buffer = new byte[8192];
        bool ihdr=false, idat=false, idatEnded=false, end=false;
        int channels=0;
        var ancillary=new HashSet<string>(StringComparer.Ordinal);
        using var compressed=new MemoryStream();
        while (f.Position < f.Length)
        {
            f.ReadExactly(header);
            uint length = BinaryPrimitives.ReadUInt32BigEndian(header[..4]);
            if (length > MaxBytes || length+4L > f.Length-f.Position) throw new IOException("Invalid PNG chunk size.");
            string type=System.Text.Encoding.ASCII.GetString(header[4..]);
            if (!ihdr && type!="IHDR") throw new IOException("PNG must begin with IHDR.");
            if (idat && type!="IDAT") idatEnded=true;
            uint crc=Crc(0xffffffffU, header[4..]);
            if (type=="IHDR")
            {
                if (ihdr || length!=13) throw new IOException("Invalid PNG IHDR.");
                Span<byte> data=ihdrData; f.ReadExactly(data); crc=Crc(crc,data);
                if (BinaryPrimitives.ReadUInt32BigEndian(data[..4])!=expectedWidth ||
                    BinaryPrimitives.ReadUInt32BigEndian(data.Slice(4,4))!=expectedHeight ||
                    data[8]!=8 || data[9] is not (2 or 6) || data[10]!=0 || data[11]!=0 || data[12]!=0)
                    throw new IOException("Unexpected PNG dimensions or pixel format.");
                channels=data[9]==2?3:4;ihdr=true;
            }
            else
            {
                if(type=="IDAT")
                {
                    if(idatEnded || length==0) throw new IOException("Invalid PNG IDAT sequence.");
                    idat=true;
                }
                else if(type=="IEND")
                {
                    if(!idat || length!=0) throw new IOException("Invalid PNG end.");
                    end=true;
                }
                else
                {
                    int expected=type switch {"sRGB"=>1,"gAMA"=>4,"cHRM"=>32,"pHYs"=>9,"sBIT"=>channels,_=>-1};
                    if(expected<0 || length!=expected || idat || !ancillary.Add(type))
                        throw new IOException("Unexpected PNG chunk, order, length or embedded metadata.");
                }
                long left=length;
                while(left>0){int n=(int)Math.Min(buffer.Length,left);f.ReadExactly(buffer.AsSpan(0,n));crc=Crc(crc,buffer.AsSpan(0,n));if(type=="IDAT")compressed.Write(buffer,0,n);left-=n;}
            }
            f.ReadExactly(crcBytes);
            if ((crc^0xffffffffU)!=BinaryPrimitives.ReadUInt32BigEndian(crcBytes)) throw new IOException("Invalid PNG CRC.");
            if(end){if(f.Position!=f.Length)throw new IOException("Trailing PNG data.");break;}
        }
        if(!end)throw new IOException("Incomplete PNG.");
        VerifyZlib(compressed,expectedWidth,expectedHeight,channels);
        // OnLoad plus CopyPixels forces actual bounded full pixel decode, not merely header parsing.
        f.Position=0;
        var decoder=new PngBitmapDecoder(f, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        if(decoder.Frames.Count!=1)throw new IOException("Animated or multiframe images are unsupported.");
        var frame=decoder.Frames[0];
        if(frame.PixelWidth!=expectedWidth||frame.PixelHeight!=expectedHeight||frame.Format.BitsPerPixel is < 24 or > 32)
            throw new IOException("Decoded PNG format or dimensions mismatch.");
        int stride=checked((frame.PixelWidth*frame.Format.BitsPerPixel+7)/8);
        var pixels=new byte[checked(stride*frame.PixelHeight)];
        frame.CopyPixels(pixels,stride,0);
        f.Position=0; string hash=Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();
        return new(hash,f.Length,expectedWidth,expectedHeight);
    }
}
