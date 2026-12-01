using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace KiNexus.Core.Hardware;

public interface IHardwareDetector
{
    /// <summary>Einmal erkannt und dann gemerkt (Grafikkarten ändern sich nicht, während die App läuft).</summary>
    HardwareInfo Current { get; }
}

/// <summary>
/// Erkennt Grafikkarten über DXGI (geht für NVIDIA, AMD und Intel), den Prozessor über die Registry
/// und bei NVIDIA zusätzlich Treiber und CUDA-Version über NVML.
/// Schlägt etwas fehl, gibt es leere Werte statt eines Absturzes.
/// </summary>
public sealed class HardwareDetector : IHardwareDetector
{
    private readonly ILogger<HardwareDetector> _logger;
    private readonly Lazy<HardwareInfo> _info;

    public HardwareDetector(ILogger<HardwareDetector> logger)
    {
        _logger = logger;
        _info = new Lazy<HardwareInfo>(Detect);
    }

    public HardwareInfo Current => _info.Value;

    private HardwareInfo Detect()
    {
        var gpus = ReadGpus();
        var info = new HardwareInfo(gpus, ReadCpu(), ReadRamTotal(), gpus.Any(g => g.Vendor == GpuVendor.Nvidia) ? ReadNvidia() : null);
        _logger.LogInformation("Hardware erkannt:{NewLine}{Description}", Environment.NewLine, info.Describe());
        return info;
    }

