using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AIHub.Services;
using AIHub.Services.ThrowingGames;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextBox = System.Windows.Controls.TextBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameStartWindow : Window
{
    private const string Prefix = ThrowingGameStartMenu.Prefix;
    private readonly Func<string, string> _localize;
    private readonly ThrowingGameProjects _store;
    private readonly string _projectId;
    internal Func<ThrowingGameStartWindow, bool, string, Task<string?>> Launch { private get; set; }
    private readonly ThrowingGameStartMenu _menu;
    private readonly ContentControl _page = new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch
    };
    private readonly TextBlock _status = Text(string.Empty, 14);
    private ThrowingGamePlayPage? _gamePage;
    private string? _returnStatus;
    private bool _preparing;
    internal bool IsOpen { get; private set; } = true;
    internal bool IsPlaying => _gamePage is not null;
    internal string ProjectId => _projectId;

    internal ThrowingGameStartWindow(Func<string, string> localize, ThrowingGameProjects store,
        ThrowingGameProject project, Func<ThrowingGameStartWindow, bool, string, Task<string?>> play)
    {
        _localize = localize;
        _store = store;
        _projectId = project.Id;
        Launch = play;
        Title = string.Format(CultureInfo.CurrentCulture, _localize("ThrowingGames.Game.Title"), project.Title);
        Width = 1040;
        Height = 730;
        MinWidth = 540;
        MinHeight = 390;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Brushes.Black;
        AutomationProperties.SetAutomationId(this, Prefix + "Window");
        Resources.MergedDictionaries.Add(ThrowingGameStartMenu.StartStyles());

        var (settings, background, logo, failed) = ThrowingGameStartMenu.ReadVisuals(store, project);
        _menu = new ThrowingGameStartMenu(localize, background);
        _menu.Update(settings, logo);
        _menu.StartRequested += () => _ = BeginAsync();
        _menu.RankingRequested += ShowRanking;
        _menu.AboutRequested += ShowCreation;
        _menu.LinkFailed += () => SetStatus("LinkFailed");

        var root = new DockPanel();
        DockPanel.SetDock(_status, Dock.Bottom);
        _status.Margin = new Thickness(14, 5, 14, 8);
        _status.Foreground = Brushes.Gold;
        AutomationProperties.SetAutomationId(_status, Prefix + "GameStatus");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        root.Children.Add(_status);
        root.Children.Add(_page);
        Content = root;
        ReturnToMenu();
        if (failed) SetStatus("ReadFailed");
        Loaded += (_, _) => _menu.FocusStart();
        PreviewKeyDown += OnKeyDown;
        Closed += (_, _) =>
        {
            IsOpen = false;
            StopPlay();
        };
    }

    private async Task BeginAsync()
    {
        if (_preparing || !IsOpen) return;
        _preparing = true;
        _menu.IsEnabled = false;
        SetStatus("Preparing");
        try
        {
            var name = ReadRanking()?.Player ?? ThrowingGameRanking.WindowsName;
            SetStatus(await Launch(this, _menu.Muted, name));
        }
        catch (Exception error) when (ThrowingGameStartMenu.IsReadError(error) || error is InvalidOperationException)
        {
            Trace.TraceWarning("Throwing game start: {0}", error);
            SetStatus("ThrowingGames.ProjectHub.GameUnavailable");
        }
        finally
        {
            _preparing = false;
            _menu.IsEnabled = true;
            if (IsVisible && ReferenceEquals(_page.Content, _menu)) _menu.FocusStart();
        }
    }

    internal void ShowPlay(ThrowingGamePlayPage game)
    {
        _gamePage = game;
        SetStatus(null);
        _page.Content = game;
    }

    internal void PlayMusic(ThrowingGameMusicPlaylist playlist) => _gamePage?.SetMusic(playlist);

    internal void ReportRankingFailure() => _returnStatus = "RankingFailed";

    internal void ReturnToMenu()
    {
        StopPlay();
        _page.Content = _menu;
        SetStatus(_returnStatus);
        _returnStatus = null;
        _menu.FocusStart();
    }

    private void StopPlay()
    {
        _gamePage?.Dispose();
        _gamePage = null;
    }

    private void ShowRanking()
    {
        var body = CreatePage("Ranking");
        var ranking = ReadRanking();
        var player = Text(string.Format(CultureInfo.CurrentCulture, T("Player"), ranking?.Player ?? ThrowingGameRanking.WindowsName), 16);
        AutomationProperties.SetAutomationId(player, Prefix + "Player");
        var nameActions = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        var changeName = Command("EditName", () => OpenNameEditor());
        changeName.IsEnabled = ranking is not null;
        nameActions.Children.Add(changeName);
        player.Margin = new Thickness(0, 0, 0, 8);
        body.Children.Add(player);
        body.Children.Add(nameActions);
        if (ranking is not null)
        {
            var results = new Grid
            {
                ColumnDefinitions =
                {
                    new ColumnDefinition { Width = new GridLength(65) }, new ColumnDefinition(),
                    new ColumnDefinition { Width = new GridLength(155) }
                }
            };
            AutomationProperties.SetAutomationId(results, Prefix + "RankingTable");
            AddRow(T("Place"), T("PlayerColumn"), T("Points"), true);
            var rank = 0;
            foreach (var score in ranking.OrderedScores)
                AddRow((++rank).ToString(CultureInfo.CurrentCulture), score.Player, score.Score.ToString("N0", CultureInfo.CurrentCulture));
            body.Children.Add(results);

            void AddRow(string place, string name, string points, bool header = false)
            {
                var row = results.RowDefinitions.Count;
                results.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                AddCell(place, 0);
                AddCell(name, 1);
                AddCell(points, 2);

                void AddCell(string value, int column)
                {
                    var cell = Text(value, 16, header);
                    cell.Margin = new Thickness(4, 5, 8, 5);
                    Grid.SetRow(cell, row);
                    Grid.SetColumn(cell, column);
                    results.Children.Add(cell);
                }
            }
        }

        void OpenNameEditor()
        {
            var input = new TextBox
            {
                Width = 205, MinHeight = 32, MaxLength = ThrowingGameRanking.MaxNameLength,
                Text = ranking!.Player, Padding = new Thickness(5), Margin = new Thickness(0, 0, 8, 0)
            };
            AutomationProperties.SetAutomationId(input, Prefix + "NameInput");
            AutomationProperties.SetName(input, T("PlayerColumn"));
            nameActions.Children.Clear();
            nameActions.Children.Add(input);
            nameActions.Children.Add(Command("SaveName", Save));
            input.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                Save();
            };
            input.Focus();
            input.SelectAll();

            void Save()
            {
                var name = input.Text.Trim();
                if (!ThrowingGameRanking.ValidName(name))
                {
                    SetStatus("InvalidName");
                    return;
                }
                try
                {
                    _store.RenamePlayer(_projectId, name);
                    ShowRanking();
                }
                catch (Exception error) when (ThrowingGameStartMenu.IsReadError(error))
                {
                    Trace.TraceWarning("Throwing game player name: {0}", error.GetType().Name);
                    SetStatus("RankingFailed");
                }
            }
        }
    }

    private ThrowingGameRanking? ReadRanking()
    {
        try { return _store.LoadRanking(_projectId); }
        catch (Exception error) when (ThrowingGameStartMenu.IsReadError(error))
        {
            Trace.TraceWarning("Throwing game ranking: {0}", error.GetType().Name);
            SetStatus("RankingFailed");
            return null;
        }
    }

    private void ShowCreation()
    {
        var body = CreatePage("About");
        foreach (var group in ScenarioNavigationCatalog.Children(ScenarioNavigationCatalog.Creation))
        {
            var title = Text(_localize(group.TitleKey), 19, true);
            title.Margin = new Thickness(0, 13, 0, 4);
            body.Children.Add(title);
            foreach (var scenario in ScenarioNavigationCatalog.ScenarioCards(group.Id))
            {
                var description = string.Format(CultureInfo.CurrentCulture, T("CreationDescription"),
                    _localize(scenario.TitleKey), _localize(scenario.DescriptionKey));
                var text = Text(description, 15);
                text.Margin = new Thickness(0, 0, 0, 7);
                body.Children.Add(text);
            }
        }
    }

    private StackPanel CreatePage(string title)
    {
        SetStatus(null);
        var layout = new DockPanel { Margin = new Thickness(26), Background = new SolidColorBrush(Color.FromRgb(17, 24, 39)) };
        AutomationProperties.SetAutomationId(layout, Prefix + title + "Page");
        var header = new StackPanel { Margin = new Thickness(18, 14, 18, 8) };
        var back = Command("Back", ReturnToMenu);
        header.Children.Add(back);
        var heading = Text(T(title), 25, true);
        heading.Margin = new Thickness(0, 9, 0, 0);
        header.Children.Add(heading);
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        var body = new StackPanel { Margin = new Thickness(18, 6, 18, 16) };
        layout.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        _page.Content = layout;
        back.Focus();
        return body;
    }

    private Button Command(string key, Action click)
    {
        var button = ThrowingGameStartMenu.CreateButton(Prefix + key, T(key), click);
        button.MinHeight = 34;
        button.HorizontalAlignment = HorizontalAlignment.Left;
        return button;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        if (e.IsRepeat) return;
        if (ReferenceEquals(_page.Content, _menu)) Close();
        else ReturnToMenu();
    }

    private string T(string key) => _localize(Prefix + key);

    private void SetStatus(string? key)
    {
        _status.Text = key is null ? string.Empty
            : key.StartsWith("ThrowingGames.", StringComparison.Ordinal) ? _localize(key) : T(key);
        _status.Visibility = key is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private static TextBlock Text(string text, double size, bool bold = false) => new()
    {
        Text = text, Foreground = Brushes.White, FontSize = size, TextWrapping = TextWrapping.Wrap,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal
    };
}
