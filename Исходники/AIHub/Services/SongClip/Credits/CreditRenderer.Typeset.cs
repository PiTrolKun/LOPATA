using AIHub.Services.LyricVideo;
using System.Globalization;
using System.Text.RegularExpressions;
using SkiaSharp;
using static System.Math;

namespace AIHub.Services.SongClip.Credits;

internal sealed record Slate(string Kicker, string Title, string Lower = "", string Note = "", int Build = 40, int Mode = 0, int Speed = 100)
{
    string[] VisibleRows => new[] { Kicker, Title, Lower, Note }.Where(r => !string.IsNullOrWhiteSpace(r)).ToArray();
    public int Rows => VisibleRows.Length;
    public int Symbols => VisibleRows.Sum(r => StringInfo.ParseCombiningCharacters(Regex.Replace(r, @"\s+", "")).Length);
    // 0.45 s to focus, 15 visible symbols/s, 0.20 s to switch rows. Round up once.
    public int Hold
    {
        get
        {
            int units = Max(120, 27 + 4 * Symbols + 12 * (Rows - 1)); // sixtieths of a second
            return (int)Ceiling(units * CreditRenderer.Fps * 100d / (60 * Math.Clamp(Speed, 50, 200)));
        }
    }
    public int Interval => Build + Hold;
}
internal static partial class CreditRenderer
{
    internal const int W = 1920, H = 1080, Fps = 24;
    internal static SKBitmap Blank() => new(W, H, SKColorType.Bgra8888, SKAlphaType.Premul);
    static SKTypeface Face(string file) => SKTypeface.FromFile(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), file))
        ?? SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default;
    static readonly SKTypeface text = Face("seguisb.ttf");
    static readonly SKTypeface cap = Face("segoeui.ttf");
    static readonly SKTypeface mark = Face("bahnschrift.ttf");
    static readonly SKColor glow = new(97, 251, 170), white = new(229, 255, 242), pale = new(170, 225, 199);
    static SKBitmap Typeset(Slate s)
    {
        var b = Blank();
        using var c = new SKCanvas(b); c.Clear(SKColors.Transparent);
        using var p = new SKPaint { IsAntialias = true };
        void Line(string str, float y, float size, SKTypeface face, SKColor color, float tracking = 0, bool ornament = false)
        {
            if (str.Length == 0) return;
            using var font = new SKFont(face, size) { Hinting = SKFontHinting.None, Subpixel = true, Edging = SKFontEdging.Antialias };
            if (!font.ContainsGlyphs(str))
            {
                // Use the same mixed-script font fallback as the opening title.
                using var mixed = new SceneDrawing();
                mixed.Text(c, str, W * .5f, y + size * .33f, Min(size, 1500f / Max(1, StringInfo.ParseCombiningCharacters(str).Length)), color, true);
                return;
            }
            if (str.Any(char.IsSurrogate) || StringInfo.ParseCombiningCharacters(str).Length != str.Length) tracking = 0;
            float total = font.MeasureText(str, out SKRect bounds) + (str.Length - 1) * tracking;
            if (total > 1530)
            {
                float scale = 1510 / total;
                font.Size *= scale;
                tracking *= scale;
                total = font.MeasureText(str, out bounds) + (str.Length - 1) * tracking;
            }
            float x = (W - total) * .5f;
            float bl = y - bounds.MidY;
            if (ornament)
            {
                for (int i = 0; i < 2; i++)
                {
                    c.Save();
                    if (i == 1) { c.Translate(W, 0); c.Scale(-1, 1); }
                    p.Color = glow;
                    using var sh = SKShader.CreateLinearGradient(new SKPoint(x - 150, y), new SKPoint(x - 36, y),
                       new[] { glow.WithAlpha(0), glow.WithAlpha(200) }, null, SKShaderTileMode.Clamp);
                    p.Shader = sh;
                    c.DrawRect(x - 150, y - 1, 109, 2, p); p.Shader = null;
                    c.DrawRect(x - 34, y - 2, 4, 4, p);
                    c.Restore();
                }
            }
            p.Color = color;
            if (tracking == 0) c.DrawText(str, W * .5f, bl, SKTextAlign.Center, font, p);
            else foreach (char ch in str)
            {
                c.DrawText(ch.ToString(), x, bl, SKTextAlign.Left, font, p);
                x += font.MeasureText(ch.ToString()) + tracking;
            }
        }
        void Header(float y) => Line(s.Kicker.ToUpperInvariant(), y, 37, text, glow, 6, true);
        if (s.Mode == 1)
        {
            Header(432); Line(s.Title, 590, 194, mark, white, 16);
        }
        else if (s.Mode == 2)
        {
            bool three = s.Note != "";
            Header(three ? 368 : 425);
            float y = three ? 485 : 545;
            Line(s.Title, y, 87, text, white); Line(s.Lower, y + 115, 87, text, white);
            Line(s.Note, y + 230, 87, text, white);
        }
        else if (s.Mode == 3)
        {
            Header(355); Line(s.Title, 490, 138, text, white);
            Line(s.Lower, 627, 64, cap, white); Line(s.Note, 724, 42, text, glow, 1);
        }
        else if (s.Note.Length > 0)
        {
            Header(386); Line(s.Title, 516, 106, text, white);
            Line(s.Lower, 633, 62, cap, white); Line(s.Note, 720, 45, cap, pale);
        }
        else if (s.Lower.Length > 0)
        {
            Header(420); Line(s.Title, 549, 100, text, white); Line(s.Lower, 664, 59, cap, pale);
        }
        else
        {
            Header(458); Line(s.Title, 587, 118, text, white);
        }
        c.Flush(); return b;
    }
}
