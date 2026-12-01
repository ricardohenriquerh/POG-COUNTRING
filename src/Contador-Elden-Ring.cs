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
[assembly: AssemblyVersion("1.1.1.0")]
[assembly: AssemblyFileVersion("1.1.1.0")]
[assembly: AssemblyInformationalVersion("1.1.1")]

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

    public static Bitmap Crop(Bitmap frame, Rectangle area, int maxDimension = int.MaxValue, double upscale = 2.0) {
        area.Intersect(new Rectangle(0, 0, frame.Width, frame.Height));
        double scale = Math.Min(upscale, (double)Math.Min(maxDimension, OcrEngine.MaxImageDimension) /
            Math.Max(area.Width, area.Height));
        var crop = new Bitmap((int)(area.Width * scale), (int)(area.Height * scale), PixelFormat.Format24bppRgb);
        using (Graphics g = Graphics.FromImage(crop)) {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(frame, new Rectangle(0, 0, crop.Width, crop.Height), area, GraphicsUnit.Pixel);
        }
        return crop;
    }

    public sealed class Bar {
        public int X, Y, Width;
        public double Health;
    }

    public static List<Bar> FindBars(Bitmap frame) {
        int w = frame.Width, h = frame.Height;
        var region = new Rectangle(0, (int)(h * .72), w, (int)(h * .22));
        BitmapData data = frame.LockBits(region, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        var bars = new List<Bar>();
        try {
            int stride = Math.Abs(data.Stride);
            var pixels = new byte[stride * region.Height];
            for (int y = 0; y < region.Height; y++)
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels, y * stride, stride);

            // The thin lower border remains visible even when the red health fill is empty.
            int thickness = Math.Max(2, (int)Math.Round(h / 450.0));
            int gap = Math.Max(5, w / 110);
            int step = Math.Max(2, w / 360);
            int innerLeft = (int)(w * .28), innerRight = (int)(w * .72);
            int segmentWidth = (innerRight - innerLeft) / 8;
            int bestScore = 0;
            Bar previous = null;
            for (int y = thickness + 1; y < region.Height - thickness; y++) {
                int row = y * stride, vertical = thickness * stride;
                int segments = 0, score = 0;
                for (int i = 0; i < 8; i++) {
                    int hits = 0, count = 0;
                    int start = innerLeft + i * segmentWidth;
                    for (int x = start; x < start + segmentWidth; x += step) {
                        if (BorderPixel(pixels, row + x * 3, vertical)) hits++;
                        count++;
                    }
                    if (hits * 5 >= count * 3) segments++;
                    score += hits;
                }
                if (segments < 7 || (previous != null && y + region.Top - previous.Y <= thickness * 2 && score <= bestScore))
                    continue;

                int left = BorderEnd(pixels, row, vertical, innerLeft, (int)(w * .16), -1, gap);
                int right = BorderEnd(pixels, row, vertical, innerRight - 1, (int)(w * .84), 1, gap);
                int width = right - left + 1;
                if (width < w * .46 || width > w * .66 || Math.Abs(left + right - w) > w * .057) continue;
                var bar = new Bar { X = left, Y = y + region.Top, Width = width };
                bar.Health = ReadHealth(pixels, stride, y, left, right, Math.Max(3, h / 105));
                if (previous != null && bar.Y - previous.Y <= thickness * 2) bars[bars.Count - 1] = bar;
                else bars.Add(bar);
                previous = bar;
                bestScore = score;
            }
        }
        finally { frame.UnlockBits(data); }
        bars.Reverse();
        return bars;
    }

    private static int Luma(byte[] pixels, int offset) {
        return (pixels[offset + 2] + 2 * pixels[offset + 1] + pixels[offset]) / 4;
    }

    private static bool BorderPixel(byte[] pixels, int offset, int vertical) {
        int value = Luma(pixels, offset);
        return value >= 31 && pixels[offset + 2] + 3 >= pixels[offset] &&
            value >= Math.Max(Luma(pixels, offset - vertical), Luma(pixels, offset + vertical)) + 9;
    }

    private static int BorderEnd(byte[] pixels, int row, int vertical, int start, int limit, int direction, int gap) {
        int last = start;
        for (int x = start; x != limit && Math.Abs(x - last) <= gap; x += direction) {
            if (BorderPixel(pixels, row + x * 3, vertical)) last = x;
        }
        return last;
    }

    private static double ReadHealth(byte[] pixels, int stride, int row, int left, int right, int depth) {
        int last = left, gap = Math.Max(6, (right - left) / 26);
        for (int x = left + 2; x <= right && x - last <= gap; x += 2) {
            int redRows = 0;
            for (int y = Math.Max(0, row - depth); y < row; y++) {
                int offset = y * stride + x * 3;
                int red = pixels[offset + 2], green = pixels[offset + 1], blue = pixels[offset];
                if (red >= 32 && red - green >= 18 && red - blue >= 15 && red >= green * 1.40)
                    redRows++;
            }
            if (redRows >= Math.Max(2, depth / 3)) last = x;
        }
        return (double)(last - left) / (right - left);
    }

    public static bool IsDarkFrame(Bitmap frame) {
        int brightSamples = 0;
        for (int y = 1; y < 9; y++) {
            for (int x = 1; x < 13; x++) {
                Color pixel = frame.GetPixel(x * frame.Width / 13, y * frame.Height / 9);
                if (Math.Max(pixel.R, Math.Max(pixel.G, pixel.B)) > 30 && ++brightSamples > 4)
                    return false;
            }
        }
        return true;
    }

    public static void IsolateHudLetters(Bitmap image) {
        var data = image.LockBits(new Rectangle(0, 0, image.Width, image.Height),
            ImageLockMode.ReadWrite, PixelFormat.Format24bppRgb);
        try {
            int stride = Math.Abs(data.Stride);
            var pixels = new byte[stride * image.Height];
            var row = new byte[stride];
            for (int y = 0; y < image.Height; y++)
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels, y * stride, stride);
            int radius = Math.Max(3, image.Height / 14);
            for (int y = 0; y < image.Height; y++) {
                for (int x = 0; x < image.Width; x++) {
                    int pixel = y * stride + x * 3;
                    int left = y * stride + Math.Max(0, x - radius) * 3;
                    int right = y * stride + Math.Min(image.Width - 1, x + radius) * 3;
                    int upper = Math.Max(0, y - radius) * stride + x * 3;
                    int lower = Math.Min(image.Height - 1, y + radius) * stride + x * 3;
                    int dark = (Math.Min(Luma(pixels, left), Luma(pixels, right)) +
                        Math.Min(Luma(pixels, upper), Luma(pixels, lower))) / 2;
                    int light = Luma(pixels, pixel);
                    int red = pixels[pixel + 2], blue = pixels[pixel];
                    bool letter = light >= 93 && light >= dark + 18 && red - blue <= 61;
                    row[x * 3] = row[x * 3 + 1] = row[x * 3 + 2] = letter ? (byte)0 : (byte)255;
                }
                Marshal.Copy(row, 0, IntPtr.Add(data.Scan0, y * data.Stride), stride);
            }
        } finally { image.UnlockBits(data); }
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
    public readonly double Health;
    private readonly double x, y;

    public BossHud(string name, EldenTela.Bar bar, System.Drawing.Size size) {
        Name = name;
        x = (double)bar.X / size.Width;
        y = (double)bar.Y / size.Height;
        Health = bar.Health;
    }

    public bool Matches(int barX, int barY, System.Drawing.Size size) {
        return Math.Abs(x - (double)barX / size.Width) <= .023 &&
            Math.Abs(y - (double)barY / size.Height) <= .014;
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

    public string GetOutcome(Bitmap frame, bool checkGold = true, bool checkGodrickReward = false) {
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
        if (checkGodrickReward) {
            var rewards = new Rectangle((int)(frame.Width * .12), (int)(frame.Height * .31),
                (int)(frame.Width * .87), (int)(frame.Height * .50));
            using (var crop = EldenTela.Crop(frame, rewards, 1800)) {
                string key = Key(ReadText(crop).Text);
                if (Regex.IsMatch(key, "granderunadegodrick|lembrancadoenxertado|godricksgreatrune|remembranceofthegrafted"))
                    return "Vitória";
            }
        }
        return null;
    }

    public BossHud GetBoss(Bitmap frame, IEnumerable<EldenTela.Bar> bars) {
        int height = Math.Max(24, (int)(frame.Height * .049));
        int margin = Math.Max(6, (int)(frame.Width * .010));
        foreach (var bar in bars.Take(3)) {
            int left = Math.Max(0, bar.X - margin);
            int aboveBorder = Math.Max(3, frame.Height / 115);
            var area = new Rectangle(left, bar.Y - height, (int)(frame.Width * .35), height - aboveBorder);
            using (var crop = EldenTela.Crop(frame, area, 1800, 3.0)) {
                double scale = (double)crop.Width / area.Width;
                string name = ReadBossName(crop, margin * scale * 3);
                EldenTela.IsolateHudLetters(crop);
                string contrasted = ReadBossName(crop, margin * scale * 3);
                if (name == null) name = contrasted;
                else if (contrasted != null) {
                    string plain = Key(name), strong = Key(contrasted);
                    if (strong.Length > plain.Length && strong.StartsWith(plain.Substring(0, Math.Min(5, plain.Length)),
                        StringComparison.Ordinal)) name = contrasted;
                }
                if (name != null) return new BossHud(name, bar, frame.Size);
            }
        }
        return null;
    }

    private string ReadBossName(Bitmap crop, double maxLeft) {
        foreach (var line in ReadText(crop).Lines) {
            if (line.Words.Count == 0) continue;
            var first = line.Words[0].BoundingRect;
            if (first.X > maxLeft || first.Bottom < crop.Height * .49) continue;
            var words = new List<string>();
            double right = first.X;
            foreach (var word in line.Words) {
                if (words.Count > 0 && word.BoundingRect.X - right > first.Height * 1.45) break;
                words.Add(word.Text);
                right = word.BoundingRect.Right;
            }
            string name = Regex.Replace(string.Join(" ", words), @"\s+\d+[.,]?\d*\s*$", "");
            name = Regex.Replace(name, @"^[^\p{L}\p{N}]+|[^\p{L}\p{N}]+$", "");
            if (name.Length >= 3 && name.Length <= 80 && Regex.Matches(name, @"\p{L}").Count >= 3 &&
                Regex.IsMatch(name, @"^\p{L}.*\p{L}")) return name;
        }
        return null;
    }
}

