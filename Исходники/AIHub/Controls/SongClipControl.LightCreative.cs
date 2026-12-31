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

    private string LightTopic(string key) => _l("LightPro.Topics")
        .Split('·')[Math.Max(0,Array.IndexOf(LightRoom.Topics,key))];

    private string LightEvents() => string.Join("\n", Mat.Cards.SelectMany(card => card.Events.Select(e =>
        $"{CardName(card)}  ·  {(e.Start.HasValue ? $"{e.Start:0.##} – {e.End:0.##} s   " : "")}{e.Action} → {e.Result}")));
    private string LightAuthor() => string.Join("\n",new[] {Light.Idea, Mat.Correction}
        .Concat(Light.Decisions.Where(d=>!d.Delegated || d.Answer.Length>0).Select(d => d.Question+"  "+d.Answer))
        .Concat(LightDetailText())
        .Concat(Mat.Cards.Where(x=>x.Keep.Length>0).Select(c=>CardName(c)+" · "+c.Keep))
        .Where(x=>!string.IsNullOrWhiteSpace(x)));
    private string LightBriefText() => string.Join("\n",new[] { LightAuthor(),LightEvents(),
        Light.Suggestion.Length==0 ? "" : _l("LightPro.Proposal")+"\n"+Light.Suggestion,
        Light.Delegated ? _l("LightPro.Delegate") : "", Light.Correction }.Where(x=>x.Length>0))
        .Trim() is { Length: >0 } text ? text : _l("LightPro.Delegate");

    private TextBox LightInput(string name, string text, Action<string> write, double height = 88)
    {
        var box = new TextBox { Text = text, MinHeight = height, MaxHeight = Math.Max(162,height),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
            Padding = new(12), Margin = new(4), FontSize = 16 };
        AutomationProperties.SetAutomationId(box, "SongClip.LightPro." + name);
        LiterarySpellChecking.Enable(box, _l("VideoPrep.SpellingLanguage"));
        box.TextChanged += (_,_) => { write(box.Text); LightSaveLater(); };
        return box;
    }
    private UIElement LightCreativePage(int step)
    {
        string heading = _l("LightPro.Headings").Split('·')[step-6];
        var page = LightDetailAt(step) is { } inquiry ? LightDetailPage(inquiry) : step switch
        {
            6 => LightIdeaPage(), 7 => LightDialoguePage(), 8 => LightSummaryPage(), 9 => LightFormatPage(),
            10 => LightStoryPage(), 11 => LightScenesPage(), _ => LightCheckPage()
        };
        var body = new DockPanel();
        var title = LightText(heading,24,true);
        DockPanel.SetDock(title,Dock.Top);
        body.Children.Add(title);
        if (step == 11) body.Children.Add(page);
        else
        {
            var photo = Mat.Cards.SelectMany(c=>c.Files).FirstOrDefault();
            var side = MS(MH(_project.Name), LightText($"{TimeSpan.FromSeconds(Mat.Duration):mm\\:ss}   ·   " +
                _l("LightPro.Voices") + $" {Mat.Parts.Count}   ·   " + _l("LightPro.Cards") + $" {Mat.Cards.Count}",14));
            if (photo != null) side.Children.Add(MaterialPhoto(photo,145));
            if (step >= 9) side.Children.Add(LightText(LightProfile(),16,true));
            side.Children.Add(LightText(Light.MaterialSummary,15));
            if (LightEvents().Length!=0 && step != 8)
            {
                side.Children.Add(MH(_l("LightPro.Required")));
                side.Children.Add(LightText(LightEvents(),15));
            }
            if (step is 6 or 7 or 8) side.Children.Add(LightButton(_l("LightPro.MoreMaterial"),LightAddMissingMaterial,"AddMaterial"));
            body.Children.Add(MG((2.55, ScrollMaterial(page)),(1,ScrollMaterial(Panel(side)))));
        }
        return body;
    }

    private UIElement LightIdeaPage()
    {
        var modes = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 };
        var labels = _l("LightPro.Modes").Split('·');
        for (int i=0;i<3;i++)
        {
            var index = i;
            modes.Children.Add(LightButton(labels[i], () =>
            {
                if (index == Light.IdeaKind) return;
                Light.IdeaKind = index; LightChanged(); LightRefresh();
            }, "Mode."+i,Light.IdeaKind==i));
        }
        var meter = new System.Windows.Controls.ProgressBar { Height = 6, Margin = new(5) };
        var hint = LightText(_l("LightPro.MeasureOnSend"),14);
        var input = LightInput("Idea",Light.Idea,value=>{ Light.Idea=value; LightChanged(); },205);
        input.TextChanged += (_,_)=> _ = MeasureIdeaAsync(meter,hint);
        input.Loaded += (_,_)=> _ = MeasureIdeaAsync(meter,hint);
        void Import()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "TXT, MD|*.txt;*.md" };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            try { input.Text = File.ReadAllText(dialog.FileName); }
            catch(Exception e) { LightNotice(e.Message); }
        }
        var tools = MW(LightButton(_l("LightPro.Import"),Import,"ImportIdea"));
        var restore = LightButton(_l("LightPro.Original"),()=>
        {
            if (Light.History.LastOrDefault(x=>x.Kind=="idea.original") is { } original) input.Text = original.Text;
        },"Restore");
        restore.Visibility = Light.History.Any(x=>x.Kind=="idea.original") ? Visibility.Visible : Visibility.Collapsed;
        input.TextChanged += (_,_)=> { if (Light.History.Any(x=>x.Kind=="idea.original")) restore.Visibility = Visibility.Visible; };
        tools.Children.Add(restore);
        return Panel(MS(modes,LightText(_l("LightPro.IdeaHelp")),
            input,meter,hint,tools));
    }
    private int _lightMeasurement;
    private async Task MeasureIdeaAsync(System.Windows.Controls.ProgressBar meter, TextBlock hint)
    {
        var serial = ++_lightMeasurement;
        if (_lightHost == null) return;
        var draft = Light;
        try
        {
            hint.Text = _l("LightPro.Estimate");
            await Task.Delay(420);
            if (serial != _lightMeasurement || !meter.IsLoaded || _lightWorking || _lightStudio is not { Capacity: >0, Analysis: not null } studio) return;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            int left = await studio.RemainingAsync(timeout.Token);
            if (serial != _lightMeasurement || !meter.IsLoaded || _lightWorking) return;
            meter.Value = Math.Clamp(100d - 100d*left/Math.Max(1,studio.Capacity),0,100);
            if (left < 0 && draft.History.LastOrDefault(x=>x.Kind=="idea.original")?.Text != draft.Idea)
            { draft.Record("idea.original",draft.Idea); LightSaveLater(); }
            hint.Text = left < 0 ? _l("LightPro.TooLong") :
                _l("LightPro.Space").Replace("{0}",(left*2).ToString("N0"));
            if (draft.Materials.Cards.Sum(x=>x.Events.Count)>studio.Analysis.Slots.Length)
                hint.Text += "\n"+_l("LightPro.Many");
        }
        catch (Exception e) { OwnedProcessRegistry.Log("lightpro_measure","SongClip",detail:e.Message); }
    }

    private LightQuestion? _lightAdviceOpen;

    private UIElement LightDialoguePage()
    {
        var box = MS(LightText(Light.Understanding,17));
        if (Light.Current is not { } current)
        {
            if (_lightWorking && Light.Pending == "question" && Light.Decisions.LastOrDefault() is { } sent)
                box.Children.Add(LightText("✓  " + (sent.Answer.Length == 0 ? _l("LightPro.TrustOne") : sent.Answer),16,true));
            box.Children.Add(LightText(_l("LightPro.Await")));
            return Panel(box);
        }
        box.Children.Add(MH(current.Question));
        if (Light.PendingAnswer.Length > 0) box.Children.Add(LightText(Light.PendingAnswer));
        foreach (var choice in current.Options)
        {
            var button = LightButton(choice.Answer + "\n" + choice.Effect,()=>_ = LightAnswerAsync(current,choice.Answer,false),
                "Option."+box.Children.Count);
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            ((TextBlock)button.Content).TextAlignment = TextAlignment.Left;
            box.Children.Add(button);
        }
        var input = LightInput("Answer",Light.Input,value=>Light.Input=value);
        if (current.Options.Length == 0) box.Children.Add(LightText(_l("LightPro.OpenChoice"),15));
        void EditAdvice()
        {
            if (!ReferenceEquals(current,Light.Current) || _lightWorking) return;
            if (!input.Text.EndsWith(current.Advice, StringComparison.Ordinal))
                input.AppendText((input.Text.Length == 0 ? "" : Environment.NewLine) + current.Advice);
            input.CaretIndex = input.Text.Length;
            input.Focus();
            input.ScrollToEnd();
            input.BringIntoView();
        }
        var advice = MS(LightText(current.Advice,16,true),MW(
            LightButton(_l("LightPro.AcceptAdvice"),()=>_ = LightAnswerAsync(current,current.Advice,false),"AcceptAdvice",true),
            LightButton(_l("LightPro.EditAdvice"),EditAdvice,"EditAdvice")));
        advice.Visibility = ReferenceEquals(_lightAdviceOpen,current) ? Visibility.Visible : Visibility.Collapsed;
        void ShowAdvice()
        {
            if (!ReferenceEquals(current,Light.Current) || _lightWorking) return;
            if (string.IsNullOrWhiteSpace(current.Advice)) { _ = LightRunAsync("advice"); return; }
            _lightAdviceOpen = current;
            advice.Visibility = Visibility.Visible;
            advice.BringIntoView();
        }
        if (advice.Visibility == Visibility.Visible) advice.Loaded += (_,_)=>advice.BringIntoView();
        box.Children.Add(advice);
        box.Children.Add(LightText(_l("LightPro.Own"),15,true));
        box.Children.Add(input);
        box.Children.Add(MW(LightButton(_l("LightPro.Other"),()=>_ = LightRunAsync("options"),"Options"),
            LightButton(_l("LightPro.Advice"),ShowAdvice,"Advice"),
            LightButton(_l("LightPro.TrustOne"),()=>_ = LightAnswerAsync(current,"",true),"DelegateOne"),
            LightButton(_l("LightPro.Skip"),()=>_ = LightAnswerAsync(current,_l("LightPro.Skip"),true),"Skip")));
        box.Children.Add(LightButton(_l("LightPro.Delegate"),LightFinishDialogue,"DelegateAll"));
        return Panel(box);
    }
    private UIElement LightSummaryPage()
    {
        var body = MS(MH(_l("LightPro.Author")),LightText(LightAuthor()), LightDetailPhotos(),
            MH(_l("LightPro.Required")), LightText(LightEvents().Length==0 ? "—" : LightEvents()),
            MH(_l("LightPro.Proposal")),LightText(Light.Suggestion),
            MH(_l("LightPro.Pending")));
        if (Light.Delegated) body.Children.Add(LightText(_l("LightPro.Delegate"),16,true));
        foreach (var topic in Light.Topics.Where(t=> !Light.Decisions.Any(d=>d.Topic==t && !d.Delegated)))
            body.Children.Add(LightText("•  "+LightTopic(topic)));
        if (Light.Conflict.Length>0) body.Children.Add(LightText("⚠  "+Light.Conflict,18,true));
        body.Children.Add(LightText(_l("LightPro.Correction")));
        body.Children.Add(LightInput("Correction", Light.Correction,v=>{ Light.Correction=v; LightChanged(); }));
        body.Children.Add(MW(LightButton(_l("LightPro.Refresh"),()=>_ = LightRunAsync("recap"),"Recap"),
            LightButton(_l("LightPro.Return"),()=>{ Light.Delegated=false; LightGo(7); },"Return")));
        foreach (var answer in Light.Decisions)
            body.Children.Add(LightButton(_l("LightPro.Reconsider")+"  ·  "+answer.Question,()=>
            {
                LightChanged(); Light.Delegated=false;
                Light.Decisions.Remove(answer);
                Light.Topics = [answer.Topic,..Light.Topics.Where(t=>t!=answer.Topic)];
                Light.Current = Light.Asked.LastOrDefault(q=>q.Topic==answer.Topic) ?? new(answer.Topic,answer.Question,[],"");
                var key = "input.saved." + answer.Topic;
                var saved = Light.History.LastOrDefault(item=>item.Kind==key)?.Text;
                Light.Input = string.IsNullOrEmpty(saved) ? answer.Answer : saved;
                if (!string.IsNullOrEmpty(saved)) Light.Record(key,"");
                LightGo(7);
            },"Change."+answer.Topic));
        return Panel(body);
    }

}
