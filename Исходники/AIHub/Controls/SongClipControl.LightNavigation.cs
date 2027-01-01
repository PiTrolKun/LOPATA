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

    private UIElement LightFooter()
    {
        var step = Light.Step;
        var back = LightButton("←  " + _l("LightPro.Back"),LightBack,"Back");
        back.IsEnabled = !_lightWorking;
        var buttons = MW();
        var pendingDetail = LightDetailAt(step) != null;
        if (!pendingDetail && step is 6 or 7)
            buttons.Children.Add(LightButton(step == 7 ? _l("LightPro.End") :
                _l("LightPro.Delegate"), LightFinishDialogue,"FinishDialogue"));
        if (!pendingDetail && step is >= 9 and <= 12 && (!_lightLaunching || Light.Automatic))
            buttons.Children.Add(LightButton(Light.Automatic ? _l("LightPro.Manual")
                : _l("LightPro.Auto"), LightTrust,"Auto"));
        _lightStatus = LightText(_lightMessage,14);
        if (Light.Automatic) _lightStatus.Text = _l("LightPro.Authorized") + "   " + _lightMessage;
        if (_lightWorking && !_lightLaunching)
            buttons.Children.Add(LightButton(_l("LightPro.Interrupt"), () =>
            {
                Light.Revoke();
                _lightCts?.Cancel();
                LightNotice(_l("LightPro.Stopped"));
            },"Stop"));
        else if (!_lightWorking)
        {
            if (LightCanReturnToLaunch())
                buttons.Children.Add(LightButton(_l("LightPro.ReturnToLaunch"), () =>
                {
                    if (_lightWorking || _materialImport || !LightCanReturnToLaunch()) return;
                    Light.Revoke();
                    _lightChecked = false;
                    LightGo(12);
                }, "ReturnToLaunch"));
            var next = pendingDetail ? _l("LightPro.Detail.Apply") : step <= 5 ? LightMaterialNextTitle(step) : step switch
            {
                6 => _l("LightPro.Discuss"),
                7 => _l("LightPro.Reply"),
                8 => _l("LightPro.Approve"),
                9 => _l("LightPro.Write"),
                10 when !Light.StoryChecked => _l("LightPro.Continue"),
                10 => _l("LightPro.Stage"),
                11 when Light.Production.Script == null => _l("LightPro.Continue"),
                11 => _l("LightPro.ApproveScenes"),
                12 when !_lightChecked => _l("LightPro.Check"),
                _ => _l("LightPro.Start")
            };
            var action = LightButton(next + "  →", () => _ = LightNextAsync(),"Next", true);
            if (step == 12 && _lightChecked) action.Background = new SolidColorBrush(Color.FromRgb(20,126,76));
            buttons.Children.Add(action);
        }
        var status = new ScrollViewer { Content = _lightStatus, MaxHeight = 76,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var footer = MG((0,back),(1,status),(0,buttons));
        footer.Margin = new(0,8,0,0);
        _lightProgressBar = new System.Windows.Controls.ProgressBar { Height = 4, Maximum = 1,
            IsIndeterminate = _lightWorking, Visibility = _lightWorking ? Visibility.Visible : Visibility.Collapsed };
        return MS(_lightProgressBar,footer);
    }

    private async Task LightNextAsync()
    {
        if (_lightWorking || _materialImport || _lightHost == null) return;
        try
        {
            var step = Light.Step;
            if (LightDetailAt(step) is { } detail) { await LightAnswerDetailAsync(detail, false); return; }
            if (Light.DetailCheck is { Key.Length: 0 } batch && batch.Step == step)
            { await LightRunAsync("details"); return; }
            if (step <= 5)
            {
                if (!await LightMaterialNextAsync(step)) return;
                if (step == 4) await LightRunAsync("materials");
                else if (step == 5 && Light.MaterialReturnStep is 7 or 8)
                {
                    var target = Light.MaterialReturnStep;
                    LightGo(target);
                    if (target == 8) await LightRunAsync("recap");
                    else if (Light.Current == null) await LightRunAsync("question");
                }
                else LightGo(step + 1);
                return;
            }
            switch (step)
            {
                case 6:
                    if (Light.IdeaKind == 0 && string.IsNullOrWhiteSpace(Light.Idea))
                    { LightNotice(_l("LightPro.NeedIdea")); return; }
                    LightGo(7);
                    if (LightDetailAt(7) != null) break;
                    if (Light.Current == null) await LightRunAsync("question");
                    break;
                case 7:
                    if (Light.Current == null) await LightRunAsync("question");
                    else if (string.IsNullOrWhiteSpace(Light.Input)) LightNotice(_l("LightPro.Choose"));
                    else if (Light.Current.Options.Length == 0 || Light.Asked.Count(x=>x.Topic == Light.Current.Topic)>=4)
                        await LightAnswerAsync(Light.Current,Light.Input,false);
                    else await LightRunAsync("answer");
                    break;
                case 8:
                    // Reviewing the format is always allowed. Resolve conflicts before writing a story.
                    Light.Intent = LightBriefText();
                    Light.ApprovedVersion = Light.Version;
                    Light.Record("approved", Light.Intent);
                    _project.Settings.Prompt = Light.Intent;
                    LightGo(9);
                    break;
                case 9:
                    if (Light.Conflict.Length > 0 && !Light.NeedsRecap) { LightGo(8); LightNotice(Light.Conflict); return; }
                    if (Light.ApprovedVersion == 0) { LightGo(8); return; }
                    LightSettings();
                    LightGo(10);
                    if (!Light.StoryChecked) await LightRunAsync("story");
                    else if (Light.Automatic) await LightNextAsync();
                    break;
                case 10:
                    if (!Light.StoryChecked) { await LightRunAsync("story"); break; }
                    if (Light.Warnings.Any(x=>!x.Accepted)) { Light.Revoke(); LightNotice(_l("LightPro.Review")); return; }
                    Light.Record("story.approved", Light.Automatic ? "auto" : "manual");
                    LightGo(11);
                    if (Light.Production.Script == null) await LightRunAsync("scenes");
                    else if (Light.Automatic || !Light.FullReview) await LightNextAsync();
                    break;
                case 11:
                    if (Light.Production.Script == null) { await LightRunAsync("scenes"); break; }
                    if (Light.Production.Issues.FirstOrDefault(x=>!x.Accepted) is { } issue)
                    {
                        Light.Revoke(); Light.SceneIndex = issue.Index-1;
                        LightRefresh(); LightNotice(_l("LightPro.Review")); return;
                    }
                    Light.Record("scenes.approved", Light.Automatic ? "auto" : "manual");
                    _lightChecked = false;
                    LightGo(12);
                    await LightRunAsync("check");
                    break;
                case 12:
                    if (_lightChecked) await LightLaunchAsync();
                    else await LightRunAsync("check");
                    break;
            }
        }
        catch (Exception ex) { LightNotice(FormatEngineProgress(ex.Message)); }
    }

    private void LightFinishDialogue()
    {
        if (_lightWorking) LightStopWork();
        if (Light.Input.Trim().Length != 0 && Light.Current != null) Light.Decide(Light.Input.Trim(),false);
        if (Light.PendingAnswer.Length > 0)
        {
            Light.Decisions.Add(new(Light.NextTopic ?? "meaning","",Light.PendingAnswer,true));
            Light.PendingAnswer = "";
        }
        Light.Delegated = true;
        Light.Record("delegate.remaining", string.Join(", ",Light.Topics.Where(t => Light.Decisions.All(d=>d.Topic!=t))));
        Light.Current = null;
        LightGo(8);
        if (_project.Song.Length > 0) _ = LightRunAsync("delegateDetails");
    }

    private async Task LightAnswerAsync(LightQuestion question, string answer, bool delegated)
    {
        if (_lightWorking || _materialImport || _lightHost == null || Light.Step != 7 ||
            (!delegated && string.IsNullOrWhiteSpace(answer)) ||
            !ReferenceEquals(Light.Current, question)) return;
        LightChanged();
        // Keep unsent text local to this draft, outside the decision which goes to the director.
        if (!string.IsNullOrWhiteSpace(Light.Input) && Light.Input != answer)
            Light.Record("input.saved." + question.Topic, Light.Input);
        Light.Decide(answer,delegated);
        await LightRunAsync("question");
    }

    private void LightTrust()
    {
        if (Light.Automatic) { Light.Revoke(); LightRefresh(); Checkpoint(); return; }
        if (Light.Inquiry != null || _trustOpen || _lightLaunching || Window.GetWindow(this) is not { } owner) return;
        var draft = Light;
        if (draft.Conflict.Length > 0 || draft.Warnings.Any(x=>!x.Accepted) || draft.Production.Issues.Any(x=>!x.Accepted))
        { LightNotice(_l("LightPro.Review")); return; }
        _trustOpen = true;
        try
        {
            bool Confirm(string title, string body, string cancel, string approve, bool second)
            {
                var dialog = LightDialog(owner,title,570);
                var no = LightButton(cancel,()=>dialog.DialogResult=false,"Decline");
                no.IsCancel = true;
                no.IsDefault = true;
                var yes = LightButton(approve,()=>dialog.DialogResult=true,second ? "ConfirmLaunch" : "ConfirmReview");
                dialog.Content = new Border { Margin = new(20), Child = MS(LightText(title,21,true),LightText(body),MW(no,yes)) };
                if (second)
                {
                    yes.IsEnabled = false;
                    dialog.Loaded += async (_,_) => { await Task.Delay(600); yes.IsEnabled = true; no.Focus(); };
                }
                return dialog.ShowDialog() == true;
            }
            var version = draft.Version;
            var failures = _lightFailures;
            var generation = _lightGeneration;
            var remaining = _l("LightPro.Steps").Split('·').Skip(Math.Max(9,draft.Step-1));
            if (!Confirm(_l("LightPro.TrustTitle"),
                string.Join(" → ",remaining) + "\n\n" + _l("LightPro.TrustBody"),
                _l("LightPro.KeepReview"),_l("LightPro.AllowReview"),false)) return;
            draft.Record("trust.review.confirmed",string.Join(", ",remaining));
            var yes = Confirm(_l("LightPro.StartTitle"),
                $"{_project.Name}\n{_project.SongFileName ?? Path.GetFileName(SongFile)}\n{LightProfile()}\n\n" +
                _l("LightPro.TrustLaunch"),
                _l("LightPro.Back"),_l("LightPro.AllowStart"),true);
            if (draft != _project.LightPro || _lightHost == null || generation != _lightGeneration) return;
            if (failures != _lightFailures || draft.Version != version || draft.Conflict.Length > 0 ||
                draft.Warnings.Any(x=>!x.Accepted) || draft.Production.Issues.Any(x=>!x.Accepted)) yes = false;
            draft.Trust(true,yes);
            LightRefresh();
            if (!Checkpoint()) { draft.Revoke(); return; }
            if (yes && !_lightWorking) _ = LightNextAsync();
        }
        finally { _trustOpen = false; }
    }
    private bool _trustOpen;

}