internal sealed class Attempt {
    private const string DateFormat = "yyyy-MM-dd HH:mm:ss zzz";
    public string Boss, Outcome;
    public int Number, Encounter;
    public int? MinimumHealth;
    public DateTimeOffset Start;
    public DateTimeOffset? End;

    public string[] Fields() {
        return new[] {
            Boss, Number.ToString(CultureInfo.InvariantCulture),
            Start.ToString(DateFormat, CultureInfo.InvariantCulture),
            End.HasValue ? End.Value.ToString(DateFormat, CultureInfo.InvariantCulture) : "",
            Outcome, End.HasValue ? Math.Max(0, (int)(End.Value - Start).TotalSeconds).ToString(CultureInfo.InvariantCulture) : "",
            Encounter.ToString(CultureInfo.InvariantCulture),
            MinimumHealth.HasValue ? MinimumHealth.Value.ToString(CultureInfo.InvariantCulture) : ""
        };
    }

    public static Attempt Parse(string[] fields) {
        return new Attempt {
            Boss = fields[0], Number = int.Parse(fields[1], CultureInfo.InvariantCulture),
            Start = DateTimeOffset.ParseExact(fields[2], DateFormat, CultureInfo.InvariantCulture),
            End = string.IsNullOrWhiteSpace(fields[3]) ? (DateTimeOffset?)null
                : DateTimeOffset.ParseExact(fields[3], DateFormat, CultureInfo.InvariantCulture),
            Outcome = fields[4], Encounter = fields.Length >= 7 ? int.Parse(fields[6], CultureInfo.InvariantCulture) : 0,
            MinimumHealth = fields.Length == 8 && !string.IsNullOrWhiteSpace(fields[7])
                ? (int?)int.Parse(fields[7], CultureInfo.InvariantCulture) : null
        };
    }
}

