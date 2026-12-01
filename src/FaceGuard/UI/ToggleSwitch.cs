using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace FaceGuard.UI;

/// <summary>
/// A rounded pill toggle switch control for WinForms.
/// </summary>
public sealed class ToggleSwitch : Control
{
    private bool _checked;
    private bool _suppressCheckedChanged;

    public ToggleSwitch()
    {
        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.UserPaint |
            ControlStyles.Selectable,
            true);

        Size = new Size(56, 28);
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.CheckButton;
    }

    [DefaultValue(false)]
    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value)
            {
                return;
            }
            _checked = value;
            Invalidate();
            if (!_suppressCheckedChanged)
            {
                CheckedChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public Color OnTrackColor { get; set; } = Color.FromArgb(34, 197, 94);
    public Color OffTrackColor { get; set; } = Color.FromArgb(75, 85, 99);
    public Color ThumbColor { get; set; } = Color.White;

    public event EventHandler? CheckedChanged;

    public void SetCheckedSilently(bool value)
    {
        if (_checked == value)
        {
            return;
        }
        _suppressCheckedChanged = true;
        try
        {
            _checked = value;
            Invalidate();
        }
        finally
        {
            _suppressCheckedChanged = false;
        }
    }

    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        Checked = !Checked;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Space or Keys.Enter)
        {
            e.Handled = true;
            Checked = !Checked;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        int trackHeight = Math.Max(18, Height - 4);
        int trackWidth = Math.Max(trackHeight + 16, Width - 4);
        var trackRect = new Rectangle(2, (Height - trackHeight) / 2, trackWidth, trackHeight);

        Color trackColor = !Enabled
            ? Color.FromArgb(55, 65, 81)
            : _checked ? OnTrackColor : OffTrackColor;

        using GraphicsPath path = CreatePillPath(trackRect);
        using var trackBrush = new SolidBrush(trackColor);
        g.FillPath(trackBrush, path);

        int thumbDiameter = trackHeight - 6;
        int thumbX = _checked
            ? trackRect.Right - thumbDiameter - 3
            : trackRect.Left + 3;
        int thumbY = trackRect.Top + 3;

        using var thumbBrush = new SolidBrush(Enabled ? ThumbColor : Color.FromArgb(156, 163, 175));
        g.FillEllipse(thumbBrush, thumbX, thumbY, thumbDiameter, thumbDiameter);
    }

    private static GraphicsPath CreatePillPath(Rectangle rect)
    {
        int diameter = rect.Height;
        var path = new GraphicsPath();
        path.AddArc(rect.X, rect.Y, diameter, diameter, 90, 180);
        path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 180);
        path.CloseFigure();
        return path;
    }
}
