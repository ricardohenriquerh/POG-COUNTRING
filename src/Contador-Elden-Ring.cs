using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Linq;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Diagnostics;
using System.Windows.Forms;
using Microsoft.VisualBasic.FileIO;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

[assembly: AssemblyTitle(Program.ProductName)]
[assembly: AssemblyProduct(Program.ProductName)]
[assembly: AssemblyDescription(Program.ProductName + " · Contador de tentativas de chefes do Elden Ring")]

internal static class EldenTela {
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr wnd, StringBuilder title, int capacity);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr wnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr wnd, ref Point point);
    [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

    public static void SetDpi() {
        try { SetThreadDpiAwarenessContext(new IntPtr(-4)); }
        catch (EntryPointNotFoundException) { SetProcessDPIAware(); }
    }

    public static Bitmap Capture(out Rectangle gameBounds) {
        gameBounds = Rectangle.Empty;
        IntPtr window = GetForegroundWindow();
        if (window == IntPtr.Zero) return null;
        var title = new StringBuilder(128);
        GetWindowText(window, title, title.Capacity);
        string name = title.ToString();
        if (name != "ELDEN RING" && name != "ELDEN RING\u2122") return null;

        Point origin = new Point();
        Rect client;
        if (!GetClientRect(window, out client) || !ClientToScreen(window, ref origin)) return null;
        int width = client.Right;
        int height = client.Bottom;
        if (width < 640 || height < 360 || width > 16000 || height > 10000) return null;

        // Keep the 16:9 play area when the game adds letterboxing.
        int renderWidth = Math.Min(width, height * 16 / 9);
        int renderHeight = Math.Min(height, width * 9 / 16);
        gameBounds = new Rectangle(origin.X + (width - renderWidth) / 2,
            origin.Y + (height - renderHeight) / 2, renderWidth, renderHeight);
        var frame = new Bitmap(renderWidth, renderHeight, PixelFormat.Format24bppRgb);
        try {
            using (Graphics g = Graphics.FromImage(frame)) {
                g.CopyFromScreen(gameBounds.Location, System.Drawing.Point.Empty, frame.Size);
            }
            if (GetForegroundWindow() == window) return frame;
            frame.Dispose();
            return null;
        }
        catch {
            frame.Dispose();
            throw;
        }
    }

    public static Bitmap Crop(Bitmap frame, Rectangle area, int maxDimension = int.MaxValue) {
        area.Intersect(new Rectangle(0, 0, frame.Width, frame.Height));
        double scale = Math.Min(2.0, (double)Math.Min(maxDimension, OcrEngine.MaxImageDimension) /
            Math.Max(area.Width, area.Height));
        var crop = new Bitmap((int)(area.Width * scale), (int)(area.Height * scale), PixelFormat.Format24bppRgb);
        using (Graphics g = Graphics.FromImage(crop)) {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(frame, new Rectangle(0, 0, crop.Width, crop.Height), area, GraphicsUnit.Pixel);
        }
        return crop;
    }

    public sealed class Bar {
        public int X, Y, Width, Rows;
    }

    public static List<Bar> FindBars(Bitmap frame, BossHud anchor = null) {
        int w = frame.Width, h = frame.Height;
        var region = new Rectangle(0, (int)(h * .77), w, (int)(h * .22));
        BitmapData data = frame.LockBits(region, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        var bars = new List<Bar>();
        try {
            byte[] row = new byte[Math.Abs(data.Stride)];
            Bar active = null;
            int minimum = Math.Max(35, (int)(w * .08));
            int gapLimit = Math.Max(2, w / 450);
            for (int y = 0; y < region.Height; y++) {
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                int bestX = -1, bestWidth = 0, runStart = -1, lastRed = -1;
                for (int x = (int)(w * .10); x < w * .94; x++) {
                    int offset = x * 3;
                    int b = row[offset], g = row[offset + 1], r = row[offset + 2];
                    if (r >= 56 && r - g >= 22 && r - b >= 19 && r >= g * 1.40 && r >= b * 1.33) {
                        if (runStart < 0) runStart = x;
                        lastRed = x;
                    }
                    if (runStart < 0 || (x - lastRed <= gapLimit && x + 1 < (int)Math.Ceiling(w * .94)))
                        continue;
                    int length = lastRed - runStart + 1;
                    bool tracked = anchor != null && anchor.Matches(runStart, y + region.Top, frame.Size);
                    if (runStart >= w * .12 && runStart <= w * .36 && length > bestWidth &&
                        (length >= minimum || (tracked && length >= w * .022))) {
                        bestX = runStart;
                        bestWidth = length;
                    }
                    runStart = -1;
                }
                if (bestX >= 0 && active != null &&
                    Math.Abs(bestX - active.X) <= gapLimit &&
                    Math.Abs(bestWidth - active.Width) <= Math.Max(10, w / 80)) {
                    active.Rows++;
                } else {
                    AddBar(bars, active, h);
                    active = bestX < 0 ? null : new Bar {
                        X = bestX, Y = y + region.Top, Width = bestWidth, Rows = 1
                    };
                }
            }
            AddBar(bars, active, h);
        }
        finally { frame.UnlockBits(data); }
        bars.Sort((a, b) => b.Width.CompareTo(a.Width));
        return bars;
    }

    private static void AddBar(List<Bar> bars, Bar bar, int height) {
        if (bar != null && bar.Rows >= Math.Max(2, height / 650)
            && bar.Rows <= Math.Max(12, height / 72)) bars.Add(bar);
    }

    public static bool IsolateBannerText(Bitmap image, bool golden) {
        var area = new Rectangle(0, 0, image.Width, image.Height);
        var data = image.LockBits(area, ImageLockMode.ReadWrite, PixelFormat.Format24bppRgb);
        int count = 0;
        try {
            var row = new byte[Math.Abs(data.Stride)];
            for (int y = 0; y < area.Height; y++) {
                var address = IntPtr.Add(data.Scan0, y * data.Stride);
                Marshal.Copy(address, row, 0, row.Length);
                for (int x = 0; x < area.Width * 3; x += 3) {
                    int b = row[x], g = row[x + 1], r = row[x + 2];
                    bool ink = golden
                        ? r >= 58 && g >= 46 && r >= g && r - g <= 60 && g - b >= 16 && r - b >= 23
                        : r >= 32 && r - g >= 19 && r - b >= 15 && r >= g * 1.65 && r >= b * 1.40;
                    row[x] = row[x + 1] = row[x + 2] = ink ? (byte)0 : (byte)255;
                    if (ink) count++;
                }
                Marshal.Copy(row, 0, address, row.Length);
            }
        } finally { image.UnlockBits(data); }
        return count >= area.Width * area.Height * .001 && count <= area.Width * area.Height * .25;
    }
}

internal sealed class BossHud {
    public readonly string Name;
    public readonly double HealthWidth;
    private readonly double x, y;

    public BossHud(string name, EldenTela.Bar bar, System.Drawing.Size size) {
        Name = name;
        x = (double)bar.X / size.Width;
        y = (double)bar.Y / size.Height;
        HealthWidth = (double)bar.Width / size.Width;
    }

    public bool Matches(int barX, int barY, System.Drawing.Size size) {
        return Math.Abs(x - (double)barX / size.Width) <= .014 &&
            Math.Abs(y - (double)barY / size.Height) <= .011;
    }
}

internal sealed class HudReader {
    private readonly OcrEngine engine = OcrEngine.TryCreateFromUserProfileLanguages()
        ?? OcrEngine.AvailableRecognizerLanguages.Select(OcrEngine.TryCreateFromLanguage).FirstOrDefault();

    public HudReader() {
        if (engine == null) throw new InvalidOperationException("O Windows precisa de um idioma de OCR instalado.");
    }

    private static T ReadOperation<T>(IAsyncOperation<T> operation) {
        try {
            var elapsed = Stopwatch.StartNew();
            while (operation.Status == AsyncStatus.Started) {
                if (elapsed.ElapsedMilliseconds >= 2000) {
                    operation.Cancel();
                    throw new TimeoutException("O reconhecimento de texto demorou mais do que o esperado.");
                }
                Thread.Sleep(3);
            }
            return operation.GetResults();
        } finally {
            if (operation.Status != AsyncStatus.Started) operation.Close();
        }
    }

    private OcrResult ReadText(Bitmap image) {
        using (var memory = new MemoryStream())
        using (var stream = new InMemoryRandomAccessStream()) {
            image.Save(memory, ImageFormat.Bmp);
            using (var writer = new DataWriter(stream)) {
                writer.WriteBytes(memory.ToArray());
                ReadOperation(writer.StoreAsync());
                writer.DetachStream();
            }
            stream.Seek(0);
            var decoder = ReadOperation(BitmapDecoder.CreateAsync(stream));
            using (var bitmap = ReadOperation(decoder.GetSoftwareBitmapAsync())) {
                return ReadOperation(engine.RecognizeAsync(bitmap));
            }
        }
    }

    public static string Key(string text) {
        return Regex.Replace((text ?? "").ToLowerInvariant().Normalize(NormalizationForm.FormD), "[^a-z0-9]", "");
    }

    public static string Classify(string text) {
        string key = Key(text);
        if (Regex.IsMatch(key, "vo[ce]e?m[oa]rr[ec][uv]|you(?:died|dled|dieo)")) return "Derrota";
        if (Regex.IsMatch(key, "(?:inimigo|semideus|deus|lenda|chefe)(?:derrubad[oa]|abatid[oa]|derrotad[oa]|eliminad[oa]|mort[oa])"
            + "|(?:enemy|greatenemy|demigod|god|legend|boss)(?:felled|slain)|(?:vitoria|victory)(?:alcancada|achieved)|adversarioderrotado"))
            return "Vitória";
        return null;
    }

    public string GetOutcome(Bitmap frame, bool checkGold = true) {
        int left = (int)(frame.Width * .12);
        var area = new Rectangle(left, (int)(frame.Height * .37), frame.Width - left * 2, (int)(frame.Height * .27));
        using (var crop = EldenTela.Crop(frame, area, 1700)) {
            string result = Classify(ReadText(crop).Text);
            if (result != null) return result;
        }
        using (var crop = EldenTela.Crop(frame, area, 1700)) {
            if (EldenTela.IsolateBannerText(crop, false) && Classify(ReadText(crop).Text) == "Derrota")
                return "Derrota";
        }
        if (checkGold) {
            using (var crop = EldenTela.Crop(frame, area, 1700)) {
                if (EldenTela.IsolateBannerText(crop, true) && Classify(ReadText(crop).Text) == "Vitória")
                    return "Vitória";
            }
        }
        return null;
    }

    public BossHud GetBoss(Bitmap frame, IEnumerable<EldenTela.Bar> bars) {
        int height = Math.Max(20, (int)(frame.Height * .039));
        int margin = Math.Max(6, (int)(frame.Width * .008));
        foreach (var bar in bars.Take(3)) {
            int left = Math.Max(0, bar.X - margin);
            var area = new Rectangle(left, bar.Y - height, (int)(frame.Width * .50), height);
            using (var crop = EldenTela.Crop(frame, area)) {
                double scale = (double)crop.Width / area.Width;
                foreach (var line in ReadText(crop).Lines) {
                    if (line.Words.Count == 0) continue;
                    var first = line.Words[0].BoundingRect;
                    string name = Regex.Replace(line.Text, @"\s+\d+[.,]?\d*\s*$", "").Trim(' ', '|');
                    if (first.X <= margin * scale * 2.5 && first.Bottom >= crop.Height * .48 &&
                        name.Length >= 3 && name.Length <= 80 && Regex.Matches(name, @"\p{L}").Count >= 3 &&
                        Regex.IsMatch(name, @"^\p{L}.*\p{L}")) return new BossHud(name, bar, frame.Size);
                }
            }
        }
        return null;
    }
}

internal sealed class Attempt {
    private const string DateFormat = "yyyy-MM-dd HH:mm:ss zzz";
    public string Boss, Outcome;
    public int Number, Encounter;
    public DateTimeOffset Start;
    public DateTimeOffset? End;

    public string[] Fields() {
        return new[] {
            Boss, Number.ToString(CultureInfo.InvariantCulture),
            Start.ToString(DateFormat, CultureInfo.InvariantCulture),
            End.HasValue ? End.Value.ToString(DateFormat, CultureInfo.InvariantCulture) : "",
            Outcome, End.HasValue ? Math.Max(0, (int)(End.Value - Start).TotalSeconds).ToString(CultureInfo.InvariantCulture) : "",
            Encounter.ToString(CultureInfo.InvariantCulture)
        };
    }

    public static Attempt Parse(string[] fields) {
        return new Attempt {
            Boss = fields[0], Number = int.Parse(fields[1], CultureInfo.InvariantCulture),
            Start = DateTimeOffset.ParseExact(fields[2], DateFormat, CultureInfo.InvariantCulture),
            End = string.IsNullOrWhiteSpace(fields[3]) ? (DateTimeOffset?)null
                : DateTimeOffset.ParseExact(fields[3], DateFormat, CultureInfo.InvariantCulture),
            Outcome = fields[4], Encounter = fields.Length == 7 ? int.Parse(fields[6], CultureInfo.InvariantCulture) : 0
        };
    }
}

internal sealed class Tracker {
    private const string LegacyHeader = "Chefe;Tentativa;Inicio;Fim;Resultado;Duracao_s";
    private const string Header = LegacyHeader + ";Encontro";
    private readonly List<Attempt> history = new List<Attempt>();
    private string candidate;
    private DateTimeOffset candidateAt, lastBar, lastNamed, readyAt;
    private DateTimeOffset? missingSince;
    private double lastWidth;
    public readonly string Path;
    public Attempt Current { get; private set; }
    public Attempt Latest { get { return history.LastOrDefault(); } }
    public IEnumerable<Attempt> NewestFirst { get { return Enumerable.Reverse(history); } }
    public BossHud Anchor { get; private set; }
    public bool Dirty { get; private set; }
    public int Count { get { return history.Count; } }
    public event Action<Attempt> Changed;

    public Tracker(string path) {
        Path = path;
        if (!File.Exists(path)) return;
        using (var parser = new TextFieldParser(path)) {
            parser.SetDelimiters(";");
            var columns = parser.ReadFields();
            string header = columns == null ? "" : string.Join(";", columns);
            if (header != Header && header != LegacyHeader)
                throw new InvalidDataException("O cabeçalho do histórico foi alterado.");
            while (!parser.EndOfData) {
                var fields = parser.ReadFields();
                if (fields.Length != columns.Length) throw new InvalidDataException("Uma linha do histórico está incompleta.");
                var entry = Attempt.Parse(fields);
                if (header == LegacyHeader) {
                    var last = LastWithName(entry.Boss);
                    entry.Encounter = last == null ? 1 : last.Encounter + (last.Outcome == "Vitória" ? 1 : 0);
                }
                if (entry.Outcome == "Em andamento") {
                    entry.Outcome = "Inconclusiva";
                    Dirty = true;
                }
                history.Add(entry);
            }
        }
    }

    public bool NeedsName(DateTimeOffset now, bool anchorVisible) {
        return Current == null || !anchorVisible || missingSince.HasValue || now - lastNamed >= TimeSpan.FromSeconds(3);
    }

    public bool WaitingForResult(DateTimeOffset now) {
        return Current != null && now - lastBar >= TimeSpan.FromSeconds(2);
    }

    public void Observe(DateTimeOffset now, BossHud named, string outcome, double? matchedWidth) {
        if (Current == null) {
            if (now < readyAt || named == null || outcome != null) { candidate = null; return; }
            if (Confirm(named.Name, now)) Start(named, now);
            return;
        }
        if (outcome != null) {
            readyAt = now.AddSeconds(2.5);
            Finish(outcome, now);
            return;
        }

        if (!matchedWidth.HasValue && !missingSince.HasValue) missingSince = now;
        double gap = missingSince.HasValue ? (now - missingSince.Value).TotalSeconds : 0;
        if (named != null) {
            bool samePhase = SameName(named.Name, Anchor.Name);
            bool sameEncounter = SameName(named.Name, Current.Boss);
            bool healthReset = named.HealthWidth >= .39 && (gap >= 7 ||
                (gap >= 3 && named.HealthWidth - lastWidth >= .14));
            bool retry = (samePhase || sameEncounter) && healthReset;
            bool otherEncounter = !samePhase && !sameEncounter && !matchedWidth.HasValue && gap >= 5 && lastWidth > .15;
            if (retry || otherEncounter) {
                if (Confirm(named.Name, now)) {
                    DateTimeOffset restartedAt = candidateAt;
                    Finish("Inconclusiva", lastBar);
                    candidateAt = restartedAt;
                    Start(named, now);
                }
                return;
            }

            if (samePhase || (!matchedWidth.HasValue && Confirm(named.Name, now))) {
                Refresh(named, now);
                return;
            }
        }

        // Brief OCR failures are normal during combat. A red line alone cannot keep an attempt open.
        if (matchedWidth.HasValue && !missingSince.HasValue && now - lastNamed < TimeSpan.FromSeconds(8)) {
            lastBar = now;
            lastWidth = matchedWidth.Value;
        } else if ((now - lastBar).TotalSeconds >= (lastWidth <= .15 ? 42 : 14)) {
            Finish("Inconclusiva", lastBar);
        }
    }

    private bool Confirm(string boss, DateTimeOffset now) {
        if (candidate != null && SameName(boss, candidate) && (now - candidateAt).TotalSeconds <= 3) return true;
        candidate = boss;
        candidateAt = now;
        return false;
    }

    private static bool SameName(string first, string second) {
        string a = HudReader.Key(first);
        string b = HudReader.Key(second);
        if (a == b) return true;
        if (Math.Min(a.Length, b.Length) < 8 || Math.Abs(a.Length - b.Length) > 1) return false;
        if (a.Length > b.Length) { string swap = a; a = b; b = swap; }
        int i = 0;
        while (i < a.Length && a[i] == b[i]) i++;
        return a.Length == b.Length ? a.Substring(i + 1) == b.Substring(i + 1)
            : a.Substring(i) == b.Substring(i + 1);
    }

    private void Start(BossHud named, DateTimeOffset now) {
        var previous = LastWithName(named.Name);
        bool newEncounter = previous != null && previous.Outcome == "Vitória";
        Current = new Attempt {
            Boss = previous == null ? named.Name : previous.Boss,
            Encounter = previous == null ? 1 : previous.Encounter + (newEncounter ? 1 : 0),
            Number = previous == null || newEncounter ? 1 : previous.Number + 1,
            Start = candidateAt, Outcome = "Em andamento"
        };
        history.Add(Current);
        Refresh(named, now);
        Notify(Current);
    }

    private Attempt LastWithName(string boss) {
        return history.LastOrDefault(row => SameName(row.Boss, boss));
    }

    private void Refresh(BossHud named, DateTimeOffset now) {
        Anchor = named;
        lastWidth = named.HealthWidth;
        lastNamed = lastBar = now;
        missingSince = null;
        candidate = null;
    }

    public void Offscreen(DateTimeOffset now) {
        candidate = null;
        if (Current != null && now - lastBar >= TimeSpan.FromSeconds(35)) Finish("Inconclusiva", lastBar);
    }

    public void Finish(string outcome, DateTimeOffset end) {
        if (Current == null) return;
        var finished = Current;
        finished.End = end;
        finished.Outcome = outcome;
        Current = null;
        Anchor = null;
        missingSince = null;
        candidate = null;
        Notify(finished);
    }

    private void Notify(Attempt attempt) {
        Dirty = true;
        if (Changed != null) Changed(attempt);
    }

    private static string Escape(string field) {
        return "\"" + field.Replace("\"", "\"\"") + "\"";
    }

    public void Save() {
        if (!Dirty) return;
        string temp = Path + ".tmp";
        using (var writer = new StreamWriter(temp, false, new UTF8Encoding(true))) {
            writer.WriteLine(Header);
            foreach (var row in history) writer.WriteLine(string.Join(";", row.Fields().Select(Escape)));
        }
        if (File.Exists(Path)) File.Replace(temp, Path, null);
        else File.Move(temp, Path);
        Dirty = false;
    }
}

internal sealed class GameOverlay : Form {
    private const int Transparent = 0x20, ToolWindow = 0x80, Layered = 0x80000, NoActivate = 0x08000000;
    private readonly Font titleFont = new Font("Segoe UI", 12F, FontStyle.Bold);
    private readonly Font detailFont = new Font("Segoe UI", 10F);
    private string title = "", detail = "", result = "";
    private Color detailColor;

    public GameOverlay() {
        Text = Program.ProductName + " · Overlay";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = CounterStyle.Canvas;
        TopMost = true;
        Opacity = .92;
        DoubleBuffered = true;
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    protected override CreateParams CreateParams {
        get {
            CreateParams style = base.CreateParams;
            style.ExStyle |= Transparent | ToolWindow | Layered | NoActivate;
            return style;
        }
    }

    public void Present(Rectangle game, Attempt attempt, bool waiting) {
        int width = Math.Min(340, game.Width / 3);
        var nextBounds = new Rectangle(game.Right - width - 22, game.Top + 22, width, 80);
        if (Bounds != nextBounds) Bounds = nextBounds;

        string nextTitle = attempt != null ? attempt.Boss : Program.ProductName;
        string state = waiting ? "Aguardando desfecho" : attempt == null ? "Aguardando a barra de vida" : attempt.Outcome;
        string nextDetail = attempt == null ? "Elden Ring" :
            (attempt.Encounter > 1 ? "Encontro " + attempt.Encounter + "  ·  " : "") + "Tentativa " + attempt.Number;
        if (title != nextTitle || detail != nextDetail || result != state) {
            title = nextTitle;
            detail = nextDetail;
            result = state;
            detailColor = CounterStyle.Result(state);
            Invalidate();
        }
        if (!Visible) Show();
    }

    protected override void OnPaint(PaintEventArgs args) {
        base.OnPaint(args);
        using (var border = new Pen(CounterStyle.Line))
            args.Graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
        using (var accent = new SolidBrush(CounterStyle.Gold))
            args.Graphics.FillRectangle(accent, 0, 0, 3, Height);
        args.Graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        args.Graphics.DrawImage(CounterStyle.Mark, new Rectangle(13, 18, 44, 44));
        int left = Width >= 290 ? 67 : 62;
        const TextFormatFlags flags = TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine |
            TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(args.Graphics, title, titleFont, new Rectangle(left, 8, Width - left - 12, 23),
            CounterStyle.Text, flags);
        TextRenderer.DrawText(args.Graphics, detail, detailFont, new Rectangle(left, 33, Width - left - 12, 17),
            CounterStyle.Muted, flags);
        TextRenderer.DrawText(args.Graphics, result, detailFont, new Rectangle(left, 54, Width - left - 12, 17),
            detailColor, flags);
    }

    protected override void Dispose(bool disposing) {
        if (disposing) { titleFont.Dispose(); detailFont.Dispose(); }
        base.Dispose(disposing);
    }
}

internal sealed class MonitorWindow : Form {
    private readonly HudReader reader = new HudReader();
    private readonly Tracker tracker;
    private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    private readonly Label status = CounterStyle.Label("", CounterStyle.Small, CounterStyle.Muted);
    private readonly Label latestCaption = CounterStyle.Label("", CounterStyle.Small, CounterStyle.Gold);
    private readonly Label latestBoss = CounterStyle.Label("", CounterStyle.Heading, CounterStyle.Text);
    private readonly Label latestResult = CounterStyle.Label("", CounterStyle.Strong, CounterStyle.Gold);
    private readonly Label total = CounterStyle.Label("", CounterStyle.Metric, CounterStyle.Text);
    private readonly Label victories = CounterStyle.Label("", CounterStyle.Metric, CounterStyle.Green);
    private readonly Label emptyHistory = CounterStyle.Label(
        "As tentativas aparecem aqui quando a barra de vida de um chefe é detectada.", CounterStyle.Body, CounterStyle.Muted);
    private readonly DataGridView events = new DataGridView();
    private readonly Button open = new Button();
    private readonly CheckBox enableOverlay = new CheckBox();
    private readonly GameOverlay overlay = new GameOverlay();
    private DateTimeOffset lastFocus, nextOutcomeCheck, nextNameCheck;

    public MonitorWindow(string path) {
        tracker = new Tracker(path);
        Text = Program.ProductName;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Font = CounterStyle.Body;
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = CounterStyle.Canvas;
        ForeColor = CounterStyle.Text;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new System.Drawing.Size(870, 622);
        MinimumSize = new System.Drawing.Size(720, 520);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(26, 18, 26, 10), ColumnCount = 1, RowCount = 6 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 78));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 115));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 66));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
        status.Text = "Aguardando o Elden Ring em primeiro plano.";

        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = new Padding() };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160));
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var mark = new PictureBox {
            Image = CounterStyle.Mark, SizeMode = PictureBoxSizeMode.Zoom, Dock = DockStyle.Fill,
            Margin = new Padding(0, 4, 16, 4)
        };
        var brand = new TableLayoutPanel { ColumnCount = 1, RowCount = 2, Dock = DockStyle.Fill, Margin = new Padding(0, 4, 0, 4) };
        brand.RowStyles.Add(new RowStyle(SizeType.Absolute, 43));
        brand.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        brand.Controls.Add(CounterStyle.Label(Program.ProductName, CounterStyle.Wordmark, CounterStyle.Text), 0, 0);
        brand.Controls.Add(CounterStyle.Label("Registro de chefes no Elden Ring", CounterStyle.Body, CounterStyle.Muted), 0, 1);
        enableOverlay.Appearance = Appearance.Button;
        enableOverlay.TextAlign = ContentAlignment.MiddleCenter;
        enableOverlay.Anchor = AnchorStyles.Right;
        enableOverlay.Size = new System.Drawing.Size(150, 38);
        enableOverlay.Checked = true;
        CounterStyle.StyleButton(enableOverlay);
        enableOverlay.FlatAppearance.CheckedBackColor = CounterStyle.Raised;
        enableOverlay.AccessibleName = "Mostrar overlay no jogo";
        enableOverlay.CheckedChanged += delegate { UpdateOverlayToggle(); };
        UpdateOverlayToggle();
        header.Controls.Add(mark, 0, 0);
        header.Controls.Add(brand, 1, 0);
        header.Controls.Add(enableOverlay, 2, 0);

        var summary = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = new Padding() };
        summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 53));
        summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 23.5F));
        summary.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 23.5F));
        summary.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        summary.Controls.Add(MakeCard(true, new Padding(0, 0, 12, 0), latestCaption, latestBoss, latestResult), 0, 0);
        summary.Controls.Add(MakeCard(false, new Padding(0, 0, 12, 0),
            CounterStyle.Label("Tentativas", CounterStyle.Small, CounterStyle.Muted), total), 1, 0);
        summary.Controls.Add(MakeCard(false, new Padding(),
            CounterStyle.Label("Vitórias", CounterStyle.Small, CounterStyle.Muted), victories), 2, 0);

        var historyBar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 10, 0, 4) };
        historyBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        historyBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160));
        historyBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        historyBar.Controls.Add(CounterStyle.Label("Histórico de tentativas", CounterStyle.Heading, CounterStyle.Text), 0, 0);
        open.Text = "Abrir CSV";
        open.AccessibleName = "Abrir histórico em CSV";
        open.Size = new System.Drawing.Size(118, 34);
        open.Anchor = AnchorStyles.Right;
        CounterStyle.StyleButton(open);
        open.Visible = File.Exists(path);
        open.Click += delegate {
            try { Process.Start(new ProcessStartInfo(tracker.Path) { UseShellExecute = true }); }
            catch (Exception error) { status.Text = error.Message; }
        };
        historyBar.Controls.Add(open, 1, 0);
        StyleHistory();
        var historyPanel = new CounterCard(false) { Dock = DockStyle.Fill, Margin = new Padding(), Padding = new Padding(1) };
        historyPanel.Controls.Add(events);
        emptyHistory.TextAlign = ContentAlignment.MiddleCenter;
        emptyHistory.Padding = new Padding(24, 10, 24, 10);
        historyPanel.Controls.Add(emptyHistory);
        emptyHistory.BringToFront();
        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(summary, 0, 2);
        layout.Controls.Add(historyBar, 0, 3);
        layout.Controls.Add(historyPanel, 0, 4);
        layout.Controls.Add(status, 0, 5);
        Controls.Add(layout);

        foreach (var attempt in tracker.NewestFirst) SetHistoryRow(events.Rows[events.Rows.Add()], attempt);
        events.ClearSelection();
        UpdateSummary();
        tracker.Changed += AddEvent;
        timer.Interval = 550;
        timer.Tick += delegate { CheckScreen(); };
        timer.Start();
    }

    protected override void OnHandleCreated(EventArgs args) {
        base.OnHandleCreated(args);
        CounterStyle.StyleTitleBar(Handle);
    }

    private static Control MakeCard(bool featured, Padding margin, params Label[] labels) {
        var card = new CounterCard(featured) { Dock = DockStyle.Fill, Margin = margin, Padding = new Padding(18, 10, 15, 10) };
        var contents = new TableLayoutPanel {
            ColumnCount = 1, RowCount = labels.Length, Dock = DockStyle.Fill, BackColor = Color.Transparent, Margin = new Padding()
        };
        contents.RowStyles.Add(new RowStyle(SizeType.Absolute, labels.Length == 3 ? 22 : 28));
        contents.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        if (labels.Length == 3) contents.RowStyles.Add(new RowStyle(SizeType.Absolute, 25));
        for (int i = 0; i < labels.Length; i++) contents.Controls.Add(labels[i], 0, i);
        card.Controls.Add(contents);
        return card;
    }

    private void UpdateOverlayToggle() {
        enableOverlay.Text = enableOverlay.Checked ? "Overlay ativo" : "Overlay desativado";
        enableOverlay.ForeColor = enableOverlay.Checked ? CounterStyle.Gold : CounterStyle.Muted;
        if (!enableOverlay.Checked) overlay.Hide();
    }

    private void StyleHistory() {
        events.Dock = DockStyle.Fill;
        events.AccessibleName = "Histórico de tentativas";
        events.BackgroundColor = CounterStyle.Surface;
        events.BorderStyle = BorderStyle.None;
        events.GridColor = CounterStyle.Line;
        events.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        events.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        events.EnableHeadersVisualStyles = false;
        events.ColumnHeadersHeight = 36;
        events.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        events.RowHeadersVisible = false;
        events.RowTemplate.Height = 42;
        events.AllowUserToAddRows = events.AllowUserToDeleteRows = events.AllowUserToResizeRows = false;
        events.ReadOnly = true;
        events.MultiSelect = false;
        events.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        events.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        events.ScrollBars = ScrollBars.Vertical;
        events.DefaultCellStyle = new DataGridViewCellStyle {
            Font = CounterStyle.Body, Padding = new Padding(12, 0, 4, 0), BackColor = CounterStyle.Surface,
            ForeColor = CounterStyle.Text, SelectionBackColor = CounterStyle.Line, SelectionForeColor = CounterStyle.Text
        };
        events.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(27, 37, 31);
        events.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle {
            Font = CounterStyle.Strong, Padding = new Padding(12, 0, 4, 0), BackColor = CounterStyle.Raised,
            ForeColor = CounterStyle.Muted, SelectionBackColor = CounterStyle.Raised, SelectionForeColor = CounterStyle.Muted
        };
        events.Columns.Add(HistoryColumn("Chefe", 34, 140));
        events.Columns.Add(HistoryColumn("Encontro", 12, 96));
        events.Columns.Add(HistoryColumn("Tentativa", 12, 96));
        events.Columns.Add(HistoryColumn("Resultado", 20, 106));
        events.Columns.Add(HistoryColumn("Início", 22, 119));
    }

    private static DataGridViewTextBoxColumn HistoryColumn(string title, float weight, int minimum) {
        return new DataGridViewTextBoxColumn {
            HeaderText = title, FillWeight = weight, MinimumWidth = minimum, SortMode = DataGridViewColumnSortMode.NotSortable
        };
    }

    private static void SetHistoryRow(DataGridViewRow row, Attempt attempt) {
        row.Tag = attempt;
        row.SetValues(attempt.Boss, attempt.Encounter, attempt.Number, attempt.Outcome,
            attempt.Start.ToLocalTime().ToString("dd/MM/yy HH:mm", CultureInfo.InvariantCulture));
        var result = row.Cells[3].Style;
        result.ForeColor = result.SelectionForeColor = CounterStyle.Result(attempt.Outcome);
        result.Font = CounterStyle.Strong;
    }

    private void AddEvent(Attempt attempt) {
        if (events.Rows.Count == 0 || !ReferenceEquals(events.Rows[0].Tag, attempt)) events.Rows.Insert(0, 1);
        SetHistoryRow(events.Rows[0], attempt);
        UpdateSummary();
    }

    private void UpdateSummary() {
        Attempt latest = tracker.Latest;
        latestCaption.Text = tracker.Current != null ? "Combate atual" : "Último combate";
        latestBoss.Text = latest == null ? "Aguardando chefe" : latest.Boss;
        latestResult.Text = latest == null ? "" :
            string.Format("Tentativa {0}  ·  {1}", latest.Number, latest.Outcome);
        latestResult.ForeColor = latest == null ? CounterStyle.Gold : CounterStyle.Result(latest.Outcome);
        total.Text = tracker.Count.ToString("N0", CultureInfo.CurrentCulture);
        victories.Text = tracker.NewestFirst.Count(row => row.Outcome == "Vitória").ToString("N0", CultureInfo.CurrentCulture);
        emptyHistory.Visible = tracker.Count == 0;
        events.Visible = tracker.Count != 0;
    }

    private void CheckScreen() {
        var now = DateTimeOffset.Now;
        string currentStatus = "Aguardando o Elden Ring em primeiro plano.";
        Rectangle gameBounds;
        try {
            using (var frame = EldenTela.Capture(out gameBounds)) {
                if (frame == null) {
                    overlay.Hide();
                    tracker.Offscreen(now);
                } else {
                    lastFocus = now;
                    currentStatus = "Lendo a tela do Elden Ring.";
                    BossHud anchor = tracker.Anchor;
                    var bars = EldenTela.FindBars(frame, anchor);
                    var matched = anchor == null ? null : bars.FirstOrDefault(bar => anchor.Matches(bar.X, bar.Y, frame.Size));
                    string outcome = null;
                    if (tracker.Current != null && now >= nextOutcomeCheck) {
                        outcome = reader.GetOutcome(frame, matched == null || matched.Width <= frame.Width * .15);
                        nextOutcomeCheck = now.AddMilliseconds(550);
                    }
                    BossHud named = null;
                    if (outcome == null && bars.Count > 0 && tracker.NeedsName(now, matched != null) &&
                        (matched == null || now >= nextNameCheck)) {
                        var candidates = matched == null ? bars : new[] { matched }.Concat(bars.Where(bar => bar != matched));
                        named = reader.GetBoss(frame, candidates);
                        nextNameCheck = now.AddMilliseconds(500);
                    }
                    tracker.Observe(now, named, outcome, matched == null ? (double?)null : (double)matched.Width / frame.Width);
                    bool waiting = tracker.WaitingForResult(now);
                    if (tracker.Current != null) currentStatus = (waiting ? "Aguardando desfecho · " : "Em combate · ") + tracker.Current.Boss;
                    Attempt shown = tracker.Current ?? tracker.Latest;
                    if (enableOverlay.Checked) overlay.Present(gameBounds, shown, waiting);
                }
            }
        } catch (Exception error) {
            overlay.Hide();
            currentStatus = "Falha ao ler a tela. " + error.Message;
        }
        try {
            tracker.Save();
            open.Visible = File.Exists(tracker.Path);
        } catch (IOException) {
            currentStatus = "Histórico temporariamente indisponível. Feche o CSV se estiver aberto no Excel.";
        } catch (UnauthorizedAccessException) {
            currentStatus = "Sem acesso para gravar o histórico ao lado do contador.";
        }
        if (status.Text != currentStatus) status.Text = currentStatus;
    }

    protected override void OnFormClosing(FormClosingEventArgs args) {
        timer.Stop();
        tracker.Finish("Inconclusiva", lastFocus);
        try { tracker.Save(); }
        catch (Exception error) {
            MessageBox.Show(this, error.Message, "Falha ao gravar o histórico",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            args.Cancel = true;
            timer.Start();
        }
        base.OnFormClosing(args);
    }

    protected override void Dispose(bool disposing) {
        if (disposing) { timer.Dispose(); overlay.Dispose(); }
        base.Dispose(disposing);
    }
}

