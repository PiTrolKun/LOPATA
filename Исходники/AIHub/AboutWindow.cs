using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace AIHub;

public sealed class AboutWindow : Window
{
    public AboutWindow(Window owner, string productName, string version, Func<string, string> text, Action updates,
        Action? standChecks = null)
    {
        Owner = owner;
        Resources = owner.Resources;
        Icon = owner.Icon;
        Title = text("About.Title");
        Width = Math.Min(860, SystemParameters.WorkArea.Width);
        Height = Math.Min(700, SystemParameters.WorkArea.Height);
        MinWidth = 460; MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "PanelBrush");
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        var root = new DockPanel { Margin = new Thickness(24) };
        Content = root;
        var close = new Button { Content = text("About.Close"), IsCancel = true,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        close.SetResourceReference(StyleProperty, "SecondaryButtonStyle");
        close.Click += (_, _) => Close();
        DockPanel.SetDock(close, Dock.Bottom); root.Children.Add(close);
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
        var panel = new StackPanel();
        root.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        panel.Children.Add(new TextBlock { Text = productName + "  " + version, FontSize = 24, FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        var links = new WrapPanel { Margin = new Thickness(0, 0, 0, 16) };
        panel.Children.Add(links);
        AddButton("About.Author", () => OpenLink("https://github.com/PiTrolKun"), "https://github.com/PiTrolKun");
        // VK geometry from Simple Icons (CC0); original terms are bundled in Licenses/texts.
        var vkIcon = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("m9.489.004.729-.003h3.564l.73.003.914.01.433.007.418.011.403.014.388.016.374.021.36.025.345.03.333.033c1.74.196 2.933.616 3.833 1.516.9.9 1.32 2.092 1.516 3.833l.034.333.029.346.025.36.02.373.025.588.012.41.013.644.009.915.004.98-.001 3.313-.003.73-.01.914-.007.433-.011.418-.014.403-.016.388-.021.374-.025.36-.03.345-.033.333c-.196 1.74-.616 2.933-1.516 3.833-.9.9-2.092 1.32-3.833 1.516l-.333.034-.346.029-.36.025-.373.02-.588.025-.41.012-.644.013-.915.009-.98.004-3.313-.001-.73-.003-.914-.01-.433-.007-.418-.011-.403-.014-.388-.016-.374-.021-.36-.025-.345-.03-.333-.033c-1.74-.196-2.933-.616-3.833-1.516-.9-.9-1.32-2.092-1.516-3.833l-.034-.333-.029-.346-.025-.36-.02-.373-.025-.588-.012-.41-.013-.644-.009-.915-.004-.98.001-3.313.003-.73.01-.914.007-.433.011-.418.014-.403.016-.388.021-.374.025-.36.03-.345.033-.333c.196-1.74.616-2.933 1.516-3.833.9-.9 2.092-1.32 3.833-1.516l.333-.034.346-.029.36-.025.373-.02.588-.025.41-.012.644-.013.915-.009ZM6.79 7.3H4.05c.13 6.24 3.25 9.99 8.72 9.99h.31v-3.57c2.01.2 3.53 1.67 4.14 3.57h2.84c-.78-2.84-2.83-4.41-4.11-5.01 1.28-.74 3.08-2.54 3.51-4.98h-2.58c-.56 1.98-2.22 3.78-3.8 3.95V7.3H10.5v6.92c-1.6-.4-3.62-2.34-3.71-6.92Z"),
            Width = 24, Height = 24, Stretch = Stretch.Uniform,
            Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0, 119, 255))
        };
        AddIconLink("About.VkCommunity", vkIcon, "https://vk.ru/lopata_ai_localhub");
        AddIconLink("About.TelegramGroup", CommunityLinks.TelegramIcon(), CommunityLinks.Telegram);
        // YouTube geometry from the same Simple Icons revision (CC0).
        var youtubeIcon = new Canvas { Width = 24, Height = 24 };
        youtubeIcon.Children.Add(new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M23.498 6.186a3.016 3.016 0 0 0-2.122-2.136C19.505 3.545 12 3.545 12 3.545s-7.505 0-9.377.505A3.017 3.017 0 0 0 .502 6.186C0 8.07 0 12 0 12s0 3.93.502 5.814a3.016 3.016 0 0 0 2.122 2.136c1.871.505 9.376.505 9.376.505s7.505 0 9.377-.505a3.015 3.015 0 0 0 2.122-2.136C24 15.93 24 12 24 12s0-3.93-.502-5.814zM9.545 15.568V8.432L15.818 12l-6.273 3.568z"),
            Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 0, 51))
        });
        youtubeIcon.Children.Add(new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M9.545 15.568V8.432L15.818 12Z"), Fill = System.Windows.Media.Brushes.White
        });
        AddIconLink("About.YouTubeChannel", youtubeIcon, "https://youtube.com/@lopata_ai_hub?si=dYbvJ3S6E-qbqjc0");
        // Bilibili geometry from the same Simple Icons revision (CC0).
        var bilibiliIcon = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M17.813 4.653h.854c1.51.054 2.769.578 3.773 1.574 1.004.995 1.524 2.249 1.56 3.76v7.36c-.036 1.51-.556 2.769-1.56 3.773s-2.262 1.524-3.773 1.56H5.333c-1.51-.036-2.769-.556-3.773-1.56S.036 18.858 0 17.347v-7.36c.036-1.511.556-2.765 1.56-3.76 1.004-.996 2.262-1.52 3.773-1.574h.774l-1.174-1.12a1.234 1.234 0 0 1-.373-.906c0-.356.124-.658.373-.907l.027-.027c.267-.249.573-.373.92-.373.347 0 .653.124.92.373L9.653 4.44c.071.071.134.142.187.213h4.267a.836.836 0 0 1 .16-.213l2.853-2.747c.267-.249.573-.373.92-.373.347 0 .662.151.929.4.267.249.391.551.391.907 0 .355-.124.657-.373.906zM5.333 7.24c-.746.018-1.373.276-1.88.773-.506.498-.769 1.13-.786 1.894v7.52c.017.764.28 1.395.786 1.893.507.498 1.134.756 1.88.773h13.334c.746-.017 1.373-.275 1.88-.773.506-.498.769-1.129.786-1.893v-7.52c-.017-.765-.28-1.396-.786-1.894-.507-.497-1.134-.755-1.88-.773zM8 11.107c.373 0 .684.124.933.373.25.249.383.569.4.96v1.173c-.017.391-.15.711-.4.96-.249.25-.56.374-.933.374s-.684-.125-.933-.374c-.25-.249-.383-.569-.4-.96V12.44c0-.373.129-.689.386-.947.258-.257.574-.386.947-.386zm8 0c.373 0 .684.124.933.373.25.249.383.569.4.96v1.173c-.017.391-.15.711-.4.96-.249.25-.56.374-.933.374s-.684-.125-.933-.374c-.25-.249-.383-.569-.4-.96V12.44c.017-.391.15-.711.4-.96.249-.249.56-.373.933-.373Z"),
            Width = 24, Height = 24,
            Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0, 161, 214))
        };
        AddIconLink("About.BilibiliChannel", bilibiliIcon, "https://space.bilibili.com/3744986772278590");
        var huggingFaceLogo = new BitmapImage();
        huggingFaceLogo.BeginInit();
        huggingFaceLogo.UriSource = new Uri("pack://application:,,,/AIHub;component/Assets/hugging-face.png");
        huggingFaceLogo.DecodePixelWidth = 96;
        huggingFaceLogo.EndInit();
        var huggingFaceIcon = new System.Windows.Controls.Image { Source = huggingFaceLogo, Width = 24, Height = 24 };
        RenderOptions.SetBitmapScalingMode(huggingFaceIcon, BitmapScalingMode.HighQuality);
        AddIconLink("About.HuggingFaceModels", huggingFaceIcon, "https://huggingface.co/LOPATA-AI-Hub");
        AddButton("About.Repository", () => OpenLink("https://github.com/PiTrolKun/LOPATA/releases"), "https://github.com/PiTrolKun/LOPATA/releases");
        AddButton("About.AceMusic", () => OpenLink("https://acemusic.ai"), "https://acemusic.ai");
        AddButton("Updates.Check", updates);
        if (standChecks != null) AddButton("Stand.Title", standChecks, text("Stand.Intro"));
        foreach (var key in new[] { "Intro", "Choice", "Control" }) panel.Children.Add(Paragraph("About." + key));
        var guideHeading = Paragraph("About.GuideTitle");
        guideHeading.FontWeight = FontWeights.SemiBold;
        panel.Children.Add(guideHeading);
        foreach (var key in new[]
                 {
                     "Start", "Navigation", "Images", "Generation", "Character3D", "Vector", "Video",
                     "Music", "GameSounds", "OneC", "Literary", "Import", "Sending",
                     "Sources", "Memory", "Prompts", "Office", "SpeechAssets", "SoundWorkshop", "FileTools",
                     "ImageUtility", "Capture", "Shell", "Voice", "Experiments", "Finance",
                     "Background", "Stop", "Reports", "Updates"
                 })
        {
            var section = new Expander
            {
                Header = new TextBlock { Text = text("About.Guide." + key + "Title"), TextWrapping = TextWrapping.Wrap },
                Content = Paragraph("About.Guide." + key),
                IsExpanded = false,
                Margin = new Thickness(0, 0, 0, 10),
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            section.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
            panel.Children.Add(section);
        }
        var details = new StackPanel { Margin = new Thickness(0, 12, 12, 0) };
        foreach (var key in new[] { "Why", "Tasks", "Hardware", "Local", "Trust", "Future", "Open" })
        {
            var heading = Paragraph("About." + key + "Title");
            heading.FontWeight = FontWeights.SemiBold; heading.Margin = new Thickness(0, 12, 0, 6);
            details.Children.Add(heading); details.Children.Add(Paragraph("About." + key));
        }
        details.Children.Add(Paragraph("About.Status"));
        var expander = new Expander { Header = new TextBlock { Text = text("About.More"), TextWrapping = TextWrapping.Wrap },
            Content = details, IsExpanded = false, Margin = new Thickness(0, 8, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Stretch };
        expander.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        panel.Children.Add(expander);

        TextBlock Paragraph(string key)
        {
            var block = new TextBlock { Text = text(key), TextWrapping = TextWrapping.Wrap,
                FontSize = 15, Margin = new Thickness(0, 0, 0, 12) };
            block.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            return block;
        }
        void AddIconLink(string key, UIElement icon, string url)
        {
            var label = text(key);
            var button = new Button
            {
                Content = icon, Width = 44, MinWidth = 44,
                Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(0, 0, 8, 8),
                ToolTip = label + "\n" + url
            };
            button.SetResourceReference(StyleProperty, "SecondaryButtonStyle");
            AutomationProperties.SetName(button, label);
            AutomationProperties.SetAutomationId(button, key);
            AutomationProperties.SetHelpText(button, url);
            button.Click += (_, _) => OpenLink(url);
            links.Children.Add(button);
        }
        void AddButton(string key, Action action, string? tooltip = null)
        {
            var button = new Button { Content = text(key), Margin = new Thickness(0, 0, 8, 8), ToolTip = tooltip };
            AutomationProperties.SetAutomationId(button, key);
            button.SetResourceReference(StyleProperty, "SecondaryButtonStyle");
            button.Click += (_, _) => action(); links.Children.Add(button);
        }
        void OpenLink(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception)
            {
                System.Windows.MessageBox.Show(this, text("About.LinkFailed") + "\n\n" + url, text("About.Title"),
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
    }
}
