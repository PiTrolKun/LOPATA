using System.Globalization;
using System.Windows;
using System.Windows.Media;
using AIHub.Models;
using Point = System.Windows.Point;
using Pen = System.Windows.Media.Pen;

namespace AIHub.Controls.LivingArcade;

public sealed partial class LivingArcadeGameHost
{
    private static readonly Typeface FeedbackTypeface = new(new System.Windows.Media.FontFamily("Segoe UI"),
        FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly SolidColorBrush FeedbackBackground = CreateFeedbackBackground();
    private Func<string, string>? _feedbackLocalize;
    private Func<string>? _feedbackLanguage;
    private double _stageBannerSeconds;
    private string _stageNumberText = "", _stageTitleText = "", _pickupLabelText = "", _pickupLanguage = "";
    private LivingArcadeBonusFeedback? _pickupFeedback;
    private FeedbackText? _stageNumberLayout, _stageTitleLayout, _pickupLayout;

    internal void ConfigureFeedback(Func<string, string> localize, Func<string> language)
    {
        _feedbackLocalize = localize;
        _feedbackLanguage = language;
    }

    internal void ShowStageAnnouncement(string number, string title, bool fanfare)
    {
        _stageNumberText = number;
        _stageTitleText = title;
        _stageBannerSeconds = 2.45;
        if (fanfare) Audio.Play("stage_enter");
        InvalidateVisual();
    }

    private void DrawBattleFeedback(DrawingContext dc, LivingArcadeSnapshot snapshot)
    {
        var viewportWidth = ActualWidth;
        var height = Math.Min(viewportWidth * .88, ActualHeight);
        var top = (ActualHeight - height) / 2;
        if (viewportWidth < 100 || height < 90) return;

        if (_stageBannerSeconds > 0)
        {
            var maxText = Math.Max(60, Math.Min(viewportWidth - 48, height * .74));
            var number = Layout(ref _stageNumberLayout, _stageNumberText, 12, maxText, "#82DFFF");
            var title = Layout(ref _stageTitleLayout, _stageTitleText, Math.Clamp(height / 22, 16, 25), maxText, "#F4F7FF");
            var width = Math.Max(number.Width, title.Width) + 32;
            var y = top + Math.Clamp(height * .034, 7, 18);
            var panel = new Rect((viewportWidth - width) / 2, y, width, number.Height + title.Height + 19);
            dc.PushOpacity(Math.Min(1, _stageBannerSeconds / .42));
            dc.DrawRoundedRectangle(FeedbackBackground, new Pen(Brush("#6B91B6"), 1), panel, 10, 10);
            dc.DrawText(number, new((viewportWidth - number.Width) / 2, y + 7));
            dc.DrawText(title, new((viewportWidth - title.Width) / 2, y + number.Height + 8));
            dc.Pop();
        }

        if (snapshot.RecentBonus is not { } pickup || snapshot.BonusFeedbackSeconds <= .45
            || _feedbackLocalize is not { } localize || _feedbackLanguage is not { } language) return;
        var locale = language();
        if (!ReferenceEquals(pickup, _pickupFeedback) || locale != _pickupLanguage)
        {
            _pickupFeedback = pickup;
            _pickupLanguage = locale;
            _pickupLabelText = LivingArcadeHud.PickupLabel(localize, pickup, locale);
        }
        if (_pickupLabelText.Length == 0) return;
        var accent = pickup.IsNegative ? "#FFABA6" : pickup.HealthRestored > 0 ? "#89F5AC" : "#C2E8FF";
        var caption = Layout(ref _pickupLayout, _pickupLabelText, Math.Clamp(height / 32, 13, 17),
            Math.Max(48, Math.Min(viewportWidth - 36, height * .72)), accent);
        var hero = ProjectWorld(snapshot.PlayerX, snapshot.PlayerY, (viewportWidth - height) / 2, height, height);
        var widthWithPadding = caption.Width + 22;
        var x = Math.Clamp(hero.X - widthWithPadding / 2, 6, Math.Max(6, viewportWidth - widthWithPadding - 6));
        var rise = 12 * (1 - Math.Clamp(snapshot.BonusFeedbackSeconds / 3, 0, 1));
        var yNearHero = top + Math.Max(4, hero.Y - Math.Clamp(height * .034, 14, 35) - caption.Height - 11 - rise);
        var pill = new Rect(new Point(x, yNearHero), new System.Windows.Size(widthWithPadding, caption.Height + 9));
        dc.PushOpacity(Math.Clamp((snapshot.BonusFeedbackSeconds - .45) / .42, 0, 1));
        dc.DrawRoundedRectangle(FeedbackBackground, new Pen(Brush(accent), 1), pill, 8, 8);
        dc.DrawText(caption, new(x + 11, yNearHero + 4));
        dc.Pop();
    }

    private FormattedText Layout(ref FeedbackText? cache, string text, double fontSize, double maximumWidth, string color)
    {
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (cache is { } entry && (entry.Text, entry.FontSize, entry.MaximumWidth, entry.Color, entry.Dpi)
            == (text, fontSize, maximumWidth, color, dpi)) return entry.Layout;
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, System.Windows.FlowDirection.LeftToRight,
            FeedbackTypeface, fontSize, Brush(color), dpi)
        { MaxTextWidth = maximumWidth, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
        cache = new(text, fontSize, maximumWidth, color, dpi, formatted);
        return formatted;
    }

    private sealed record FeedbackText(string Text, double FontSize, double MaximumWidth, string Color, double Dpi,
        FormattedText Layout);

    private static SolidColorBrush CreateFeedbackBackground()
    {
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(238, 17, 26, 40));
        brush.Freeze();
        return brush;
    }
}