    private List<GpuInfo> ReadGpus()
    {
        var list = new List<GpuInfo>();
        try
        {
            var factoryId = typeof(IDxgiFactory1).GUID;
            if (CreateDXGIFactory1(ref factoryId, out var factory) != 0 || factory is null)
            {
                return list;
            }

            try
            {
                var deviceId = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c"); // IDXGIDevice: liefert die Treiberversion
                for (uint i = 0; factory.EnumAdapters1(i, out var adapter) == 0 && adapter is not null; i++)
                {
                    try
                    {
                        if (adapter.GetDesc1(out var desc) != 0 || (desc.Flags & 2) != 0) // 2 = Software-Adapter
                        {
                            continue;
                        }

                        string? driver = null;
                        if (adapter.CheckInterfaceSupport(ref deviceId, out var umd) == 0)
                        {
                            driver = string.Create(CultureInfo.InvariantCulture,
                                $"{(umd >> 48) & 0xFFFF}.{(umd >> 32) & 0xFFFF}.{(umd >> 16) & 0xFFFF}.{umd & 0xFFFF}");
                        }

                        var luid = string.Create(CultureInfo.InvariantCulture, $"0x{(uint)desc.LuidHigh:X8}_0x{desc.LuidLow:X8}");
                        list.Add(new GpuInfo(desc.Description.Trim(), (int)desc.VendorId, desc.DedicatedVideoMemory, desc.SharedSystemMemory, driver, luid));
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(adapter);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(factory);
            }
        }
        catch (Exception ex) when (ex is COMException or DllNotFoundException or EntryPointNotFoundException or InvalidCastException)
        {
            _logger.LogWarning(ex, "Grafikkarten liessen sich nicht über DXGI lesen.");
        }

        // Dieselbe Karte kann mehrfach erscheinen (z.B. Intel-Grafik bei Laptops mit zwei Grafikkarten, mit eigener LUID):
        // gleicher Name, Hersteller und Speicher = dieselbe Karte.
        return [.. list.GroupBy(g => (g.Name, g.VendorId, g.DedicatedVram)).Select(g => g.First())];
    }

    private static CpuInfo ReadCpu()
    {
        string? name = null;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            name = (key?.GetValue("ProcessorNameString") as string)?.Trim();
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            // Name bleibt leer.
        }

        return new CpuInfo(string.IsNullOrWhiteSpace(name) ? "Unbekannter Prozessor" : name, Environment.ProcessorCount, Avx2.IsSupported, Avx512F.IsSupported);
    }

    private static ulong ReadRamTotal()
    {
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        return GlobalMemoryStatusEx(ref status) ? status.TotalPhys : 0;
    }

    private NvidiaInfo? ReadNvidia()
    {
        try
        {
            if (NvmlInit() != 0)
            {
                return null;
            }

            try
            {
                var buffer = new byte[80];
                string? driver = NvmlSystemGetDriverVersion(buffer, (uint)buffer.Length) == 0
                    ? Encoding.ASCII.GetString(buffer).TrimEnd('\0')
                    : null;
                Version? cuda = NvmlSystemGetCudaDriverVersion(out var raw) == 0 && raw > 0
                    ? new Version(raw / 1000, raw % 1000 / 10)
                    : null;
                return new NvidiaInfo(driver, cuda);
            }
            finally
            {
                _ = NvmlShutdown();
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            _logger.LogWarning("NVIDIA-Karte gefunden, aber nvml.dll fehlt (Treiber unvollständig?).");
            return null;
        }
    }

    // ---------------------------------------------------------------- DXGI

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IDxgiFactory1? factory);

    /// <summary>IDXGIFactory1 mit allen Einträgen der Methodentabelle in der richtigen Reihenfolge (auch die geerbten).</summary>
    [ComImport]
    [Guid("770aae78-f26f-4dba-a829-253c83d1b387")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDxgiFactory1
    {
        [PreserveSig] int SetPrivateData(IntPtr a, uint b, IntPtr c);
        [PreserveSig] int SetPrivateDataInterface(IntPtr a, IntPtr b);
        [PreserveSig] int GetPrivateData(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int GetParent(IntPtr a, IntPtr b);
        [PreserveSig] int EnumAdapters(uint index, IntPtr adapter);
        [PreserveSig] int MakeWindowAssociation(IntPtr window, uint flags);
        [PreserveSig] int GetWindowAssociation(IntPtr window);
        [PreserveSig] int CreateSwapChain(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int CreateSoftwareAdapter(IntPtr module, IntPtr adapter);
        [PreserveSig] int EnumAdapters1(uint index, [MarshalAs(UnmanagedType.Interface)] out IDxgiAdapter1? adapter);
        [PreserveSig] int IsCurrent();
    }

    [ComImport]
    [Guid("29038f61-3839-4626-91fd-086879011a05")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDxgiAdapter1
    {
        [PreserveSig] int SetPrivateData(IntPtr a, uint b, IntPtr c);
        [PreserveSig] int SetPrivateDataInterface(IntPtr a, IntPtr b);
        [PreserveSig] int GetPrivateData(IntPtr a, IntPtr b, IntPtr c);
        [PreserveSig] int GetParent(IntPtr a, IntPtr b);
        [PreserveSig] int EnumOutputs(uint index, IntPtr output);
        [PreserveSig] int GetDesc(IntPtr desc);
        [PreserveSig] int CheckInterfaceSupport(ref Guid interfaceName, out long umdVersion);
        [PreserveSig] int GetDesc1(out AdapterDesc1 desc);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AdapterDesc1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public nuint DedicatedVideoMemoryRaw;
        public nuint DedicatedSystemMemory;
        public nuint SharedSystemMemoryRaw;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;

        public readonly ulong DedicatedVideoMemory => DedicatedVideoMemoryRaw;

        public readonly ulong SharedSystemMemory => SharedSystemMemoryRaw;
    }

    // ---------------------------------------------------------------- NVML, RAM

    [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2")]
    private static extern int NvmlInit();

    [DllImport("nvml.dll", EntryPoint = "nvmlShutdown")]
    private static extern int NvmlShutdown();

    [DllImport("nvml.dll", EntryPoint = "nvmlSystemGetDriverVersion")]
    private static extern int NvmlSystemGetDriverVersion(byte[] version, uint length);

    [DllImport("nvml.dll", EntryPoint = "nvmlSystemGetCudaDriverVersion_v2")]
    private static extern int NvmlSystemGetCudaDriverVersion(out int version);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }
}