internal sealed class Tracker {
    private const string LegacyHeader = "Chefe;Tentativa;Inicio;Fim;Resultado;Duracao_s";
    private const string EncounterHeader = LegacyHeader + ";Encontro";
    private const string Header = EncounterHeader + ";MenorVida_pct";
    private readonly List<Attempt> history = new List<Attempt>();
    private BossHud candidate;
    private DateTimeOffset candidateAt, lastBar, lastNamed, resultAt;
    private DateTimeOffset? missingSince;
    private double lastHealth;
    private int? previousHealthSample;
    private bool waitingForClear;
    private int darkFrames, clearFrames;
    public readonly string Path;
    public Attempt Current { get; private set; }
    public Attempt Latest { get { return history.LastOrDefault(); } }
    public IEnumerable<Attempt> NewestFirst { get { return Enumerable.Reverse(history); } }
    public BossHud Anchor { get; private set; }
    public bool Dirty { get; private set; }
    public int Count { get { return history.Count; } }
    public bool NeedsOutcome { get { return Current != null || candidate != null; } }
    public bool MayShowGodrickReward {
        get {
            return Current != null && Current.MinimumHealth.HasValue && Current.MinimumHealth.Value <= 12 &&
                HudReader.Key(Current.Boss).StartsWith("godrick", StringComparison.Ordinal);
        }
    }
    public event Action<Attempt> Changed;

