using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class CounterStyle {
    public static readonly Color Canvas = Color.FromArgb(14, 20, 17);
    public static readonly Color Surface = Color.FromArgb(24, 33, 28);
    public static readonly Color Raised = Color.FromArgb(32, 43, 36);
    public static readonly Color Line = Color.FromArgb(50, 64, 54);
    public static readonly Color Text = Color.FromArgb(244, 240, 228);
    public static readonly Color Muted = Color.FromArgb(176, 187, 177);
    public static readonly Color Gold = Color.FromArgb(239, 204, 137);
    public static readonly Color Green = Color.FromArgb(161, 212, 168);
    public static readonly Color Red = Color.FromArgb(243, 167, 152);
    public static readonly Font Body = new Font("Segoe UI", 10F);
    public static readonly Font Small = new Font("Segoe UI", 9F);
    public static readonly Font Strong = new Font("Segoe UI Semibold", 10F);
    public static readonly Font Wordmark = new Font("Segoe UI Semibold", 25F);
    public static readonly Font Heading = new Font("Segoe UI Semibold", 17F);
    public static readonly Font Metric = new Font("Segoe UI Semibold", 24F);
    public static readonly Image Mark = LoadMark();

    private static Image LoadMark() {
        using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("BrandMark"))
        using (var source = Image.FromStream(stream)) return new Bitmap(source);
    }

    public static Color Result(string value) {
        return value == "Vitória" ? Green : value == "Derrota" ? Red :
            value == "Em andamento" ? Gold : Muted;
    }

    public static Label Label(string text, Font font, Color color) {
        return new Label {
            Text = text, Font = font, ForeColor = color, BackColor = Color.Transparent,
            AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding()
        };
    }

    public static void StyleButton(ButtonBase control) {
        control.FlatStyle = FlatStyle.Flat;
        control.FlatAppearance.BorderColor = Line;
        control.FlatAppearance.MouseOverBackColor = Raised;
        control.FlatAppearance.MouseDownBackColor = Line;
        control.BackColor = Surface;
        control.ForeColor = Text;
        control.Font = Strong;
        control.UseVisualStyleBackColor = false;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    public static void StyleTitleBar(IntPtr window) {
        int caption = ColorTranslator.ToWin32(Canvas);
        int text = ColorTranslator.ToWin32(Text);
        DwmSetWindowAttribute(window, 35, ref caption, sizeof(int));
        DwmSetWindowAttribute(window, 36, ref text, sizeof(int));
    }
}

internal sealed class CounterCard : Panel {
    private readonly bool featured;

    public CounterCard(bool featured) {
        this.featured = featured;
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = CounterStyle.Surface;
    }

    protected override void OnPaintBackground(PaintEventArgs args) {
        if (!featured || ClientSize.Width < 2 || ClientSize.Height < 2) {
            base.OnPaintBackground(args);
            return;
        }
        using (var wash = new LinearGradientBrush(ClientRectangle,
            Color.FromArgb(43, 58, 45), Color.FromArgb(23, 35, 28), 17F)) {
            args.Graphics.FillRectangle(wash, ClientRectangle);
        }
        args.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var ring = new Pen(Color.FromArgb(49, CounterStyle.Gold))) {
            for (int radius = 38; radius <= 68; radius += 15)
                args.Graphics.DrawEllipse(ring, Width - 22 - radius, Height / 2 - radius, radius * 2, radius * 2);
        }
    }

    protected override void OnPaint(PaintEventArgs args) {
        base.OnPaint(args);
        if (Width < 2 || Height < 2) return;
        using (var border = new Pen(CounterStyle.Line))
            args.Graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
    }
}
