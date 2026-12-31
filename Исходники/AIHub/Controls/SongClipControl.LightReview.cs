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

    private string LightProfile() => $"lightPRO   ·   {(Light.Vertical ? "9∶16" : "16∶9")}   ·   4K   ·   " +
        SongClipUltra.Label("RV91", null, _l) + "\n" + _l("LightPro.Locked");
    private UIElement LightFormatPage()
    {
        void Format(bool vertical)
        {
            if (vertical == Light.Vertical) return;
            Light.Vertical = vertical;
            LightChanged(); LightSettings(); LightRefresh();
        }
        void Review(bool full)
        {
            Light.Revoke(); Light.FullReview = full; LightRefresh(); Checkpoint();
        }
        async void Credits()
        {
            try { if (await OpenLightProCreditsAsync(_project)) { Light.Revoke(); Checkpoint(); LightRefresh(); } }
            catch(Exception e) { LightNotice(e.Message); }
        }
        var horizontal = LightButton("▭   16∶9   ·   3840 × 2160",()=>Format(false),"Horizontal",!Light.Vertical);
        var vertical = LightButton("▯   9∶16   ·   2160 × 3840",()=>Format(true),"Vertical",Light.Vertical);
        horizontal.Height = vertical.Height = 71;
        return MS(Panel(MS(MH(_l("LightPro.Ratio")),MG((1,horizontal),(1,vertical)),
            LightText(LightProfile()), MW(LightButton(_l("LightPro.Credits"),Credits,"Credits"),
                MaterialChoice("18+",_project.IntroAge18,value=>{_project.IntroAge18 = value; Light.Revoke(); Checkpoint();})))),
            Panel(MS(MH(_l("LightPro.ReviewWhen")),
                LightButton(_l("LightPro.StoryOnly"),()=>Review(false),"StoryOnly",!Light.FullReview),
                LightButton(_l("LightPro.Full"),()=>Review(true),"Full",Light.FullReview),
                LightText(_l("LightPro.TrustTip"),15))),
            LightText(Light.Conflict.Length == 0 ? _store.Folder(_project.Id) : "⚠  " + Light.Conflict,15));
    }

    private UIElement LightStoryPage()
    {
        var stack = MS();
        if (Light.Story.Length==0) stack.Children.Add(LightText(_l("LightPro.ReadingStory")));
        else
        {
            if (Light.VocalPolicy is { } vocals) stack.Children.Add(LightText(vocals.Describe(_l), 16, true));
            stack.Children.Add(Panel(LightText(Light.Story,18)));
            if (LightDetailText().Any()) stack.Children.Add(Panel(MS(MH(_l("LightPro.Detail.Agreed")),
                LightText(string.Join("\n", LightDetailText())), LightDetailPhotos())));
        }
        var field = LightInput("StoryChange",Light.RevisionText,v=>{Light.Revoke(); Light.RevisionText=v;});
        foreach (var warning in Light.Warnings.Where(x=>!x.Accepted))
            stack.Children.Add(LightReviewCard(warning.Fragment+"\n"+warning.Reason,warning.Proposal,
                ()=>{ Light.RevisionText = warning.Fragment+" → "+warning.Proposal; _ = LightRunAsync("editStory"); },
                ()=>{
                    Light.Warnings = Light.Warnings.Select(w=>w==warning ? w with { Accepted=true }:w).ToArray();
                    Light.Record("story.exception",warning.Reason); Checkpoint(); LightRefresh();
                },field,warning.Scope));
        if (!_lightWorking && Light.Story.Length>0)
        {
            if (Mat.OrderedEvents().Count > 0 && !Light.Warnings.Any(x => !x.Accepted && x.Scope == "requirements"))
                stack.Children.Add(LightButton(_l("LightPro.Director.EditResults"),
                    () => LightEditResults(""),"EditResults"));
            stack.Children.Add(field);
            stack.Children.Add(MW(LightButton(_l("LightPro.Fix"),()=>
            {
                if (Light.RevisionText.Trim().Length>0) _ = LightRunAsync("editStory");
            },"ChangeStory"),LightButton(_l("LightPro.Another"),()=>_ = LightRunAsync("another"),"Another")));
        }
        return stack;
    }

    private UIElement LightReviewCard(string text,string proposal,Action apply,Action keep,TextBox input,string scope, bool ready = true, bool legacy = false)
    {
        // A story can still change its sequence. Only the shot editor is bound to the cut.
        if (Light.Step == 11) scope = LightRevisionPolicy.Scope(proposal, scope);
        var actions = MW();
        if (scope == "requirements")
        {
            if (Mat.OrderedEvents().Count > 0) actions.Children.Add(LightButton(_l("LightPro.Director.EditResults"),
                () => LightEditResults(proposal), "EditResults"));
        }
        else if (legacy)
            actions.Children.Add(LightButton(_l("LightPro.Director.CheckFix"),()=>_ = LightRunAsync("recheck"),"CheckFix"));
        else if (ready && scope != "structure") actions.Children.Add(LightButton(_l("LightPro.Apply"),apply,"UseFix"));
        actions.Children.Add(LightButton(_l("LightPro.Keep"),keep,"Keep"));
        if (scope != "requirements")
            actions.Children.Add(LightButton(_l("LightPro.OwnFix"),()=>{input.BringIntoView();input.Focus();},"OwnFix"));
        return Panel(MS(LightText("⚠  "+text,16,true),
            LightText(scope == "structure" ? _l("LightPro.Director.FixedCuts") : proposal), actions));
    }

    private void LightEditResults(string proposal)
    {
        if (_lightWorking || Window.GetWindow(this) is not { } owner) return;
        var window = LightDialog(owner, _l("LightPro.Director.EditResults"), 680);
        var inputs = new Dictionary<string,TextBox>();
        var body = MS(LightText(_l("LightPro.Director.EditResultsNotice"),16,true));
        if (proposal.Length > 0) body.Children.Add(LightText(proposal));
        body.Margin = new(18);
        foreach (var e in Mat.OrderedEvents())
        {
            var card = Mat.Cards.First(c => c.Events.Contains(e));
            body.Children.Add(LightText($"{CardName(card)} · {e.Action}",16,true));
            body.Children.Add(LightText(MT("Result"),15));
            inputs[e.Id] = LightInput("RequiredResult." + e.Id, e.Result, _ => { },60);
            body.Children.Add(inputs[e.Id]);
        }
        body.Children.Add(MW(LightButton(MT("Cancel"),()=>window.DialogResult=false,"CancelResults"),
            LightButton(MT("Save"),()=>window.DialogResult=true,"SaveResults",true)));
        window.Content = ScrollMaterial(body);
        try
        {
            if (window.ShowDialog() != true ||
                !Light.ChangeResults(inputs.ToDictionary(p => p.Key, p => p.Value.Text))) return;
            _lightChecked = false;
            LightGo(8);
        }
        finally { LiterarySpellChecking.ReleaseTree(body); }
    }

    private UIElement LightScenesPage()
    {
        var state = Light.Production;
        if (state.Script == null || state.Scenes.Length == 0) return Panel(MS(
            MH(_l("LightPro.Staging")),
            LightText(_l("LightPro.Prepared") + $"   {state.Beats.Length}"),
            LightText(_l("LightPro.Cameras") + $"   {state.Cameras.Length}")));
        Light.SceneIndex = Math.Clamp(Light.SceneIndex,0,state.Scenes.Length-1);
        var scene = state.Scenes[Light.SceneIndex];
        var song = Light.InputSnapshot is { } input ? SongClipVisualProtocol.Source(input) : null;
        string Voices(LightScene s, bool compact = false) => song == null ? s.Voices
            : LightVocalDisplay.Describe(Mat, song, s.Start, s.End, _l, compact);
        var list = new StackPanel();
        static string Time(double seconds) => TimeSpan.FromSeconds(seconds).ToString(@"mm\:ss\.ff");
        foreach (var item in state.Scenes)
        {
            var flag = state.Issues.Any(x=>x.Index==item.Index && !x.Accepted) ? "⚠  " : "";
            var button = LightButton($"{flag}{item.Index}   ·   {Time(item.Start)} – {Time(item.End)}\n{Voices(item, true)}",
                ()=>{ Light.SceneIndex=item.Index-1; Light.RevisionText=""; LightRefresh(); LightSaveLater(); },
                "Scene."+item.Index,scene==item);
            if (scene==item) button.Loaded+=(_,_)=>button.BringIntoView();
            list.Children.Add(button);
        }
        var shot = state.Script.Plan.Shots[Light.SceneIndex];
        var detail = MS(MH($"{scene.Index}/{state.Scenes.Length}   ·   {Time(scene.Start)} – {Time(scene.End)}"),
            MaterialPlayer(scene:new LightSpan { Start = scene.Start, End = scene.End }));
        if (!string.IsNullOrWhiteSpace(scene.Lyrics)) detail.Children.Add(LightText(scene.Lyrics));
        foreach (var binding in LightCue.During(state, scene.Start, scene.End))
        {
            var excerpt = LightRules.DecisionExcerpt(binding.Evidence);
            var caption = LightText(_l("LightPro.Director.Bound") + "   ·   " + excerpt, 16, true);
            if (excerpt != binding.Evidence) caption.ToolTip = LightText(binding.Evidence);
            detail.Children.Add(caption);
        }
        detail.Children.Add(LightText(_l("LightPro.Voice")+"   ·   "+Voices(scene),16,true));
        if (LightDirector.Slice(Mat, scene.Start, scene.End).Any(v => v.Confirmed && v.Parts.Length > 0))
            detail.Children.Add(LightText(_l(LightDirector.VoiceMode(scene.Prompt) == "directed"
                ? "LightPro.Vocal.Directed" : "LightPro.Vocal.Audio")));
        if (!string.IsNullOrWhiteSpace(scene.Cast)) detail.Children.Add(LightText(_l("LightPro.Cast")+"   ·   "+scene.Cast));
        var photos = MW();
        foreach (var index in shot.ReferenceIndices)
            if (_project.References is { } refs && index>0 && index<=refs.Length) photos.Children.Add(MaterialPhoto(refs[index-1].File,80));
        detail.Children.Add(photos);
        detail.Children.Add(MH(_l("LightPro.Action")));
        detail.Children.Add(LightText(scene.Action + "\n→  " + scene.Result,17));
        foreach (var e in Mat.OrderedEvents().Where(e => scene.EventIds.Contains(e.Id)))
        {
            var card = Mat.Cards.First(c => c.Events.Contains(e));
            detail.Children.Add(LightText($"{MT("Event")} {e.Order} · {CardName(card)}",15,true));
            detail.Children.Add(LightText(e.Action + " → " + e.Result,15));
        }
        if (scene.EventIds.Length > 0 && !state.Issues.Any(i=>!i.Accepted && i.Index == scene.Index && i.Scope == "requirements"))
            detail.Children.Add(LightButton(_l("LightPro.Director.EditResults"), () => LightEditResults(""),"EditResults"));
        detail.Children.Add(MH(_l("LightPro.Cameras")));
        detail.Children.Add(LightText(scene.Camera));
        detail.Children.Add(LightText(_l("LightPro.Transition") + "   ·   " +
            _l(shot.Transition switch { "continue" => "LightPro.ContinueShot", "match" => "LightPro.Match", _ => "LightPro.Cut" })));
        detail.Children.Add(new Expander { Header = _l("LightPro.Prompt"), Content = LightText(scene.Prompt,15), Margin = new(6) });
        var field = LightInput("SceneChange",Light.RevisionText,v=>{Light.Revoke(); Light.RevisionText=v;});
        void Revise() { if (Light.RevisionText.Trim().Length>0) _ = LightRunAsync("revise"); }
        foreach (var issue in state.Issues.Where(i=>!i.Accepted && i.Index==scene.Index))
            detail.Children.Add(LightReviewCard((issue.Earlier>0?$"{issue.Earlier} → {scene.Index}   ":"")+issue.Problem, issue.Proposal,
                ()=>{ Light.RevisionText = issue.Proposal; Revise(); }, ()=>
                {
                    new LightDirector(Light.InputSnapshot!,_store,state.Script.Analysis,Light,Studio.GenerateAsync,
                        LightPersist,LightProgress,_l).AcceptIssue(scene.Index,issue);
                    LightRefresh();
                },field,issue.Scope, LightRevisionPolicy.Ready(scene,issue),
                    state.Inspection == null || issue.Repair == null &&
                        LightRevisionPolicy.Scope(issue.Proposal,issue.Scope) is not ("requirements" or "structure")));
        if (!_lightWorking && !state.Issues.Any(i=>!i.Accepted && i.Index == scene.Index && state.Inspection == null))
            detail.Children.Add(LightButton(_l("LightPro.Director.Recheck"),()=>_ = LightRunAsync("recheck"),"Recheck"));
        detail.Children.Add(field);
        detail.Children.Add(MW(LightButton(_l("LightPro.Fix"),Revise,"Revise"),
            LightButton(_l("LightPro.Another"),()=>_ = LightRunAsync("variant"),"ReplaceScene")));
        return MG((1,ScrollMaterial(list)),(2.45,ScrollMaterial(Panel(detail))));
    }
    private UIElement LightCheckPage()
    {
        var stack = MS(MH(_project.Name), LightText(LightProfile()),LightText(
            $"{TimeSpan.FromSeconds(Mat.Duration):mm\\:ss}   ·   {Light.Production.Scenes.Length} "+_l("LightPro.Scenes")),
            LightText(_store.Folder(_project.Id),15));
        stack.Children.Add(LightText(_lightChecked ? _l("LightPro.Ready")
            : _l("LightPro.Verifying"),17,true));
        if (_lightChecked) stack.Children.Add(LightText(_lightResources));
        stack.Children.Add(MW(LightButton(_l("LightPro.ViewStory"),()=>LightGo(10),"ReadStory"),
            LightButton(_l("LightPro.ViewScenes"),()=>LightGo(11),"ReadScenes"),
            LightButton(_l("LightPro.ViewMaterials"),()=>LightGo(4),"Materials")));
        return Panel(stack);
    }

}
