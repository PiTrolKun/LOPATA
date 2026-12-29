using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using CheckBox = System.Windows.Controls.CheckBox;
using Orientation = System.Windows.Controls.Orientation;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using MessageBox = System.Windows.MessageBox;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{

    private string _lightResources = "";
    private SongClipAttempt LightOutput()
    {
        if (Light.InputSnapshot is not { LightPro:true } attempt || Light.Production.Script is not { } script ||
            !Light.StoryChecked || Light.ApprovedVersion == 0 || Light.Conflict.Length != 0 ||
            Light.Warnings.Any(x=>!x.Accepted) || Light.Production.Issues.Any(x=>!x.Accepted) ||
            attempt.ProjectId != _project.Id || attempt.Song != _project.Song ||
            attempt.Lyrics != _project.Lyrics || attempt.Timings != _project.Timings ||
            attempt.Settings.Prompt != Light.Intent || attempt.Settings.Deno != _project.UltraSettings ||
            !SongClipReferences.Same(attempt.References, _project.References) ||
            !string.Equals(attempt.ModelsRoot, _root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        var song = SongClipVisualProtocol.Source(attempt);
        var notes = Light.Production.Scenes.ToDictionary(s=>s.Index,s=>
        {
            var camera = Light.Production.Cameras[s.Index-1];
            var lines = new List<string> { _l("LightPro.Voice")+" · "+LightVocalDisplay.Describe(Mat, song, s.Start, s.End, _l) };
            if (s.Cast.Length > 0) lines.Add(_l("LightPro.Cast")+" · "+s.Cast);
            lines.Add(_l("LightPro.Action")+" · "+s.Action+" → "+s.Result);
            lines.Add(_l("LightPro.Cameras")+" · "+s.Camera);
            lines.Add(camera.Motion+" "+camera.Focus);
            if (Light.Production.UserEdits.Contains(s.Index)) lines.Add(_l("LightPro.Edited"));
            foreach (var issue in Light.Production.Issues.Where(i=>i.Index==s.Index && i.Accepted))
                lines.Add(_l("LightPro.Keep")+" · "+issue.Problem);
            return string.Join("\n",lines);
        });
        var story = Light.VocalPolicy is { } vocals ? vocals.Describe(_l) + "\n\n" + Light.Story : Light.Story;
        return attempt with { ApprovedScript = script, InspectionNotes = new(story, notes) };
    }

    private async Task LightVerifySourcesAsync(SongClipAttempt attempt, CancellationToken token)
    {
        var hash = Light.SongHash;
        if (hash.Length == 0 || hash != await MusicLyricsTimingMetadata.AudioPayloadHashAsync(SongFile,token))
            throw new InvalidDataException("LightPro.Changed");
        await Task.Run(() =>
        {
            foreach (var item in attempt.References ?? [])
            {
                token.ThrowIfCancellationRequested();
                if (!SongClipDirectionReference.IsCurrent(item,_store.Resolve(attempt.ProjectId,item.File)))
                    throw new InvalidDataException("LightPro.Changed");
            }
        }, token);
    }

    private async Task LightCheckAsync(CancellationToken token)
    {
        _lightChecked = false;
        LightNotice(_l("LightPro.Verifying"));
        var attempt = LightOutput();
        var state = Light.Production;
        if (!TryValidateStartAttempt(attempt)) throw new InvalidDataException(_status.Text);
        await LightVerifySourcesAsync(attempt,token);
        await SongClipResources.CheckH3AudioAsync(SongFile,token);
        var folder = _store.Folder(_project.Id);
        long free = new DriveInfo(Path.GetPathRoot(folder)!).AvailableFreeSpace;
        // Conservative lower bound for the audio workspace, followed by the renderer's live MP4 space estimate.
        if (free < Math.Ceiling(Mat.Duration * 48000 * 2 * sizeof(float))) throw new IOException("SongClip.MuxDiskSpace");
        var memory = RuntimeResourceDiagnostics.ReadPhysicalMemory();
        _lightResources = string.Format(_l("LightPro.Free"),
            free/1073741824d, memory.AvailableBytes/1073741824d);
        await LightDirector.VerifyAsync(attempt,_store,state,token);
        token.ThrowIfCancellationRequested();
        _lightChecked = true;
        Light.Record("verified",attempt.Id);
        LightPersist();
    }

    private async Task LightLaunchAsync()
    {
        if (_lightHost == null || _lightWorking || !_lightChecked || Light.Step!=12) return;
        var draft = Light;
        var auto = draft.Automatic;
        var stamp = _lightGeneration;
        try
        {
            _lightLaunching = _lightWorking = true;
            LightRefresh();
            if (OwnOperationState != null || ApplicationBackgroundOperations.Current is { BlocksNewWork:true })
                throw new InvalidOperationException("SongClip.OtherOperation");
            var attempt = LightOutput();
            if (attempt.Id == draft.StartedAttempt) throw new InvalidOperationException("LightPro.Started");
            if (!Checkpoint()) throw new IOException(_status.Text);
            if (_lightStudio != null) await _lightStudio.DisposeAsync();
            await LightVerifySourcesAsync(attempt,ApplicationBackgroundOperations.ExitToken);
            if (_lightHost == null || _lightGeneration != stamp || auto && !draft.Automatic) return;
            if (!draft.Consume(attempt.Id)) return;
            LightPersist();
            LightLeave(true);
            _lightLaunching = false;
            _ultraVerifiedRoot = _root;
            await StartAsync(attempt);
        }
        catch (Exception error)
        {
            _lightChecked = false;
            draft.Revoke();
            LightNotice(error.Message.StartsWith("LightPro.") ? _l(error.Message) : FormatEngineProgress(error.Message));
        }
        finally
        {
            _lightLaunching = false;
            if (_lightHost != null && stamp == _lightGeneration)
            { _lightWorking = false; LightRefresh(); }
        }
    }

}
