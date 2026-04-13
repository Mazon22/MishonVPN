using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;

namespace VpnClient.Infrastructure.Utilities;

/// <summary>
/// Provides methods to detect and release TCP/UDP ports that are held by orphaned processes.
/// </summary>
public static class PortKiller
{
    /// <summary>
    /// Kills all processes with the specified name (without .exe extension).
    /// </summary>
    public static void KillProcessesByName(string processName)
    {
        try
        {
            var processes = Process.GetProcessesByName(processName);
            foreach (var proc in processes)
            {
                try
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(3000);
                }
                catch { /* already exited or access denied */ }
                finally
                {
                    proc.Dispose();
                }
            }
        }
        catch { /* best-effort cleanup */ }
    }

    /// <summary>
    /// Finds and kills any process listening on the specified TCP port.
    /// Returns true if the port was freed (or already free).
    /// </summary>
    public static async Task<bool> TryFreePortAsync(int port, CancellationToken cancellationToken = default)
    {
        var pid = FindProcessListeningOnPort(port);
        if (pid == 0)
        {
            return true;
        }

        try
        {
            using var proc = Process.GetProcessById((int)pid);
            proc.Kill(entireProcessTree: true);
            await proc.WaitForExitAsync(cancellationToken);

            var deadline = DateTimeOffset.UtcNow.AddSeconds(3);
            while (DateTimeOffset.UtcNow < deadline)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (FindProcessListeningOnPort(port) == 0)
                {
                    return true;
                }

                await Task.Delay(100, cancellationToken);
            }

            return FindProcessListeningOnPort(port) == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Finds the PID of the process listening on the specified TCP port.
    /// Returns 0 if no process is found.
    /// </summary>
    public static uint FindProcessListeningOnPort(int port)
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return FindProcessOnWindows(port);
        }

        return 0;
    }

    private static uint FindProcessOnWindows(int port)
    {
        uint size = 0;
        var result = GetExtendedTcpTable(
            IntPtr.Zero,
            ref size,
            sort: false,
            ipVersion: AF_INET,
            tcpTableClass: TCP_TABLE_CLASS.TCP_TABLE_OWNER_PID_LISTENER,
            reserved: 0);

        if (result != ErrorInsufficientBuffer)
        {
            return 0;
        }

        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            result = GetExtendedTcpTable(
                buffer,
                ref size,
                sort: false,
                ipVersion: AF_INET,
                tcpTableClass: TCP_TABLE_CLASS.TCP_TABLE_OWNER_PID_LISTENER,
                reserved: 0);

            if (result != 0)
            {
                return 0;
            }

            var numEntries = (uint)Marshal.ReadInt32(buffer);
            var entryPtr = IntPtr.Add(buffer, sizeof(uint));
            var entrySize = Marshal.SizeOf<MibTcpRowOwnerPid>();

            for (uint i = 0; i < numEntries; i++)
            {
                var entry = Marshal.PtrToStructure<MibTcpRowOwnerPid>(IntPtr.Add(entryPtr, (int)(i * entrySize)));

                if (entry.State == MibTcpStateListen && ConvertPort(entry.LocalPort) == port)
                {
                    return entry.OwningPid;
                }
            }
        }
        catch
        {
            return 0;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return 0;
    }

    private static int ConvertPort(uint rawPort)
    {
        var port = unchecked((ushort)rawPort);
        return (ushort)IPAddress.NetworkToHostOrder((short)port);
    }

    private const int AF_INET = 2;
    private const int ErrorInsufficientBuffer = 122;
    private const uint MibTcpStateListen = 2;

    private enum TCP_TABLE_CLASS
    {
        TCP_TABLE_OWNER_PID_LISTENER = 3
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MibTcpRowOwnerPid
    {
        public uint State;
        public uint LocalAddr;
        public uint LocalPort;
        public uint RemoteAddr;
        public uint RemotePort;
        public uint OwningPid;
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(
        IntPtr pTcpTable,
        ref uint dwOutBufLen,
        bool sort,
        int ipVersion,
        TCP_TABLE_CLASS tcpTableClass,
        uint reserved);
}
