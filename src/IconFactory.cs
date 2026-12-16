using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

// Desenha o icone da bandeja em codigo (sem asset externo) e monta um .ico
// multi-tamanho. Fantasma = "phantom touches"; badge verde = bloqueando,
// ambar = observacao.
public static class IconFactory
{
    static readonly int[] Sizes = { 16, 20, 24, 32, 48 };

    public static Icon Load(string icoPath, bool active, int size)
    {
        try
        {
            File.WriteAllBytes(icoPath, BuildIco(active));
            return new Icon(icoPath, size, size);
        }
        catch
        {
            return SystemIcons.Application;
        }
    }

    public static Bitmap Render(int s, bool active)
    {
        var bmp = new Bitmap(s, s, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);

            // fundo: quadrado arredondado com gradiente
            using (var bg = Round(0.02f * s, 0.02f * s, s - 0.04f * s, s - 0.04f * s, 0.24f * s))
            using (var brush = new LinearGradientBrush(
                new PointF(0, 0), new PointF(0, s),
                Color.FromArgb(255, 30, 42, 62), Color.FromArgb(255, 10, 16, 28)))
            {
                g.FillPath(brush, bg);
                using (var pen = new Pen(Color.FromArgb(80, 150, 174, 205), Math.Max(1f, 0.030f * s)))
                    g.DrawPath(pen, bg);
            }

            // fantasma: cupula + lados retos + barra ondulada
            float cx = 0.5f * s, rb = 0.195f * s, top = 0.235f * s, bottom = 0.720f * s;
            float x0 = cx - rb, x1 = cx + rb, hump = 0.115f * s;
            using (var path = new GraphicsPath())
            {
                path.StartFigure();
                path.AddArc(x0, top, 2 * rb, 2 * rb, 180, 180);
                path.AddLine(x1, top + rb, x1, bottom);
                float w = 2 * rb / 3f;
                for (int i = 2; i >= 0; i--)
                {
                    float xr = x0 + (i + 1) * w, xl = x0 + i * w;
                    path.AddBezier(xr, bottom,
                        xr - w * 0.18f, bottom + hump,
                        xl + w * 0.18f, bottom + hump,
                        xl, bottom);
                }
                path.AddLine(x0, bottom, x0, top + rb);
                path.CloseFigure();

                using (var fill = new LinearGradientBrush(
                    new RectangleF(0, top, s, bottom + hump - top),
                    Color.FromArgb(255, 252, 253, 255), Color.FromArgb(255, 198, 214, 234), 90f))
                    g.FillPath(fill, path);
            }

            // olhos (em 16 px, retangulos de 1 px ficam mais nitidos)
            using (var eye = new SolidBrush(Color.FromArgb(255, 23, 34, 54)))
            {
                if (s >= 20)
                {
                    float ew = 0.068f * s, eh = 0.094f * s, ey = 0.395f * s;
                    g.FillEllipse(eye, cx - 0.100f * s - ew / 2, ey, ew, eh);
                    g.FillEllipse(eye, cx + 0.100f * s - ew / 2, ey, ew, eh);
                }
                else
                {
                    float ew = Math.Max(1f, 0.085f * s), eh = Math.Max(1f, 0.125f * s);
                    g.FillRectangle(eye, cx - 0.150f * s, 0.400f * s, ew, eh);
                    g.FillRectangle(eye, cx + 0.065f * s, 0.400f * s, ew, eh);
                }
            }

            // badge de estado
            Color dot = active ? Color.FromArgb(255, 34, 197, 94) : Color.FromArgb(255, 245, 158, 11);
            float r = 0.135f * s, dx = 0.790f * s, dy = 0.790f * s;
            using (var ring = new SolidBrush(Color.FromArgb(255, 13, 20, 33)))
                g.FillEllipse(ring, dx - r - 0.032f * s, dy - r - 0.032f * s, 2 * (r + 0.032f * s), 2 * (r + 0.032f * s));
            using (var fill = new SolidBrush(dot))
                g.FillEllipse(fill, dx - r, dy - r, 2 * r, 2 * r);
        }
        return bmp;
    }

    static GraphicsPath Round(float x, float y, float w, float h, float r)
    {
        var p = new GraphicsPath();
        float d = r * 2;
        p.AddArc(x, y, d, d, 180, 90);
        p.AddArc(x + w - d, y, d, d, 270, 90);
        p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static byte[] BuildIco(bool active)
    {
        var images = new List<byte[]>();
        foreach (int s in Sizes)
        {
            using (var bmp = Render(s, active)) images.Add(Dib(bmp));
        }
        using (var ms = new MemoryStream())
        using (var bw = new BinaryWriter(ms))
        {
            bw.Write((ushort)0); bw.Write((ushort)1); bw.Write((ushort)Sizes.Length);
            int offset = 6 + 16 * Sizes.Length;
            for (int i = 0; i < Sizes.Length; i++)
            {
                int s = Sizes[i];
                bw.Write((byte)(s >= 256 ? 0 : s));
                bw.Write((byte)(s >= 256 ? 0 : s));
                bw.Write((byte)0); bw.Write((byte)0);
                bw.Write((ushort)1); bw.Write((ushort)32);
                bw.Write((uint)images[i].Length);
                bw.Write((uint)offset);
                offset += images[i].Length;
            }
            foreach (var img in images) bw.Write(img);
            return ms.ToArray();
        }
    }

    // Imagem no formato DIB (BITMAPINFOHEADER + pixels BGRA + mascara AND)
    static byte[] Dib(Bitmap bmp)
    {
        int w = bmp.Width, h = bmp.Height;
        int stride = w * 4;
        int maskStride = ((w + 31) / 32) * 4;
        int size = 40 + stride * h + maskStride * h;

        var data = new byte[size];
        var bw = new BinaryWriter(new MemoryStream(data));
        bw.Write(40); bw.Write(w); bw.Write(h * 2); bw.Write((ushort)1); bw.Write((ushort)32);
        bw.Write(0); bw.Write(stride * h); bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0);

        var rect = new Rectangle(0, 0, w, h);
        BitmapData bd = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var row = new byte[stride];
            for (int y = h - 1; y >= 0; y--)
            {
                IntPtr src = new IntPtr(bd.Scan0.ToInt64() + y * bd.Stride);
                System.Runtime.InteropServices.Marshal.Copy(src, row, 0, stride);
                bw.Write(row);
            }
        }
        finally { bmp.UnlockBits(bd); }

        // mascara: 0 = opaco (o canal alfa ja cuida da transparencia)
        bw.Write(new byte[maskStride * h]);
        bw.Flush();
        return data;
    }
}
