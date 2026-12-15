using System.Runtime.InteropServices;
using WinBuds.Core.Protocol.Common;

namespace WinBuds.Core.Bluetooth;

public sealed record PairedBluetoothDevice(ulong Address, string Name, bool Connected, BrandId? Brand);

public sealed class BluetoothRfcommLink : IDisposable
{
    private nint _socket;
    private bool _disposed;

    internal BluetoothRfcommLink(nint socket)
    {
        _socket = socket;
    }

    /// <summary>Returns bytes read, 0 on 50 ms timeout, or -1 if link closed/errored.</summary>
    public int Read(byte[] buffer, out string? error)
    {
        error = null;
        if (_disposed) { error = "Link disposed"; return -1; }

        int n = WinBluetoothTransport.Recv(_socket, buffer, buffer.Length, 0);
        if (n > 0) return n;
        if (n == 0) { error = "Closed by earbuds"; return -1; }

        int wsa = WinBluetoothTransport.WSAGetLastError();
        if (wsa == WinBluetoothTransport.WsaETimedOut) return 0;
        error = $"recv failed (WSA {wsa})";
        return -1;
    }

    public bool Write(byte[] data, out string? error)
    {
        error = null;
        if (_disposed) { error = "Link disposed"; return false; }

        int sent = WinBluetoothTransport.Send(_socket, data, data.Length, 0);
        if (sent == data.Length) return true;
        error = $"send failed (WSA {WinBluetoothTransport.WSAGetLastError()})";
        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_socket != WinBluetoothTransport.InvalidSocket)
        {
            WinBluetoothTransport.CloseSocket(_socket);
            _socket = WinBluetoothTransport.InvalidSocket;
        }
    }
}

public static partial class WinBluetoothTransport
{
    internal const nint InvalidSocket = -1;
    private const int AfBth = 32;
    private const int SockStream = 1;
    private const int BthProtoRfcomm = 3;
    private const int SolSocket = 0xFFFF;
    private const int SoRcvTimeo = 0x1006;
    private const int NsBth = 16;
    private const uint LupFlushCache = 0x1000;
    private const uint LupReturnBlob = 0x0200;
    private const uint BluetoothServiceEnable = 0x01;
    private const int WsaEAddrNotAvail = 10049;
    internal const int WsaETimedOut = 10060;
    private const int WsaENoMore = 10110;
    private const int WsaNoMore = 10102;

    private static bool _wsaStarted;
    private static readonly object WsaGate = new();

    private static void EnsureWsa()
    {
        if (_wsaStarted) return;
        lock (WsaGate)
        {
            if (_wsaStarted) return;
            var data = new byte[512];
            WSAStartup(0x0202, data);
            _wsaStarted = true;
        }
    }

    public static List<PairedBluetoothDevice> GetPairedDevices()
    {
        var result = new List<PairedBluetoothDevice>();
        var search = new BLUETOOTH_DEVICE_SEARCH_PARAMS
        {
            dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_SEARCH_PARAMS>(),
            fReturnAuthenticated = 1,
            fReturnRemembered = 1,
            fReturnConnected = 1,
            fReturnUnknown = 0,
            fIssueInquiry = 0,
            cTimeoutMultiplier = 0,
            hRadio = IntPtr.Zero
        };

        var info = BLUETOOTH_DEVICE_INFO.Create();
        IntPtr handle = BluetoothFindFirstDevice(ref search, ref info);
        if (handle == IntPtr.Zero) return result;

        try
        {
            do
            {
                Guid[] guids = new Guid[32];
                uint count = (uint)guids.Length;
                int ok = BluetoothEnumerateInstalledServices(IntPtr.Zero, ref info, ref count, guids);
                Guid[] actualGuids = ok == 0 ? guids[..(int)Math.Min(count, 32)] : [];
                string name = info.szName ?? string.Empty;
                result.Add(new PairedBluetoothDevice(
                    info.Address,
                    name,
                    info.fConnected != 0,
                    BrandDetector.Detect(actualGuids, name)));
            }
            while (BluetoothFindNextDevice(handle, ref info) != 0);
        }
        finally
        {
            BluetoothFindDeviceClose(handle);
        }

        return result;
    }

    public static void BringUpAudio(ulong addr)
    {
        var info = BLUETOOTH_DEVICE_INFO.Create();
        info.Address = addr;
        Guid a2dp = BrandDetector.ToGuid((((UInt128)0x0000110BUL) << 96) | BrandDetector.BaseUuid);
        Guid hfp = BrandDetector.ToGuid((((UInt128)0x0000111EUL) << 96) | BrandDetector.BaseUuid);
        BluetoothSetServiceState(IntPtr.Zero, ref info, ref a2dp, BluetoothServiceEnable);
        BluetoothSetServiceState(IntPtr.Zero, ref info, ref hfp, BluetoothServiceEnable);
    }

