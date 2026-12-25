using System.Runtime.InteropServices;

namespace ClipStudio.Core;

/// <summary>
/// Zählt Monitore in derselben Reihenfolge auf, die FFmpegs ddagrab als output_idx verwendet
/// (DXGI-Adapter aufsteigend, Outputs aufsteigend, nur am Desktop angehängte Ausgänge).
/// Der Hauptmonitor (Linke obere Ecke 0,0) wird als "Main Monitor" bezeichnet, weitere als "Monitor 2, 3, ...".
/// </summary>
public static class DxgiMonitorEnumerator
{
    public static List<MonitorInfo> GetMonitors()
    {
        var raw = new List<(int Index, string Device, int Left, int Top, int Width, int Height)>();
        try
        {
            var iid = typeof(IDXGIFactory1).GUID;
            int hr = CreateDXGIFactory1(ref iid, out IntPtr factoryPtr);
            if (hr == 0 && factoryPtr != IntPtr.Zero)
            {
                IDXGIFactory1? factory = null;
                try
                {
                    factory = (IDXGIFactory1)Marshal.GetObjectForIUnknown(factoryPtr);
                    int outputIndex = 0;
                    for (uint a = 0; a < 16; a++)
                    {
                        int ahr = factory.EnumAdapters1(a, out IDXGIAdapter1? adapter);
                        if (ahr != 0 || adapter == null) break;
                        try
                        {
                            for (uint o = 0; o < 16; o++)
                            {
                                int ohr = adapter.EnumOutputs(o, out IDXGIOutput? output);
                                if (ohr != 0 || output == null) break;
                                IntPtr descPtr = IntPtr.Zero;
                                try
                                {
                                    // DXGI_OUTPUT_DESC manuell lesen (vermeidet Marshaling-Probleme mit WCHAR[32]):
                                    // 0..63 DeviceName, 64..79 RECT, 80 AttachedToDesktop, 84 Rotation, 88 HMONITOR.
                                    descPtr = Marshal.AllocHGlobal(128);
                                    for (int z = 0; z < 128; z++) Marshal.WriteByte(descPtr, z, 0);
                                    if (output.GetDesc(descPtr) == 0)
                                    {
                                        string device = Marshal.PtrToStringUni(descPtr, 32) ?? string.Empty;
                                        device = device.TrimEnd('\0');
                                        int left = Marshal.ReadInt32(descPtr, 64);
                                        int top = Marshal.ReadInt32(descPtr, 68);
                                        int right = Marshal.ReadInt32(descPtr, 72);
                                        int bottom = Marshal.ReadInt32(descPtr, 76);
                                        int attached = Marshal.ReadInt32(descPtr, 80);
                                        int w = right - left;
                                        int h = bottom - top;
                                        if (attached != 0 && w > 0 && h > 0)
                                        {
                                            raw.Add((outputIndex, device, left, top, w, h));
                                            outputIndex++;
                                        }
                                    }
                                }
                                finally
                                {
                                    if (descPtr != IntPtr.Zero) Marshal.FreeHGlobal(descPtr);
                                    try { Marshal.ReleaseComObject(output); } catch { /* egal */ }
                                }
                            }
                        }
                        finally
                        {
                            try { Marshal.ReleaseComObject(adapter); } catch { /* egal */ }
                        }
                    }
                }
                finally
                {
                    if (factory != null) { try { Marshal.ReleaseComObject(factory); } catch { /* egal */ } }
                    Marshal.Release(factoryPtr);
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("DXGI monitor enumeration failed – falling back to the primary monitor", ex);
        }

        if (raw.Count == 0)
        {
            int w = Math.Max(640, GetSystemMetrics(0));
            int h = Math.Max(480, GetSystemMetrics(1));
            raw.Add((0, "Primary", 0, 0, w, h));
        }

        var sorted = raw.OrderByDescending(r => r.Left == 0 && r.Top == 0).ThenBy(r => r.Index).ToList();
        var result = new List<MonitorInfo>();
        int monitorNumber = 2;
        foreach (var r in sorted)
        {
            bool primary = r.Left == 0 && r.Top == 0;
            string label = primary ? "Main Monitor" : $"Monitor {monitorNumber++}";
            result.Add(new MonitorInfo
            {
                Index = r.Index,
                Name = r.Device,
                Label = label,
                Width = r.Width,
                Height = r.Height,
                Left = r.Left,
                Top = r.Top,
                IsPrimary = primary
            });
        }
        return result;
    }

    [DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr ppFactory);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIFactory1
    {
        [PreserveSig] int SetPrivateData(ref Guid name, uint dataSize, IntPtr pData);
        [PreserveSig] int SetPrivateDataInterface(ref Guid name, IntPtr pUnknown);
        [PreserveSig] int GetPrivateData(ref Guid name, ref uint dataSize, IntPtr pData);
        [PreserveSig] int GetParent(ref Guid riid, out IntPtr ppParent);
        [PreserveSig] int EnumAdapters(uint adapter, out IntPtr ppAdapter);
        [PreserveSig] int MakeWindowAssociation(IntPtr windowHandle, uint flags);
        [PreserveSig] int GetWindowAssociation(out IntPtr windowHandle);
        [PreserveSig] int CreateSwapChain(IntPtr device, IntPtr desc, out IntPtr swapChain);
        [PreserveSig] int CreateSoftwareAdapter(IntPtr module, out IntPtr adapter);
        [PreserveSig] int EnumAdapters1(uint adapter, out IDXGIAdapter1? ppAdapter);
    }

    [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIAdapter1
    {
        [PreserveSig] int SetPrivateData(ref Guid name, uint dataSize, IntPtr pData);
        [PreserveSig] int SetPrivateDataInterface(ref Guid name, IntPtr pUnknown);
        [PreserveSig] int GetPrivateData(ref Guid name, ref uint dataSize, IntPtr pData);
        [PreserveSig] int GetParent(ref Guid riid, out IntPtr ppParent);
        [PreserveSig] int EnumOutputs(uint output, out IDXGIOutput? ppOutput);
    }

    [ComImport, Guid("ae02eedb-c735-4690-8d52-5a8dc20213aa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIOutput
    {
        [PreserveSig] int SetPrivateData(ref Guid name, uint dataSize, IntPtr pData);
        [PreserveSig] int SetPrivateDataInterface(ref Guid name, IntPtr pUnknown);
        [PreserveSig] int GetPrivateData(ref Guid name, ref uint dataSize, IntPtr pData);
        [PreserveSig] int GetParent(ref Guid riid, out IntPtr ppParent);
        [PreserveSig] int GetDesc(IntPtr pDesc);
    }
}