    public Tracker(string path) {
        Path = path;
        if (!File.Exists(path)) return;
        using (var parser = new TextFieldParser(path)) {
            parser.SetDelimiters(";");
            var columns = parser.ReadFields();
            string header = columns == null ? "" : string.Join(";", columns);
            if (header != Header && header != EncounterHeader && header != LegacyHeader)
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
        return !waitingForClear && (Current == null || !anchorVisible || missingSince.HasValue ||
            now - lastNamed >= TimeSpan.FromSeconds(3));
    }

    public bool WaitingForResult(DateTimeOffset now) {
        return Current != null && now - lastBar >= TimeSpan.FromSeconds(2);
    }

    public void Observe(DateTimeOffset now, BossHud named, string outcome, double? matchedHealth, bool darkFrame = false) {
        if (Current == null) {
            if (waitingForClear) {
                if (matchedHealth.HasValue) clearFrames = 0;
                else if (++clearFrames >= 2) ReleaseResult();
                return;
            }
            if (candidate != null && now - candidateAt > TimeSpan.FromSeconds(4)) candidate = null;
            if (outcome != null && candidate != null) {
                Start(candidate, now, null);
                Complete(outcome, now, matchedHealth.HasValue);
            } else if (named != null && Confirm(named, now)) Start(named, now, candidate.Health);
            return;
        }
        if (outcome != null) {
            Complete(outcome, now, matchedHealth.HasValue);
            return;
        }

        if (!matchedHealth.HasValue) {
            if (!missingSince.HasValue) missingSince = now;
            previousHealthSample = null;
            if (darkFrame) darkFrames++;
        }
        double gap = missingSince.HasValue ? (now - missingSince.Value).TotalSeconds : 0;
        if (named != null) {
            bool samePhase = SameName(named.Name, Anchor.Name);
            bool sameEncounter = SameName(named.Name, Current.Boss);
            bool recoveredHealth = named.Health - lastHealth >= .24;
            bool healthReset = named.Health >= .84 && lastHealth > .14 &&
                ((darkFrames >= 2 && gap >= 3.5) || (darkFrames > 0 && gap >= 1.5 && recoveredHealth) ||
                    (gap >= 5 && recoveredHealth));
            bool retry = (samePhase || sameEncounter) && healthReset;
            bool otherEncounter = !samePhase && !sameEncounter && !matchedHealth.HasValue && gap >= 5 && lastHealth > .15;
            if (retry || otherEncounter) {
                if (Confirm(named, now)) {
                    DateTimeOffset restartedAt = candidateAt;
                    double firstHealth = candidate.Health;
                    Finish("Inconclusiva", lastBar);
                    candidateAt = restartedAt;
                    Start(named, now, firstHealth);
                }
                return;
            }

            if (samePhase || (!matchedHealth.HasValue && Confirm(named, now))) {
                Refresh(named, now);
                if (RecordHealth(named.Health)) Notify(Current);
                return;
            }
        }

        // A verified boss stays active across unreadable names as long as its HUD border is visible.
        if (matchedHealth.HasValue) {
            lastBar = now;
            if (gap < 1.5) {
                missingSince = null;
                darkFrames = 0;
                lastHealth = matchedHealth.Value;
                if (RecordHealth(lastHealth)) Notify(Current);
            }
        } else if ((now - lastBar).TotalSeconds >= (MayBePhaseTransition ? 120 : (lastHealth <= .15 ? 42 : 14))) {
            Finish("Inconclusiva", lastBar);
        }
    }

    // A boss can lose its HUD for the duration of a scripted scene at mid health.
    private bool MayBePhaseTransition { get { return lastHealth >= .30 && lastHealth <= .65; } }

    private bool Confirm(BossHud boss, DateTimeOffset now) {
        if (candidate != null && SameName(boss.Name, candidate.Name) && now - candidateAt <= TimeSpan.FromSeconds(4))
            return true;
        candidate = boss;
        candidateAt = now;
        return false;
    }

    private static bool SameName(string first, string second) {
        string a = HudReader.Key(first);
        string b = HudReader.Key(second);
        if (a == b) return true;
        int shorter = Math.Min(a.Length, b.Length);
        if (shorter < 8) return false;
        int edits = shorter >= 15 && a.Substring(0, 6) == b.Substring(0, 6) ? 2 : 1;
        return MatchesWithEdits(a, b, 0, 0, edits);
    }

    private static bool MatchesWithEdits(string a, string b, int i, int j, int remaining) {
        if (Math.Abs((a.Length - i) - (b.Length - j)) > remaining) return false;
        while (i < a.Length && j < b.Length && a[i] == b[j]) { i++; j++; }
        if (i == a.Length || j == b.Length) return a.Length - i + b.Length - j <= remaining;
        return remaining > 0 && (MatchesWithEdits(a, b, i + 1, j + 1, remaining - 1) ||
            MatchesWithEdits(a, b, i + 1, j, remaining - 1) ||
            MatchesWithEdits(a, b, i, j + 1, remaining - 1));
    }

    private void Start(BossHud named, DateTimeOffset now, double? firstHealth) {
        var previous = LastWithName(named.Name);
        bool newEncounter = previous != null && previous.Outcome == "Vitória";
        Current = new Attempt {
            Boss = previous == null ? named.Name : previous.Boss,
            Encounter = previous == null ? 1 : previous.Encounter + (newEncounter ? 1 : 0),
            Number = previous == null || newEncounter ? 1 : previous.Number + 1,
            Start = candidateAt, Outcome = "Em andamento"
        };
        history.Add(Current);
        previousHealthSample = null;
        if (firstHealth.HasValue) RecordHealth(firstHealth.Value);
        RecordHealth(named.Health);
        Refresh(named, now);
        Notify(Current);
    }

    private bool RecordHealth(double health) {
        // A missing red fill is ambiguous. Zero is reserved for confirmed victories.
        int? sample = health > 0 ? (int?)(health >= .97 ? 100 : Math.Max(1, (int)Math.Round(health * 100))) : null;
        int? previous = previousHealthSample;
        previousHealthSample = sample;
        if (!previous.HasValue || !sample.HasValue) return false;
        int confirmed = Math.Max(previous.Value, sample.Value);
        if (Current.MinimumHealth.HasValue && Current.MinimumHealth.Value <= confirmed) return false;
        Current.MinimumHealth = confirmed;
        return true;
    }

    private Attempt LastWithName(string boss) {
        return history.LastOrDefault(row => SameName(row.Boss, boss));
    }

    private void Refresh(BossHud named, DateTimeOffset now) {
        Anchor = named;
        lastHealth = named.Health;
        lastNamed = lastBar = now;
        missingSince = null;
        darkFrames = 0;
        candidate = null;
    }

    public void Offscreen(DateTimeOffset now) {
        candidate = null;
        previousHealthSample = null;
        if (waitingForClear && now - resultAt >= TimeSpan.FromSeconds(8)) ReleaseResult();
        if (Current != null && now - lastBar >= TimeSpan.FromSeconds(MayBePhaseTransition ? 120 : 35))
            Finish("Inconclusiva", lastBar);
    }

    private void Complete(string outcome, DateTimeOffset now, bool barVisible) {
        var finishedAnchor = Anchor;
        Finish(outcome, now);
        Anchor = finishedAnchor;
        waitingForClear = true;
        clearFrames = barVisible ? 0 : 1;
        resultAt = now;
    }

    private void ReleaseResult() {
        waitingForClear = false;
        Anchor = null;
    }

    public void Finish(string outcome, DateTimeOffset end) {
        if (Current == null) return;
        var finished = Current;
        finished.End = end;
        finished.Outcome = outcome;
        if (outcome == "Vitória") finished.MinimumHealth = 0;
        Current = null;
        previousHealthSample = null;
        Anchor = null;
        missingSince = null;
        darkFrames = 0;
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
        ClientSize = new System.Drawing.Size(950, 622);
        MinimumSize = new System.Drawing.Size(800, 520);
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
        timer.Interval = 350;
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
        var healthColumn = HistoryColumn("Menor vida", 14, 103);
        healthColumn.ToolTipText = "Menor porcentagem estimada de vida do chefe durante a tentativa.";
        events.Columns.Add(healthColumn);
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
            attempt.MinimumHealth.HasValue ? attempt.MinimumHealth.Value.ToString(CultureInfo.CurrentCulture) + "%" : "—",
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
                    var bars = EldenTela.FindBars(frame);
                    var matched = anchor == null ? null : bars.FirstOrDefault(bar => anchor.Matches(bar.X, bar.Y, frame.Size));
                    string outcome = null;
                    if (tracker.NeedsOutcome && now >= nextOutcomeCheck) {
                        outcome = reader.GetOutcome(frame, matched == null || matched.Health <= .25,
                            matched == null && tracker.MayShowGodrickReward);
                        nextOutcomeCheck = now.AddMilliseconds(350);
                    }
                    BossHud named = null;
                    if (outcome == null && bars.Count > 0 && tracker.NeedsName(now, matched != null) &&
                        (matched == null || now >= nextNameCheck)) {
                        var candidates = matched == null ? bars : new[] { matched }.Concat(bars.Where(bar => bar != matched));
                        named = reader.GetBoss(frame, candidates);
                        nextNameCheck = now.AddMilliseconds(350);
                    }
                    bool dark = tracker.Current != null && matched == null && EldenTela.IsDarkFrame(frame);
                    tracker.Observe(now, named, outcome, matched == null ? (double?)null : matched.Health, dark);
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
            canvas.DrawString("Guardião da Árvore", font, Brushes.Ivory, 308, 553);
            canvas.FillRectangle(red, 307, 571, 660, 6);
            Require(EldenTela.FindBars(example).Count == 0, "Um risco vermelho no cenário virou barra.");
            canvas.FillRectangle(Brushes.Tan, 300, 577, 676, 1);
            BossHud boss = reader.GetBoss(example, EldenTela.FindBars(example));
            Require(boss != null && HudReader.Key(boss.Name) == "guardiaodaarvore" && boss.Health > .84,
                "Falhou a leitura do nome ou da barra cheia.");
            canvas.FillRectangle(Brushes.Black, 300, 570, 676, 7);
            var nearlyEmpty = reader.GetBoss(example, EldenTela.FindBars(example));
            Require(nearlyEmpty != null && nearlyEmpty.Health <= .04, "Perdeu a barra sem preenchimento vermelho.");
            var low = new BossHud(boss.Name, new EldenTela.Bar { X = 300, Y = 577, Health = .08 }, example.Size);
            var damaged = new BossHud(boss.Name, new EldenTela.Bar { X = 300, Y = 577, Health = .55 }, example.Size);
            var phase = new BossHud("Guardião Dourado", new EldenTela.Bar { X = 300, Y = 600, Health = .98 }, example.Size);
            var now = DateTimeOffset.Now;
            tracker.Observe(now, boss, null, null);
            Require(tracker.Count == 0, "Abriu tentativa antes da segunda leitura.");
            using (var fadedRed = new SolidBrush(Color.FromArgb(66, 23, 24))) {
                canvas.DrawString("VOCÊ MORREU", banner, fadedRed, 450, 325);
            }
            string defeat = reader.GetOutcome(example);
            Require(defeat == "Derrota", "Falhou o OCR da derrota: " + defeat);
            tracker.Observe(now.AddSeconds(1), null, defeat, boss.Health);
            Require(tracker.Count == 1 && tracker.Latest.Outcome == "Derrota", "Perdeu a derrota com apenas uma leitura do nome.");
            tracker.Observe(now.AddSeconds(4), boss, null, boss.Health);
            tracker.Observe(now.AddSeconds(5), boss, null, boss.Health);
            Require(tracker.Count == 1, "Contou uma segunda tentativa antes de a barra anterior desaparecer.");
            tracker.Observe(now.AddSeconds(6), null, null, null);
            tracker.Observe(now.AddSeconds(7), null, null, null);
            tracker.Observe(now.AddSeconds(8), boss, null, null);
            tracker.Observe(now.AddSeconds(9), null, null, null);
            var uncertain = new BossHud("Guardião da Arvroe", new EldenTela.Bar { X = 300, Y = 577, Health = .98 }, example.Size);
            tracker.Observe(now.AddSeconds(10), uncertain, null, null);
            Require(tracker.Count == 2 && tracker.Current.Number == 2 && tracker.Current.Boss == boss.Name,
                "Perdeu o retorno com OCR intermitente.");

            tracker.Observe(now.AddSeconds(11), null, null, null, true);
            tracker.Observe(now.AddSeconds(20), boss, null, boss.Health);
            tracker.Observe(now.AddSeconds(21), boss, null, boss.Health);
            Require(tracker.Count == 2, "Uma pausa no HUD duplicou a tentativa com a mesma vida.");
            tracker.Observe(now.AddSeconds(21.2), null, null, 0);
            tracker.Observe(now.AddSeconds(21.5), null, null, .03);
            tracker.Observe(now.AddSeconds(21.8), null, null, .90);
            Require(tracker.Current.MinimumHealth == 90, "Uma leitura isolada baixou o mínimo para um valor incorreto.");
            tracker.Observe(now.AddSeconds(22), damaged, null, damaged.Health);
            tracker.Observe(now.AddSeconds(22.4), null, null, .54);
            Require(tracker.Current.MinimumHealth == 55, "A menor vida confirmada não foi registrada.");
            tracker.Observe(now.AddSeconds(23), null, null, null, true);
            tracker.Observe(now.AddSeconds(26), boss, null, boss.Health);
            tracker.Observe(now.AddSeconds(27), boss, null, boss.Health);
            Require(tracker.Count == 3 && tracker.Current.Number == 3 && tracker.Current.MinimumHealth == 100,
                "O retorno após carregamento reutilizou a tentativa ou a menor vida anterior.");

            tracker.Observe(now.AddSeconds(40), low, null, low.Health);
            tracker.Observe(now.AddSeconds(41), null, null, null, true);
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
            TestGodrick(path, reader, example, canvas, now);
            tracker.Observe(now.AddSeconds(70), null, victory, null);
            tracker.Save();
            tracker = new Tracker(path);
            var reloaded = tracker.NewestFirst.ToArray();
            Require(reloaded[0].MinimumHealth == 0 && reloaded[1].MinimumHealth == 55 && !reloaded[2].MinimumHealth.HasValue,
                "A menor vida ou a ausência de leitura não sobreviveu à reabertura do histórico.");
            Require(!Attempt.Parse(reloaded[0].Fields().Take(7).ToArray()).MinimumHealth.HasValue,
                "Uma tentativa antiga ganhou uma medição que não existia.");
            tracker.Observe(now.AddSeconds(75), boss, null, null);
            tracker.Observe(now.AddSeconds(76), boss, null, null);
            Require(tracker.Current != null && tracker.Current.Encounter == 2 && tracker.Current.Number == 1,
                "Um chefe homônimo continuou a contagem do encontro vencido.");
            tracker.Observe(now.AddSeconds(82), null, null, boss.Health);
            tracker.Observe(now.AddSeconds(98), null, null, boss.Health);
            Require(tracker.Current != null, "O OCR intermitente encerrou um combate com a barra visível.");
            tracker.Observe(now.AddSeconds(113), null, null, null);
            Require(tracker.Current == null, "A tentativa ficou aberta após a barra desaparecer.");
            tracker.Observe(now.AddSeconds(115), boss, null, null);
            tracker.Observe(now.AddSeconds(116), boss, null, null);
            Require(tracker.Current != null && tracker.Current.Encounter == 2 && tracker.Current.Number == 2,
                "A repetição foi separada do encontro atual.");
            tracker.Offscreen(now.AddSeconds(152));
            Require(tracker.Current == null, "A perda prolongada de foco deixou a tentativa aberta.");
            tracker.Save();
            var lines = File.ReadAllLines(path);
            Require(lines.Length == 6 && lines[1].Contains("Derrota") && lines[2].Contains("Inconclusiva") &&
                lines[3].Contains("Vitória") && lines[4].Contains("Inconclusiva") && lines[5].Contains("Inconclusiva")
                && new Tracker(path).Count == 5, "Falha ao validar o CSV.");
        }
        Console.WriteLine("OK: vitória e derrota em português, encontros homônimos após reabrir, troca de fase e CSV.");
    }