    public static BluetoothRfcommLink Connect(ulong addr, BrandId brand, out string? error)
    {
        if (brand == BrandId.Oppo) return ConnectOppo(addr, out error);
        return ConnectListed(addr, brand, out error);
    }

    private static BluetoothRfcommLink ConnectOppo(ulong addr, out string? error)
    {
        string lastErr = "Connection failed";
        bool offered = false;

        foreach (UInt128 uuid in BrandDetector.OppoServices)
        {
            BluetoothRfcommLink? link = ConnectAt(addr, BrandDetector.ToGuid(uuid), 0, out int wsa, out string? err);
            if (link is not null)
            {
                error = null;
                return link;
            }
            if (wsa != WsaEAddrNotAvail) offered = true;
            lastErr = err ?? lastErr;
        }

        if (offered)
        {
            error = lastErr;
            return null!;
        }

        BluetoothRfcommLink? sppLink = ConnectAt(addr, BrandDetector.ToGuid(BrandDetector.PlainSpp), 0, out _, out error);
        return sppLink!;
    }

    private static BluetoothRfcommLink ConnectListed(ulong addr, BrandId brand, out string? error)
    {
        List<SdpService> records = QuerySdpRecords(addr, out string? sdpErr);
        if (sdpErr is not null)
        {
            error = sdpErr;
            return null!;
        }

        byte? channel = SdpParser.FindChannel(records, brand);
        if (channel is null)
        {
            error = $"No {brand} service found in {records.Count} SDP records.";
            return null!;
        }

        return ConnectAt(addr, Guid.Empty, channel.Value, out _, out error)!;
    }

    private static BluetoothRfcommLink? ConnectAt(ulong addr, Guid serviceClassId, uint port, out int wsaError, out string? error)
    {
        EnsureWsa();
        nint sock = socket(AfBth, SockStream, BthProtoRfcomm);
        if (sock == InvalidSocket)
        {
            wsaError = WSAGetLastError();
            error = $"socket failed (WSA {wsaError})";
            return null;
        }

        var sa = new SOCKADDR_BTH
        {
            addressFamily = AfBth,
            btAddr = addr,
            serviceClassId = serviceClassId,
            port = port
        };

        if (connect(sock, ref sa, Marshal.SizeOf<SOCKADDR_BTH>()) != 0)
        {
            wsaError = WSAGetLastError();
            error = $"connect failed (WSA {wsaError})";
            CloseSocket(sock);
            return null;
        }

        uint timeoutMs = 50;
        setsockopt(sock, SolSocket, SoRcvTimeo, ref timeoutMs, 4);
        wsaError = 0;
        error = null;
        return new BluetoothRfcommLink(sock);
    }

