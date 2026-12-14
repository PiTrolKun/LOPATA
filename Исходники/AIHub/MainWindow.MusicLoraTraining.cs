using System.Windows;
using System.Windows.Controls;
using AIHub.Controls;
using AIHub.Models;
using AIHub.Services;
using MessageBox = System.Windows.MessageBox;

namespace AIHub;

public partial class MainWindow
{
    private MusicLoraTrainingWindow? _musicLoraTrainingWindow;

    private void OpenMusicLoraTrainingUtility()
    {
        if (_musicLoraTrainingWindow is { } current)
        {
            current.Show();
            current.Activate();
            return;
        }
        var pending = _backgroundOperations?.PendingOperations.FirstOrDefault(job => job.Kind == MusicLoraTrainingWork.Kind);
        if (pending is not null)
        {
            ShowMusicLoraTrainingJob(pending);
            return;
        }
        var root = _storageSettings.Models.Locations.Select(location => location.Path)
            .FirstOrDefault(path => !string.IsNullOrWhiteSpace(path));
        if (root is null)
        {
            MessageBox.Show(this, L("Music.StorageRequired"), L("Music.Training.Title"));
            return;
        }
        if (!ChooseMusicLoraTrainingModel()) return;
        if (new MusicLoraTrainingPreparationWindow(this, root, L).ShowDialog() != true) return;
        ShowMusicLoraTrainingWindow(root);
    }

    private bool ChooseMusicLoraTrainingModel()
    {
        var window = new Window { Owner = this, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize };
        MusicWishUi.PrepareWindow(window, L("Music.Training.ChooseModel"), "Music.Training.ChooseModel", 500);
        window.MinHeight = 210;
        var panel = new StackPanel { Margin = new(20) };
        panel.Children.Add(MusicWishUi.Text(L("Music.Training.ChooseHint")));
        var ftw = MusicWishUi.Button(L("Music.Training.Model"), "Music.Training.Model.Ftw", () => window.DialogResult = true);
        ftw.IsDefault = true;
        panel.Children.Add(ftw);
        var cancel = MusicWishUi.Button(L("Common.Cancel"), "Music.Training.Model.Cancel", window.Close);
        cancel.IsCancel = true;
        panel.Children.Add(cancel);
        window.Content = panel;
        return window.ShowDialog() == true;
    }

    private bool ShowMusicLoraTrainingJob(BackgroundOperationState state)
    {
        if (state.Project is not { } id || state.Id != id) return false;
        try
        {
            var settings = MusicLoraTrainingWork.ReadSettings(id);
            ShowMusicLoraTrainingWindow(settings.ModelsRoot, state, settings.Options);
            return true;
        }
        catch (Exception error) when (error is System.IO.IOException or System.Text.Json.JsonException)
        {
            MessageBox.Show(this, L("Music.Training.RecoveryFailed"), L("Music.Training.Title"));
            return false;
        }
    }

    private void ShowMusicLoraTrainingWindow(string root, BackgroundOperationState? state = null, MusicLoraTrainingOptions? options = null)
    {
        if (_musicLoraTrainingWindow is { } existing && (state is null || existing.JobId == state.Id))
        {
            existing.Show();
            existing.Activate();
            return;
        }
        var window = new MusicLoraTrainingWindow(this, root, L, OpenMusicFromTraining, state, options);
        _musicLoraTrainingWindow ??= window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_musicLoraTrainingWindow, window)) _musicLoraTrainingWindow = null;
        };
        window.Show();
    }

    private void OpenMusicFromTraining()
    {
        RestoreFromTray();
        ShowBackgroundScenarioPage(WorkStartPage);
        OpenMusicScenario();
    }
}
