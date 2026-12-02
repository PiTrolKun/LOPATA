using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Key = System.Windows.Input.Key;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGamesStartControl : UserControl
{
    private const string AutomationPrefix = "ThrowingGames.Start";
    private readonly Button _continue;
    private readonly Action<Func<string, string>> _configure;

    internal ThrowingGamesStartControl(Func<string, string> localize, Action<string?> startNew, Action continueProject,
        Action back, Action home, bool canContinue)
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;

        AutomationProperties.SetAutomationId(this, AutomationPrefix);

        var root = new Grid();
        root.SetResourceReference(MarginProperty, "UiPageMargin");
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var footer = new WrapPanel { Margin = new Thickness(0, 16, 0, 0) };
        var backButton = CreateButton("Back", back);
        backButton.Margin = new Thickness(0, 0, 12, 0);
        footer.Children.Add(backButton);
        var homeButton = CreateButton("Home", home);
        footer.Children.Add(homeButton);
        Grid.SetRow(footer, 1);

        var heroText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var title = CreateText("UiPageTitleFontSize", heading: true);
        heroText.Children.Add(title);
        var description = CreateText("UiBodyFontSize", secondary: true);
        description.Margin = new Thickness(0, 10, 0, 0);
        heroText.Children.Add(description);
        var hero = new Border
        {
            Child = heroText,
            MinHeight = 200,
            Padding = new Thickness(28),
            CornerRadius = new CornerRadius(14),
            BorderThickness = new Thickness(1)
        };
        hero.SetResourceReference(MaxWidthProperty, "UiMainContentMaxWidth");
        hero.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        hero.SetResourceReference(Border.BorderBrushProperty, "LineBrush");

        var actions = new StackPanel { MaxWidth = 690, Margin = new Thickness(0, 28, 0, 0) };
        var nameForm = new StackPanel { Visibility = Visibility.Collapsed };
        var projectName = new TextBox { MaxLength = ThrowingGameProjects.MaxTitleLength, MinHeight = 35 };
        projectName.SetResourceReference(FontSizeProperty, "UiBodyFontSize");
        projectName.SetResourceReference(TextBox.BackgroundProperty, "WindowBackgroundBrush");
        projectName.SetResourceReference(TextBox.ForegroundProperty, "TextPrimaryBrush");
        projectName.SetResourceReference(TextBox.BorderBrushProperty, "LineBrush");
        AutomationProperties.SetAutomationId(projectName, AutomationPrefix + ".ProjectName");
        var nameLabel = CreateText("UiBodyFontSize", heading: true);
        var nameHint = CreateText("UiSmallFontSize", secondary: true);
        nameHint.Margin = new Thickness(0, 5, 0, 10);
        nameForm.Children.Add(nameLabel);
        nameForm.Children.Add(nameHint);
        nameForm.Children.Add(projectName);
        var newButton = CreateButton("NewProject", primary: true);
        var submit = CreateButton("CreateProject", () => startNew(projectName.Text), primary: true);
        var cancel = CreateButton("CancelNewProject", () => SetNameFormVisibility(false));
        submit.Margin = new Thickness(0, 0, 12, 0);
        var nameActions = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        nameActions.Children.Add(submit);
        nameActions.Children.Add(cancel);
        nameForm.Children.Add(nameActions);

        newButton.MinHeight = 74;
        newButton.Click += (_, _) => SetNameFormVisibility(true);
        actions.Children.Add(newButton);
        actions.Children.Add(nameForm);

        void SetNameFormVisibility(bool visible)
        {
            newButton.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
            nameForm.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (visible) projectName.Focus();
            else
            {
                projectName.Clear();
                newButton.Focus();
            }
        }

        var automaticNameHint = "";
        var invalidNameHint = "";
        projectName.TextChanged += (_, _) => RefreshNameInput();
        projectName.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter && submit.IsEnabled)
            {
                startNew(projectName.Text);
                args.Handled = true;
            }
            else if (args.Key == Key.Escape)
            {
                SetNameFormVisibility(false);
                args.Handled = true;
            }
        };

        void RefreshNameInput()
        {
            submit.IsEnabled = ThrowingGameProjects.IsValidRequestedTitle(projectName.Text);
            nameHint.Text = submit.IsEnabled ? automaticNameHint : invalidNameHint;
            AutomationProperties.SetHelpText(projectName, nameHint.Text);
        }

        var secondaryActions = new UniformGrid { Columns = 2, Margin = new Thickness(-6, 6, -6, 0) };
        secondaryActions.SizeChanged += (_, args) =>
        {
            var font = TryFindResource("UiBodyFontSize") is double size ? size : 14;
            var columns = args.NewSize.Width < 510 * font / 14 ? 1 : 2;
            if (secondaryActions.Columns != columns) secondaryActions.Columns = columns;
        };
        _continue = CreateButton("ContinueProject", continueProject);
        _continue.MinHeight = 70;
        _continue.Margin = new Thickness(6, 6, 6, 0);
        CanContinue = canContinue;
        secondaryActions.Children.Add(_continue);

        var demoLabels = new StackPanel();
        var demoTitle = new TextBlock { TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
        demoLabels.Children.Add(demoTitle);
        var soonLabel = CreateText("UiSmallFontSize", secondary: true);
        soonLabel.Margin = new Thickness(0, 4, 0, 0);
        demoLabels.Children.Add(soonLabel);
        var demo = CreateButton("TryDemo", content: demoLabels);
        demo.IsEnabled = false;
        demo.MinHeight = 70;
        demo.Margin = new Thickness(6, 6, 6, 0);
        demo.Opacity = 0.66;
        ToolTipService.SetShowOnDisabled(demo, true);
        secondaryActions.Children.Add(demo);
        actions.Children.Add(secondaryActions);

        var body = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
        body.Children.Add(hero);
        body.Children.Add(actions);
        root.Children.Add(new ScrollViewer
        {
            Content = body,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.VerticalOnly
        });
        root.Children.Add(footer);
        Content = root;

        _configure = translate =>
        {
            title.Text = translate("ThrowingGames.Start.Title");
            AutomationProperties.SetName(this, title.Text);
            description.Text = translate("ThrowingGames.Start.Description");
            SetLabel(newButton, translate("ThrowingGames.Start.NewProject"));
            SetLabel(submit, translate("ThrowingGames.Project.Create"));
            SetLabel(cancel, translate("Common.Cancel"));
            nameLabel.Text = translate("ThrowingGames.Project.Name");
            AutomationProperties.SetName(projectName, nameLabel.Text);
            automaticNameHint = translate("ThrowingGames.Project.NameAutomatic");
            invalidNameHint = translate("ThrowingGames.Project.NameInvalid");
            RefreshNameInput();
            SetLabel(_continue, translate("ThrowingGames.Start.ContinueProject"));
            SetLabel(backButton, translate("Literary.Back"));
            SetLabel(homeButton, translate("Literary.Home"));

            demoTitle.Text = translate("ThrowingGames.Start.TryDemo");
            var soon = translate("Navigation.Soon");
            soonLabel.Text = soon;
            demo.ToolTip = soon;
            AutomationProperties.SetName(demo, demoTitle.Text);
            AutomationProperties.SetHelpText(demo, soon);
        };
        Configure(localize);
    }

    internal void Configure(Func<string, string> localize) => _configure(localize);

    internal bool CanContinue
    {
        get => _continue.IsEnabled;
        set
        {
            _continue.IsEnabled = value;
            _continue.Opacity = value ? 1.0 : 0.66;
        }
    }

    private static Button CreateButton(string id, Action? clicked = null, bool primary = false, UIElement? content = null)
    {
        var button = new Button
        {
            Content = content ?? new TextBlock { TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap },
            Height = double.NaN,
            MinHeight = 40,
            MinWidth = 0,
            Padding = new Thickness(16, 10, 16, 10)
        };
        button.SetResourceReference(StyleProperty, primary ? "PrimaryButtonStyle" : "SecondaryButtonStyle");
        AutomationProperties.SetAutomationId(button, $"{AutomationPrefix}.{id}");
        if (clicked is not null) button.Click += (_, _) => clicked();
        return button;
    }

    private static void SetLabel(Button button, string label)
    {
        ((TextBlock)button.Content).Text = label;
        AutomationProperties.SetName(button, label);
    }

    private static TextBlock CreateText(string sizeKey, bool heading = false, bool secondary = false)
    {
        var block = new TextBlock
        {
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            FontWeight = heading ? FontWeights.SemiBold : FontWeights.Normal
        };
        block.SetResourceReference(TextBlock.FontSizeProperty, sizeKey);
        block.SetResourceReference(TextBlock.ForegroundProperty, secondary ? "TextSecondaryBrush" : "TextPrimaryBrush");
        return block;
    }
}