    private static void TestGodrick(string path, HudReader reader, Bitmap frame, Graphics canvas, DateTimeOffset now) {
        var tracker = new Tracker(path + "." + Guid.NewGuid().ToString("N"));
        var full = new BossHud("Godrick, o Enxertado", new EldenTela.Bar { X = 300, Y = 577, Health = 1 }, frame.Size);
        var secondPhase = new BossHud(full.Name, new EldenTela.Bar { X = 300, Y = 577, Health = .47 }, frame.Size);
        tracker.Observe(now, full, null, null);
        tracker.Observe(now.AddSeconds(1), full, null, null);
        tracker.Observe(now.AddSeconds(56), secondPhase, null, .47);
        for (int second = 57; second < 114; second++) {
            tracker.Observe(now.AddSeconds(second), null, null, null, second == 57 || second == 58);
        }
        Require(tracker.Current != null && tracker.Count == 1, "A cinemática encerrou a tentativa do Godrick.");
        tracker.Observe(now.AddSeconds(114), secondPhase, null, .47);
        tracker.Observe(now.AddSeconds(115), secondPhase, null, .47);
        Require(tracker.Current.Number == 1 && tracker.Current.MinimumHealth == 47, "A troca de fase duplicou a tentativa.");
        tracker.Observe(now.AddSeconds(161), null, null, .01);
        tracker.Observe(now.AddSeconds(162), null, null, .01);
        Require(tracker.MayShowGodrickReward, "A leitura da recompensa não foi habilitada após o golpe final.");

        canvas.Clear(Color.FromArgb(24, 27, 31));
        using (var reward = new Font("Georgia", 22, FontStyle.Regular, GraphicsUnit.Pixel)) {
            canvas.DrawString("Lembrança do Enxertado", reward, Brushes.Ivory, 465, 490);
        }
        Require(reader.GetOutcome(frame) == null, "A recompensa foi aceita sem o contexto do Godrick.");
        string outcome = reader.GetOutcome(frame, true, tracker.MayShowGodrickReward);
        tracker.Observe(now.AddSeconds(170), null, outcome, null);
        Require(tracker.Current == null && tracker.Count == 1 && tracker.Latest.Outcome == "Vitória" &&
            tracker.Latest.MinimumHealth == 0, "A recompensa não fechou a tentativa original como vitória.");
    }
}