internal static class Program {
    internal const string ProductName = "POG-COUNTRING";

    [STAThread]
    private static int Main(string[] args) {
        if (args.Length == 2 && args[0] == "--autoteste") {
            Test(args[1]);
            return 0;
        }
        bool acquired;
        using (var mutex = new Mutex(true, @"Local\EldenRingContadorTentativas", out acquired)) {
            if (!acquired) return 0;
            try {
                EldenTela.SetDpi();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MonitorWindow(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tentativas-Elden-Ring.csv")));
                return 0;
            } catch (Exception error) {
                MessageBox.Show(error.Message, ProductName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }
    }

    private static void Require(bool value, string label) {
        if (!value) throw new InvalidOperationException(label);
    }

    private static void Test(string path) {
        var reader = new HudReader();
        var tracker = new Tracker(path);
        Require(tracker.Count == 0, "Use um histórico novo para o teste.");
        using (var example = new Bitmap(1280, 720, PixelFormat.Format24bppRgb))
        using (var canvas = Graphics.FromImage(example))
        using (var font = new Font("Georgia", 14, FontStyle.Regular, GraphicsUnit.Pixel))
        using (var banner = new Font("Georgia", 43, FontStyle.Regular, GraphicsUnit.Pixel))
        using (var red = new SolidBrush(Color.FromArgb(138, 31, 35))) {
            canvas.Clear(Color.FromArgb(23, 28, 35));
            Require(EldenTela.FindBars(example).Count == 0, "Identificou uma barra na imagem vazia.");
            canvas.DrawString("Guardião da Árvore", font, Brushes.Ivory, 259, 626);
            canvas.FillRectangle(red, 260, 645, 666, 5);
            BossHud boss = reader.GetBoss(example, EldenTela.FindBars(example));
            Require(boss != null && HudReader.Key(boss.Name) == "guardiaodaarvore", "Falhou a leitura do nome.");
            var low = new BossHud(boss.Name, new EldenTela.Bar { X = 260, Y = 645, Width = 100 }, example.Size);
            var phase = new BossHud("Guardião Dourado", new EldenTela.Bar { X = 260, Y = 659, Width = 666 }, example.Size);
            var now = DateTimeOffset.Now;
            tracker.Observe(now, boss, null, null);
            Require(tracker.Count == 0, "Abriu tentativa antes da segunda leitura.");
            tracker.Observe(now.AddSeconds(1), boss, null, null);
            tracker.Save();
            Require(tracker.Count == 1 && tracker.Current != null, "Não abriu tentativa.");
            using (var fadedRed = new SolidBrush(Color.FromArgb(66, 23, 24))) {
                canvas.DrawString("VOCÊ MORREU", banner, fadedRed, 450, 325);
            }
            string defeat = reader.GetOutcome(example);
            Require(defeat == "Derrota", "Falhou o OCR da derrota: " + defeat);
            tracker.Observe(now.AddSeconds(20), null, defeat, boss.HealthWidth);
            tracker.Observe(now.AddSeconds(25), boss, null, null);
            tracker.Observe(now.AddSeconds(26), boss, null, null);
            tracker.Observe(now.AddSeconds(27), null, null, null);
            Require(tracker.WaitingForResult(now.AddSeconds(30)), "O overlay não entrou em espera.");
            tracker.Observe(now.AddSeconds(36), boss, null, boss.HealthWidth);
            tracker.Observe(now.AddSeconds(37), boss, null, boss.HealthWidth);
            Require(tracker.Count == 3 && tracker.Current.Number == 3, "O retorno rápido ficou na mesma tentativa.");
            tracker.Observe(now.AddSeconds(40), low, null, low.HealthWidth);
            tracker.Observe(now.AddSeconds(41), null, null, null);
            tracker.Observe(now.AddSeconds(62), phase, null, null);
            tracker.Observe(now.AddSeconds(63), phase, null, null);
            Require(tracker.Count == 3 && tracker.Current != null && tracker.Anchor == phase,
                "A transição de fase separou a tentativa.");
            canvas.Clear(Color.FromArgb(56, 55, 48));
            using (var gold = new SolidBrush(Color.FromArgb(101, 86, 50))) {
                canvas.DrawString("GRANDE INIMIGO DERRUBADO", banner, gold, 275, 325);
            }
            string victory = reader.GetOutcome(example);
            Require(victory == "Vitória" && HudReader.Classify("INIMIGO DERRUBADO") == "Vitória" &&
                HudReader.Classify("GREAT ENEMY FELLED") == "Vitória", "Falhou a leitura da vitória.");
            tracker.Observe(now.AddSeconds(70), null, victory, null);
            tracker.Save();
            tracker = new Tracker(path);
            tracker.Observe(now.AddSeconds(75), boss, null, null);
            tracker.Observe(now.AddSeconds(76), boss, null, null);
            Require(tracker.Current != null && tracker.Current.Encounter == 2 && tracker.Current.Number == 1,
                "Um chefe homônimo continuou a contagem do encontro vencido.");
            tracker.Observe(now.AddSeconds(82), null, null, boss.HealthWidth);
            tracker.Observe(now.AddSeconds(98), null, null, boss.HealthWidth);
            Require(tracker.Current == null, "Uma barra sem nome deixou a tentativa aberta.");
            tracker.Observe(now.AddSeconds(100), boss, null, null);
            tracker.Observe(now.AddSeconds(101), boss, null, null);
            Require(tracker.Current != null && tracker.Current.Encounter == 2 && tracker.Current.Number == 2,
                "A repetição foi separada do encontro atual.");
            tracker.Offscreen(now.AddSeconds(141));
            Require(tracker.Current == null, "A perda prolongada de foco deixou a tentativa aberta.");
            tracker.Save();
            var lines = File.ReadAllLines(path);
            Require(lines.Length == 6 && lines[1].Contains("Derrota") && lines[2].Contains("Inconclusiva") &&
                lines[3].Contains("Vitória") && lines[4].Contains("Inconclusiva") && lines[5].Contains("Inconclusiva")
                && new Tracker(path).Count == 5, "Falha ao validar o CSV.");
        }
        Console.WriteLine("OK: vitória e derrota em português, encontros homônimos após reabrir, troca de fase e CSV.");
    }
}
