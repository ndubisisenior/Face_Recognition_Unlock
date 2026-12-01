using System.Drawing.Drawing2D;

namespace FaceGuard.UI;

internal static class TrayIconFactory
{
    public static Icon CreateAppIcon(Color accentColor)
    {
        using var bmp = new Bitmap(32, 32);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var bgBrush = new SolidBrush(Color.FromArgb(24, 30, 42));
            g.FillEllipse(bgBrush, 1, 1, 30, 30);

            using var ringPen = new Pen(accentColor, 2.5f);
            g.DrawEllipse(ringPen, 3, 3, 26, 26);

            using var facePen = new Pen(Color.White, 2f);
            g.DrawEllipse(facePen, 11, 8, 10, 10);
            g.DrawArc(facePen, 8, 18, 16, 10, 195, 150);
        }

        IntPtr hIcon = bmp.GetHicon();
        return (Icon)Icon.FromHandle(hIcon).Clone();
    }
}
