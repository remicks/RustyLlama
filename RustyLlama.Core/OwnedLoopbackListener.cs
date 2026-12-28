using System.Runtime.InteropServices;
using System.Net;
namespace RustyLlama;
internal static class OwnedLoopbackListener
{
    // Native Windows TCP_TABLE_OWNER_PID_LISTENER for AF_INET.
    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int tableClass, uint reserved);
    internal static bool IsExclusive(int port, int pid)
    {
        int size = 0;
        if (GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2, 3, 0) != 122 || size < 4 || size > 16_777_216) return false;
        var table = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(table, ref size, false, 2, 3, 0) != 0) return false;
            int count = Marshal.ReadInt32(table);
            if (count < 0 || count > (size - 4) / 24) return false;
            int matches = 0;
            for (int i = 0; i < count; i++)
            {
                var row = IntPtr.Add(table, 4 + 24 * i);
                int localPort = (ushort)IPAddress.NetworkToHostOrder((short)Marshal.ReadInt32(row, 8));
                if (localPort != port) continue;
                if (Marshal.ReadInt32(row, 4) != 0x0100007f || Marshal.ReadInt32(row, 20) != pid) return false;
                matches++;
            }
            return matches == 1;
        }
        finally { Marshal.FreeHGlobal(table); }
    }
}