    private static unsafe List<SdpService> QuerySdpRecords(ulong addr, out string? error)
    {
        EnsureWsa();
        error = null;
        var list = new List<SdpService>();
        byte[] b = BitConverter.GetBytes(addr);
        string ctxStr = $"({b[5]:X2}:{b[4]:X2}:{b[3]:X2}:{b[2]:X2}:{b[1]:X2}:{b[0]:X2})";
        Guid l2cap = BrandDetector.ToGuid(BrandDetector.L2CapUuid);

        fixed (char* ctxPtr = ctxStr)
        {
            var q = new WSAQUERYSETW
            {
                dwSize = (uint)Marshal.SizeOf<WSAQUERYSETW>(),
                dwNameSpace = NsBth,
                lpServiceClassId = (nint)(&l2cap),
                lpszContext = (nint)ctxPtr
            };

            if (WSALookupServiceBeginW(ref q, LupFlushCache | LupReturnBlob, out nint handle) != 0)
            {
                error = $"SDP lookup failed (WSA {WSAGetLastError()})";
                return list;
            }

            try
            {
                byte[] buf = new byte[16384];
                fixed (byte* bufPtr = buf)
                {
                    while (true)
                    {
                        uint len = (uint)buf.Length;
                        if (WSALookupServiceNextW(handle, LupReturnBlob, ref len, (nint)bufPtr) != 0)
                        {
                            int code = WSAGetLastError();
                            if (code == WsaENoMore || code == WsaNoMore) break;
                            error = $"SDP lookup next failed (WSA {code})";
                            return list;
                        }

                        var res = Marshal.PtrToStructure<WSAQUERYSETW>((nint)bufPtr);
                        if (res.lpBlob != IntPtr.Zero)
                        {
                            var blob = Marshal.PtrToStructure<WSA_BLOB>(res.lpBlob);
                            if (blob.pBlobData != IntPtr.Zero && blob.cbSize > 0)
                            {
                                var span = new ReadOnlySpan<byte>((void*)blob.pBlobData, (int)blob.cbSize);
                                list.AddRange(SdpParser.ParseServices(span));
                            }
                        }
                    }
                }
            }
            finally
            {
                WSALookupServiceEnd(handle);
            }
        }

        return list;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct SOCKADDR_BTH
    {
        public ushort addressFamily;
        public ulong btAddr;
        public Guid serviceClassId;
        public uint port;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BLUETOOTH_DEVICE_SEARCH_PARAMS
    {
        public uint dwSize;
        public int fReturnAuthenticated;
        public int fReturnRemembered;
        public int fReturnUnknown;
        public int fReturnConnected;
        public int fIssueInquiry;
        public byte cTimeoutMultiplier;
        public IntPtr hRadio;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct BLUETOOTH_DEVICE_INFO
    {
        public uint dwSize;
        public ulong Address;
        public uint ulClassofDevice;
        public int fConnected;
        public int fRemembered;
        public int fAuthenticated;
        public ushort stLastSeenYear, stLastSeenMonth, stLastSeenDayOfWeek, stLastSeenDay, stLastSeenHour, stLastSeenMinute, stLastSeenSecond, stLastSeenMs;
        public ushort stLastUsedYear, stLastUsedMonth, stLastUsedDayOfWeek, stLastUsedDay, stLastUsedHour, stLastUsedMinute, stLastUsedSecond, stLastUsedMs;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)]
        public string szName;

        public static BLUETOOTH_DEVICE_INFO Create() => new()
        {
            dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_INFO>(),
            szName = string.Empty
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WSAQUERYSETW
    {
        public uint dwSize;
        public nint lpszServiceInstanceName;
        public nint lpServiceClassId;
        public nint lpVersion;
        public nint lpszComment;
        public uint dwNameSpace;
        public nint lpNSProviderId;
        public nint lpszContext;
        public uint dwNumberOfProtocols;
        public nint lpafpProtocols;
        public nint lpszQueryString;
        public uint dwNumberOfCsAddrs;
        public nint lpcsaBuffer;
        public uint dwOutputFlags;
        public nint lpBlob;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WSA_BLOB
    {
        public uint cbSize;
        public nint pBlobData;
    }

    [DllImport("Ws2_32.dll")]
    private static extern int WSAStartup(ushort wVersionRequested, byte[] lpWSAData);

    [DllImport("Ws2_32.dll", SetLastError = true)]
    private static extern nint socket(int af, int type, int protocol);

    [DllImport("Ws2_32.dll", SetLastError = true)]
    private static extern int connect(nint s, ref SOCKADDR_BTH name, int namelen);

    [DllImport("Ws2_32.dll", SetLastError = true)]
    private static extern int setsockopt(nint s, int level, int optname, ref uint optval, int optlen);

    [DllImport("Ws2_32.dll", EntryPoint = "recv")]
    internal static extern int Recv(nint s, byte[] buf, int len, int flags);

    [DllImport("Ws2_32.dll", EntryPoint = "send")]
    internal static extern int Send(nint s, byte[] buf, int len, int flags);

    [DllImport("Ws2_32.dll", EntryPoint = "closesocket")]
    internal static extern int CloseSocket(nint s);

    [DllImport("Ws2_32.dll")]
    internal static extern int WSAGetLastError();

    [DllImport("Ws2_32.dll", CharSet = CharSet.Unicode)]
    private static extern int WSALookupServiceBeginW(ref WSAQUERYSETW lpqsRestrictions, uint dwControlFlags, out nint lphLookup);

    [DllImport("Ws2_32.dll", CharSet = CharSet.Unicode)]
    private static extern int WSALookupServiceNextW(nint hLookup, uint dwControlFlags, ref uint lpdwBufferLength, nint lpqsResults);

    [DllImport("Ws2_32.dll")]
    private static extern int WSALookupServiceEnd(nint hLookup);

    [DllImport("Bthprops.cpl", CharSet = CharSet.Unicode)]
    private static extern IntPtr BluetoothFindFirstDevice(ref BLUETOOTH_DEVICE_SEARCH_PARAMS pbtsp, ref BLUETOOTH_DEVICE_INFO pbtdi);

    [DllImport("Bthprops.cpl", CharSet = CharSet.Unicode)]
    private static extern int BluetoothFindNextDevice(IntPtr hFind, ref BLUETOOTH_DEVICE_INFO pbtdi);

    [DllImport("Bthprops.cpl")]
    private static extern int BluetoothFindDeviceClose(IntPtr hFind);

    [DllImport("Bthprops.cpl")]
    private static extern int BluetoothEnumerateInstalledServices(IntPtr hRadio, ref BLUETOOTH_DEVICE_INFO pbtdi, ref uint pcServices, [Out] Guid[] pGuidServices);

    [DllImport("Bthprops.cpl")]
    private static extern int BluetoothSetServiceState(IntPtr hRadio, ref BLUETOOTH_DEVICE_INFO pbtdi, ref Guid pGuidService, uint dwServiceFlags);
}
