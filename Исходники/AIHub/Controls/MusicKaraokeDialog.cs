using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AIHub.Models;
using TextBox = System.Windows.Controls.TextBox;
using Orientation = System.Windows.Controls.Orientation;

namespace AIHub.Controls;

internal enum MusicKaraokeChoice { Cancel, Result, Intent }

internal static class MusicKaraokeDialog
{
    internal static MusicKaraokeChoice Confirm(DependencyObject parent, Func<string, string> localize)
    {
        var window = Create(parent, localize("Music.Karaoke.GenerationTitle"), "Music.Karaoke.Confirm");
        var panel = new StackPanel { Margin = new(20) };
        panel.Children.Add(MusicWishUi.Text(localize("Music.Karaoke.GenerationWarning")));
        var actions = new WrapPanel();
        panel.Children.Add(actions);
        var choice = MusicKaraokeChoice.Cancel;
        Add("Music.Karaoke.UseResult", MusicKaraokeChoice.Result);
        Add("Music.Karaoke.UseIntent", MusicKaraokeChoice.Intent);
        var cancel = MusicWishUi.Button(localize("Music.Wishes.Cancel"), "Music.Karaoke.Choose.Cancel", () => window.DialogResult = false);
        cancel.IsCancel = true;
        actions.Children.Add(cancel);
        window.Content = panel;
        return window.ShowDialog() == true ? choice : MusicKaraokeChoice.Cancel;

        void Add(string key, MusicKaraokeChoice value) =>
            actions.Children.Add(MusicWishUi.Button(localize(key), "Music.Karaoke.Choose." + value, () =>
            { choice = value; window.DialogResult = true; }));
    }

    internal static string? VocalEvent(DependencyObject parent, Func<string, string> localize)
    {
        var window = Create(parent, localize("Music.LyricsPerformance.Mark"), "Music.Karaoke.VocalEvent");
        var panel = new StackPanel { Margin = new(20) };
        panel.Children.Add(MusicWishUi.Text(localize("Music.LyricsPerformance.EventName")));
        var name = new TextBox { MaxLength = 100, Margin = new(0, 4, 0, 6) };
        System.Windows.Automation.AutomationProperties.SetName(name, localize("Music.LyricsPerformance.EventName"));
        panel.Children.Add(name);
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(actions);
        var save = MusicWishUi.Button(localize("Music.LyricsPerformance.Mark"), "Music.Karaoke.Mark", () => window.DialogResult = true);
        save.IsDefault = true;
        save.IsEnabled = false;
        name.TextChanged += (_, _) => save.IsEnabled = MusicLyricsPerformance.ValidText(Value(), 100);
        var cancel = MusicWishUi.Button(localize("Music.Wishes.Cancel"), "Music.Karaoke.CancelEvent", () => window.DialogResult = false);
        cancel.IsCancel = true;
        actions.Children.Add(save); actions.Children.Add(cancel);
        window.Content = panel;
        window.Loaded += (_, _) => Keyboard.Focus(name);
        return window.ShowDialog() == true ? Value() : null;
        string Value() => name.Text.Trim().Trim('[', ']').Trim();
    }

    private static Window Create(DependencyObject parent, string title, string id)
    {
        var window = new Window { ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false };
        MusicWishUi.PrepareWindow(window, title, id, 435);
        var owner = Window.GetWindow(parent);
        if (owner?.IsLoaded == true) window.Owner = owner;
        else window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        window.MinHeight = 0;
        window.SizeToContent = SizeToContent.Height;
        return window;
    }
}
