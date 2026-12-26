using System.Runtime.InteropServices;

namespace ClipStudio.App.Controls;

/// <summary>
/// Thin native GDI helpers for hot paint paths (scrolling): blitting cached bitmaps and filling tiny rounded
/// rectangles with GDI is many times faster than GDI+ paths/DrawImage, especially on software-rendered desktops.
/// All functions take raw HDCs.
/// </summary>
internal static class FastGdi
{
    public const int SRCCOPY = 0x00CC0020;

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BitBlt(IntPtr hdcDest, int x, int y, int w, int h, IntPtr hdcSrc, int x1, int y1, int rop);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateSolidBrush(int colorRef);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr GetStockObject(int index);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RoundRect(IntPtr hdc, int left, int top, int right, int bottom, int width, int height);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FillRect(IntPtr hdc, ref RECT rect, IntPtr brush);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    private static readonly IntPtr NullPen = GetStockObject(8);

    private static int ColorRef(Color c) => c.R | (c.G << 8) | (c.B << 16);

    /// <summary>Copies the whole source bitmap into the destination HDC at (x, y).</summary>
    public static bool Blit(IntPtr hdcDest, int x, int y, int w, int h, IntPtr hdcSrc) =>
        BitBlt(hdcDest, x, y, w, h, hdcSrc, 0, 0, SRCCOPY);

    public static void Fill(IntPtr hdc, int x, int y, int w, int h, Color color)
    {
        if (w <= 0 || h <= 0) return;
        var brush = CreateSolidBrush(ColorRef(color));
        try
        {
            var r = new RECT { Left = x, Top = y, Right = x + w, Bottom = y + h };
            FillRect(hdc, ref r, brush);
        }
        finally { DeleteObject(brush); }
    }

    public static void FillRound(IntPtr hdc, Rectangle rect, Color color, int radius)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return;
        var brush = CreateSolidBrush(ColorRef(color));
        var oldBrush = SelectObject(hdc, brush);
        var oldPen = SelectObject(hdc, NullPen);
        try
        {
            RoundRect(hdc, rect.Left, rect.Top, rect.Right, rect.Bottom, Math.Min(rect.Width, radius * 2), Math.Min(rect.Height, radius * 2));
        }
        finally
        {
            SelectObject(hdc, oldPen);
            SelectObject(hdc, oldBrush);
            DeleteObject(brush);
        }
    }

    /// <summary>Creates a memory DC with the given GDI bitmap selected (for BitBlt sources).</summary>
    public static IntPtr CreateBitmapDc(IntPtr hBitmap, out IntPtr oldObject)
    {
        IntPtr screen = GetDC(IntPtr.Zero);
        IntPtr hdc = CreateCompatibleDC(screen);
        ReleaseDC(IntPtr.Zero, screen);
        oldObject = SelectObject(hdc, hBitmap);
        return hdc;
    }

    public static void FreeBitmapDc(IntPtr hdc, IntPtr hBitmap, IntPtr oldObject)
    {
        if (hdc != IntPtr.Zero)
        {
            try { SelectObject(hdc, oldObject); } catch { /* ignore */ }
            try { DeleteDC(hdc); } catch { /* ignore */ }
        }
        if (hBitmap != IntPtr.Zero)
        {
            try { DeleteObject(hBitmap); } catch { /* ignore */ }
        }
    }
}

/// <summary>
/// Owns a GDI bitmap (converted from a rendered GDI+ <see cref="Bitmap"/>) and its memory DC, so hot paint paths
/// can <c>BitBlt</c> it directly instead of running GDI+ scaling/paths on every frame.
/// </summary>
internal sealed class GdiBitmap : IDisposable
{
    public int Width { get; }
    public int Height { get; }
    private IntPtr _hdc, _hBitmap, _oldObject;

    public GdiBitmap(Bitmap bitmap)
    {
        Width = bitmap.Width;
        Height = bitmap.Height;
        _hBitmap = bitmap.GetHbitmap();
        _hdc = FastGdi.CreateBitmapDc(_hBitmap, out _oldObject);
    }

    public IntPtr Hdc => _hdc;

    public void Dispose()
    {
        if (_hdc == IntPtr.Zero && _hBitmap == IntPtr.Zero) return;
        FastGdi.FreeBitmapDc(_hdc, _hBitmap, _oldObject);
        _hdc = IntPtr.Zero;
        _hBitmap = IntPtr.Zero;
        _oldObject = IntPtr.Zero;
    }
}
