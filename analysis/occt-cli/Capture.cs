using System.IO.Compression;

// Window capture without System.Drawing: PrintWindow into a 32-bit DIB, then a small PNG
// encoder (zlib from the runtime, CRC32 by hand). The image is written opaque.
internal static unsafe class Capture
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant;
    }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct BITMAPINFO { public BITMAPINFOHEADER bmiHeader; public uint bmiColors; }

    internal static void Window(IntPtr hwnd, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        SetProcessDPIAware();
        GetWindowRect(hwnd, out var r);
        int w = Math.Max(1, r.Right - r.Left), h = Math.Max(1, r.Bottom - r.Top);
        var hdc = CreateCompatibleDC(IntPtr.Zero);
        var bmi = new BITMAPINFO { bmiHeader = new BITMAPINFOHEADER { biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 } };
        var bmp = CreateDIBSection(hdc, ref bmi, 0, out var bits, IntPtr.Zero, 0);
        var old = SelectObject(hdc, bmp);
        try
        {
            PrintWindow(hwnd, hdc, 2);   // PW_RENDERFULLCONTENT: the whole window as composed
            SavePng(path, w, h, (byte*)bits);
        }
        finally { SelectObject(hdc, old); DeleteObject(bmp); DeleteDC(hdc); }
    }

    // 8-bit RGBA, one filter byte (0 = none) per scanline, zlib-compressed IDAT.
    static void SavePng(string path, int w, int h, byte* bgra)
    {
        var raw = new byte[(w * 4 + 1) * h];
        for (int y = 0; y < h; y++)
        {
            raw[y * (w * 4 + 1)] = 0;
            byte* src = bgra + (long)y * w * 4;
            int o = y * (w * 4 + 1) + 1;
            for (int x = 0; x < w; x++)
            {
                raw[o++] = src[2]; raw[o++] = src[1]; raw[o++] = src[0]; raw[o++] = 0xFF;   // BGRA -> RGB, opaque
                src += 4;
            }
        }
        using var ms = new MemoryStream();
        var zlib = new byte[raw.Length + 64];
        using (var z = new ZLibStream(ms, CompressionLevel.Fastest, true)) z.Write(raw);
        zlib = ms.ToArray();
        using var f = File.Create(path);
        byte[] sig = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        f.Write(sig);
        f.Write(Chunk("IHDR", Big(w), Big(h), new[] { (byte)8, (byte)6, (byte)0, (byte)0, (byte)0 }));
        f.Write(Chunk("IDAT", zlib));
        f.Write(Chunk("IEND"));
    }

    static byte[] Big(int v) => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };

    static byte[] Chunk(string type, params byte[][] parts)
    {
        int len = 0; foreach (var p in parts) len += p.Length;
        var c = new byte[len + 12];
        c[0] = (byte)(len >> 24); c[1] = (byte)(len >> 16); c[2] = (byte)(len >> 8); c[3] = (byte)len;
        for (int i = 0; i < 4; i++) c[4 + i] = (byte)type[i];
        int o = 8; foreach (var p in parts) { p.CopyTo(c, o); o += p.Length; }
        uint crc = Crc(c, 4, len + 4);
        c[len + 8] = (byte)(crc >> 24); c[len + 9] = (byte)(crc >> 16); c[len + 10] = (byte)(crc >> 8); c[len + 11] = (byte)crc;
        return c;
    }

    static readonly uint[] Table = Build();
    static uint[] Build()
    {
        var t = new uint[256];
        for (uint n = 0; n < 256; n++) { uint c = n; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1; t[n] = c; }
        return t;
    }
    static uint Crc(byte[] b, int o, int n)
    {
        uint c = 0xFFFFFFFFu;
        for (int i = o; i < o + n; i++) c = Table[(c ^ b[i]) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }
}
