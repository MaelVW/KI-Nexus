using System.Runtime.InteropServices;

namespace KiNexus.Core.Hardware;

/// <summary>
/// Liest die Belegung des Grafikspeichers für jede Grafikkarte (NVIDIA, AMD, Intel) aus den
/// Windows-Leistungsindikatoren „GPU Adapter Memory“ (dieselben Zahlen wie im Task-Manager).
/// </summary>
public sealed class GpuMemoryCounters : IDisposable
{
    private const uint PdhFmtLarge = 0x00000400;
    private const int PdhMoreData = unchecked((int)0x800007D2);

    private IntPtr _query;
    private IntPtr _dedicated;
    private IntPtr _shared;
    private bool _failed;

    /// <summary>Belegter eigener und geteilter Grafikspeicher der Karte mit dieser LUID. Null = nicht lesbar.</summary>
    public (ulong Dedicated, ulong Shared)? Read(string luid)
    {
        if (!EnsureOpen() || PdhCollectQueryData(_query) != 0)
        {
            return null;
        }

        var dedicated = SumFor(_dedicated, luid);
        var shared = SumFor(_shared, luid);
        return dedicated is null && shared is null ? null : (dedicated ?? 0, shared ?? 0);
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero)
        {
            _ = PdhCloseQuery(_query);
            _query = IntPtr.Zero;
        }
    }

    private bool EnsureOpen()
    {
        if (_query != IntPtr.Zero)
        {
            return true;
        }

        if (_failed)
        {
            return false;
        }

        try
        {
            if (PdhOpenQuery(null, IntPtr.Zero, out _query) == 0
                && PdhAddEnglishCounter(_query, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out _dedicated) == 0
                && PdhAddEnglishCounter(_query, @"\GPU Adapter Memory(*)\Shared Usage", IntPtr.Zero, out _shared) == 0)
            {
                return true;
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // Ältere Windows-Versionen ohne diese Zähler.
        }

        Dispose();
        _failed = true;
        return false;
    }

    /// <summary>Summe aller Instanzen dieser Karte (Namen wie "luid_0x00000000_0x0000D1B5_phys_0").</summary>
    private static ulong? SumFor(IntPtr counter, string luid)
    {
        uint size = 0;
        uint count = 0;
        if (PdhGetFormattedCounterArray(counter, PdhFmtLarge, ref size, ref count, IntPtr.Zero) != PdhMoreData || size == 0)
        {
            return null;
        }

        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArray(counter, PdhFmtLarge, ref size, ref count, buffer) != 0)
            {
                return null;
            }

            ulong sum = 0;
            var found = false;
            var itemSize = IntPtr.Size + 16; // Name-Zeiger + PDH_FMT_COUNTERVALUE (Status, Füllbytes, 8-Byte-Wert)
            for (var i = 0; i < count; i++)
            {
                var item = buffer + (i * itemSize);
                var name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item));
                if (name is null || !name.Contains(luid, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var value = Marshal.ReadInt64(item + IntPtr.Size + 8);
                sum += (ulong)Math.Max(0, value);
                found = true;
            }

            return found ? sum : null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhOpenQueryW")]
    private static extern int PdhOpenQuery(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhAddEnglishCounterW")]
    private static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern int PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, EntryPoint = "PdhGetFormattedCounterArrayW")]
    private static extern int PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint bufferSize, ref uint itemCount, IntPtr items);

    [DllImport("pdh.dll")]
    private static extern int PdhCloseQuery(IntPtr query);
}
