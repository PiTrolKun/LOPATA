using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using Image = System.Windows.Controls.Image;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameStartMenu : UserControl
{
    internal const string Prefix = "ThrowingGames.StartScreen.";
    private readonly Canvas _chrome = new();
    private readonly ThrowingGameStartBackdrop _backdrop;
    private readonly Image _authorLogo = new() { Width = 150, Height = 115, Stretch = Stretch.Uniform };
    private readonly Button?[] _authorLinks = new Button?[ThrowingGameStartSettings.LinkCount];
    private readonly List<(Button Button, string Key)> _labels = [];
    private readonly Button _sound;
    private readonly Button _start;
    private readonly bool _editing;
    private ThrowingGameStartSettings? _shownLinks;
    private Func<string, string> _localize;

    internal bool Muted { get; private set; }
    internal event Action? StartRequested;
    internal event Action? RankingRequested;
    internal event Action? AboutRequested;
    internal event Action<ThrowingGameStartFrame>? FrameChanged;
    internal event Action? LinkFailed;

    internal ThrowingGameStartMenu(Func<string, string> localize, ImageSource? background, bool editing = false)
    {
        _localize = localize;
        _editing = editing;
        AutomationProperties.SetAutomationId(this, Prefix + (editing ? "Preview" : "Menu"));
        Resources.MergedDictionaries.Add(StartStyles());
        _backdrop = new ThrowingGameStartBackdrop(background, editing);
        _backdrop.FrameChanged += frame => FrameChanged?.Invoke(frame);
        _chrome.IsHitTestVisible = !_editing;
        _chrome.Focusable = false;
        var stage = new Grid
        {
            Width = ThrowingGameStartBackdrop.StageWidth, Height = ThrowingGameStartBackdrop.StageHeight,
            ClipToBounds = true, Children = { _backdrop, _chrome }
        };
        Content = new Viewbox { Child = stage, Stretch = Stretch.Uniform };
        Put(_authorLogo, 24, 23);
        Put(new Image
        {
            Width = 145, Height = 116, Stretch = Stretch.Uniform,
            Source = new BitmapImage(new Uri("pack://application:,,,/AIHub;component/Assets/lopata_brand.png"))
        }, 790, 23);

        _start = Add("Begin", 345, 280, 270, 69, () => StartRequested?.Invoke(), 24);
        _start.Background = new SolidColorBrush(Color.FromRgb(15, 85, 69));
        _start.FontWeight = FontWeights.SemiBold;
        _start.IsDefault = !editing;
        Add("Ranking", 350, 384, 260, 42, () => RankingRequested?.Invoke(), 17);
        Add("About", 311, 438, 338, 48, () => AboutRequested?.Invoke(), 17);
        AddOfficialLink("VK", "About.VkCommunity", "https://vk.ru/lopata_ai_localhub", 24, 36);
        AddOfficialLink("Telegram", "About.TelegramGroup", CommunityLinks.Telegram, 64, 36, CommunityLinks.TelegramIcon());
        AddOfficialLink("YouTube", "About.YouTubeChannel", "https://youtube.com/@lopata_ai_hub", 104, 66);
        AddOfficialLink("GitHub", "About.Repository", "https://github.com/PiTrolKun/LOPATA/releases", 174, 60);
        AddOfficialLink("Hugging Face", "About.HuggingFaceModels", "https://huggingface.co/LOPATA-AI-Hub", 238, 96);
        _sound = Add("SoundOn", 820, 576, 115, 40, ToggleSound, 14);
        Configure(localize);
    }

    internal void Update(ThrowingGameStartSettings settings, ImageSource? logo)
    {
        _backdrop.Update(settings);
        _authorLogo.Source = logo;
        _authorLogo.Visibility = logo is null ? Visibility.Collapsed : Visibility.Visible;
        if (_shownLinks is { } shown && shown.Links.SequenceEqual(settings.Links) &&
            (shown.LinkLabels ?? []).SequenceEqual(settings.LinkLabels ?? [])) return;
        _shownLinks = settings;
        for (var index = 0; index < _authorLinks.Length; index++)
        {
            if (_authorLinks[index] is { } previous) _chrome.Children.Remove(previous);
            _authorLinks[index] = null;
            if (settings.Links[index] is not { } link || !ThrowingGameStartSettings.TryGetLink(link, out var address)) continue;
            var caption = settings.LinkLabels?[index] ?? address.Host;
            var button = CreateButton(Prefix + "AuthorLink." + (index + 1), caption, () => OpenLink(address), 12, _editing);
            ((TextBlock)button.Content).TextWrapping = TextWrapping.Wrap;
            button.Width = 72;
            button.Height = 40;
            button.ToolTip = caption + Environment.NewLine + address.AbsoluteUri;
            Put(button, 345 + index * 75, 576);
            _authorLinks[index] = button;
        }
    }

    internal void Configure(Func<string, string> localize)
    {
        _localize = localize;
        foreach (var (button, key) in _labels) SetCaption(button, localize(key));
        SetCaption(_sound, localize(Prefix + (Muted ? "SoundOff" : "SoundOn")));
        _sound.ToolTip = localize(Prefix + (Muted ? "Unmute" : "Mute"));
    }

    internal void FocusStart() => _start.Focus();

    private void ToggleSound()
    {
        Muted = !Muted;
        Configure(_localize);
    }

    private Button Add(string key, double x, double y, double width, double height, Action click, double size = 14)
    {
        var button = CreateButton(Prefix + key, _localize(Prefix + key), click, size, _editing);
        button.Width = width;
        button.Height = height;
        Put(button, x, y);
        _labels.Add((button, Prefix + key));
        return button;
    }

    private void AddOfficialLink(string label, string description, string url, double x, double width, UIElement? icon = null)
    {
        var uri = new Uri(url);
        var button = CreateButton(Prefix + "Link." + label.Replace(" ", ""), label, () => OpenLink(uri), 13, _editing);
        button.Width = width;
        button.Height = 36;
        button.Padding = new Thickness(3);
        if (icon is not null) button.Content = icon;
        button.ToolTip = _localize(description);
        AutomationProperties.SetHelpText(button, url);
        Put(button, x, 578);
    }

    private void OpenLink(Uri uri)
    {
        if (_editing) return;
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Trace.TraceWarning("Throwing game menu link: {0}", error.GetType().Name);
            LinkFailed?.Invoke();
        }
    }

    private void Put(FrameworkElement element, double x, double y)
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
        _chrome.Children.Add(element);
    }

    internal static Button CreateButton(string id, string caption, Action click, double fontSize = 15, bool preview = false)
    {
        var button = new Button { FontSize = fontSize, Focusable = !preview, IsTabStop = !preview };
        button.SetResourceReference(StyleProperty, "ThrowingGameStartButton");
        AutomationProperties.SetAutomationId(button, id);
        SetCaption(button, caption);
        button.Click += (_, _) => click();
        return button;
    }

    private static void SetCaption(Button button, string caption)
    {
        button.Content = new TextBlock { Text = caption, TextTrimming = TextTrimming.CharacterEllipsis };
        AutomationProperties.SetName(button, caption);
    }

    internal static ResourceDictionary StartStyles() =>
        new() { Source = new Uri("/AIHub;component/Controls/ThrowingGames/ThrowingGameStartStyles.xaml", UriKind.Relative) };

    internal static BitmapSource? LoadImage(string? path, int width = 1920)
    {
        if (path is null) return null;
        using var input = File.OpenRead(path);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = width;
        image.StreamSource = input;
        image.EndInit();
        image.Freeze();
        return image;
    }

    internal static bool IsReadError(Exception error) => error is IOException or InvalidDataException
        or UnauthorizedAccessException or NotSupportedException or FormatException or ArgumentException
        or System.Text.Json.JsonException;

    internal static (ThrowingGameStartSettings Settings, ImageSource? Background, ImageSource? Logo, bool Failed)
        ReadVisuals(ThrowingGameProjects store, ThrowingGameProject project)
    {
        var failed = false;
        var settings = Read(() => store.LoadStartScreen(project.Id)) ?? ThrowingGameStartSettings.Default;
        var background = Read(() => LoadImage(store.GetWorldImagePath(project)));
        var logo = Read(() => LoadImage(store.StartLogoPath(project.Id, settings), 400));
        return (settings, background, logo, failed);

        T? Read<T>(Func<T?> load) where T : class
        {
            try { return load(); }
            catch (Exception error) when (IsReadError(error))
            {
                Trace.TraceWarning("Throwing game start screen: {0}", error.GetType().Name);
                failed = true;
                return null;
            }
        }
    }
}
