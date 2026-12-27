using System.Windows;
using System.Windows.Automation;
using AIHub.Services;
using AIHub.Services.SongClip;
using Button = System.Windows.Controls.Button;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private Button? _pinProject;

    private void RefreshPin()
    {
        if (_pinProject == null) return;
        var text = _l(_project.Pinned ? "SongClip.Library.Unpin" : "SongClip.Pin");
        _pinProject.Content = text;
        AutomationProperties.SetName(_pinProject, text);
    }

    private void TogglePin()
    {
        if (_busy || _openingScreenwriter) return;
        _project.Pinned = !_project.Pinned;
        if (!Checkpoint()) _project.Pinned = !_project.Pinned;
        else _status.Text = _l("SongClip.Saved");
        RefreshPin();
    }

    private bool BrowseOnly => _busy || _openingScreenwriter || OwnOperationState is not null || ScriptOperation is not null;

    private void Manage()
    {
        var browseOnly = BrowseOnly;
        if (!browseOnly)
        {
            if (!Checkpoint()) return;
            _saveTimer.Stop();
        }
        try
        {
            var window = new SongClipLibraryWindow(Window.GetWindow(this), _store, _l, _project.Id,
                _root, _connections, Sync, id =>
                {
                    if (browseOnly || BrowseOnly) return false;
                    if (id == _project.Id) ReleaseWorkspacePreview();
                    return true;
                }, browseOnly);
            if (window.ShowDialog() == true && !browseOnly && !BrowseOnly && window.SelectedId is { } id) OpenProject(id);
        }
        catch (Exception error) { _status.Text = error.Message; }

        void Sync(SongClipProject changed, bool deleted)
        {
            if (browseOnly || BrowseOnly || _project.Id != changed.Id) return;
            if (deleted || changed.Hidden)
            {
                _saveTimer.Stop();
                _project = FreshProject();
                LoadFields();
                return;
            }
            _project.Pinned = changed.Pinned;
            _project.Hidden = changed.Hidden;
            RefreshPin();
        }
    }

    private void RecordExport(SongClipProject original, string id, bool intermediate)
    {
        try
        {
            var project = original.Id == _project.Id ? _project : _store.Load(original.Id);
            project.MarkExported(id, intermediate);
            _store.Save(project);
        }
        catch (Exception error)
        {
            OwnedProcessRegistry.Log("song_clip_export_record", "SongClip", detail: error.GetType().Name);
            _status.Text = _l("SongClip.Library.ExportRecordFailed");
        }
    }

    private void RecordInterruption(SongClipAttempt attempt, string state)
    {
        if (attempt.ProjectId != _project.Id || attempt.Id != _project.PendingAttemptId) return;
        if (state == "paused" && OwnOperationState == null) state = "stopped";
        _project.RecordRun(attempt, state);
        if (_stopRequested) _project.PendingAttemptId = "";
        _store.Save(_project);
    }
}
