using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AIHub.Controls;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class LightProDialogueTests
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string Fallback = "Что меняется по ходу песни?";
    private const string Repeated = "Чем закончится клип?";
    private static VideoStructuredAnswer Reply(string question, params string[] answers) =>
        new(JsonSerializer.Serialize(new { question, advice = "", choices = answers.Select(answer =>
            new { answer, effect = answer + " в кадре" }) }), new("test", "test", "test", "test"));

    [TestMethod]
    public async Task RejectedQuestionRetriesWithChoicesForOpenTopic()
    {
        var project = SongClipProject.CreateDraft();
        var draft = project.LightPro = new() { Topics = ["development"], Input = "Свой текст" };
        draft.Asked.Add(new("ending", Repeated, [], ""));
        int calls = 0;
        var room = new LightRoom(project, new(), (_,body,_,_,_,_) =>
        {
            if (++calls == 1) return Task.FromResult(Reply(Repeated,"Улыбка","Побег"));
            using var request = JsonDocument.Parse(body);
            Assert.AreEqual(Fallback, request.RootElement.GetProperty("extra").GetProperty("fixedQuestion").GetString());
            return Task.FromResult(Reply(Fallback,"Смена героя","Смена сезона"));
        },true);
        await room.QuestionAsync(Fallback,false,CancellationToken.None);
        Assert.AreEqual(2,calls);
        Assert.AreEqual(Fallback,draft.Current!.Question);
        Assert.AreEqual("Смена героя",draft.Current.Options[0].Answer);
        Assert.HasCount(2,draft.Asked);
        Assert.AreEqual("Свой текст",draft.Input);
        Assert.IsEmpty(draft.Decisions);
    }

    [TestMethod]
    public async Task FallbackCanGetAdviceAndNewChoicesWithoutSubmittingOrConsumingClarifications()
    {
        var project = SongClipProject.CreateDraft();
        var draft = project.LightPro = new() { Topics = ["development"], Input = "Идея", PendingAnswer = "До этого" };
        var replies = new Queue<VideoStructuredAnswer>([
            Reply(Fallback,"Один","один"), Reply(Fallback),
            new("""{"advice":"Меняется время суток."}""",new("test","test","test","test")),
            Reply(Fallback,"Ночь","Рассвет"), Reply(Fallback,"Рассвет","Ночь"), Reply(Fallback,"Рассвет","Ночь")
        ]);
        var room = new LightRoom(project,new(), (_,_,_,_,_,_) => Task.FromResult(replies.Dequeue()),true);
        await room.QuestionAsync(Fallback,false,CancellationToken.None);
        Assert.IsEmpty(draft.Current!.Options);
        await room.AdviceAsync(CancellationToken.None);
        Assert.AreEqual("Меняется время суток.",draft.Current.Advice);
        await room.AdviceAsync(CancellationToken.None);
        await room.QuestionAsync(Fallback,true,CancellationToken.None);
        var previous = draft.Current;
        await room.QuestionAsync(Fallback,true,CancellationToken.None);
        Assert.AreSame(previous,draft.Current);
        Assert.HasCount(2,draft.Current.Options);
        Assert.HasCount(1,draft.Asked);
        Assert.AreEqual("Идея",draft.Input);
        Assert.AreEqual("До этого",draft.PendingAnswer);
        Assert.IsEmpty(draft.Decisions);
        Assert.IsEmpty(replies);
    }

    [STATestMethod]
    public void OneClickSubmitsOnlyTheChoiceAndReconsideringRestoresUnsentText()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var l = new LocalizationService(); l.Load("ru");
        var view = new SongClipControl(l.T,new SongClipStore(files.File("projects")));
        view.OpenLightPro();
        var project = (SongClipProject)typeof(SongClipControl).GetField("_project",Flags)!.GetValue(view)!;
        var draft = project.LightPro!;
        // Simulate cancellation immediately after persistence and before any model/component access.
        typeof(SongClipControl).GetField("_lightRelease",Flags)!.SetValue(view,Task.FromCanceled(new CancellationToken(true)));
        void Open(int step)
        {
            draft.Step = step;
            typeof(SongClipControl).GetMethod("LightRefresh",Flags)!.Invoke(view,null);
        }
        T Find<T>(string id) where T:DependencyObject => ScenarioNavigationTests.LogicalDescendants(view)
            .OfType<T>().Single(x=>AutomationProperties.GetAutomationId(x)=="SongClip.LightPro."+id);
        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        draft.Topics = ["development","ending"];
        draft.Current = new("development",Fallback,[new("Ночь","Темно"),new("Утро","Светло")],"Смена сезона");
        draft.Asked.Add(draft.Current);
        Open(7);
        var input = Find<TextBox>("Answer");
        Assert.IsTrue(SpellCheck.GetIsEnabled(input));
        Assert.AreEqual("ru-ru",input.Language.IetfLanguageTag.ToLowerInvariant());
        input.Text = "Мой черновик";
        Click(Find<Button>("Advice"));
        Assert.IsEmpty(draft.Decisions);
        Assert.AreEqual("Мой черновик",input.Text);
        Click(Find<Button>("EditAdvice"));
        Assert.IsTrue(input.Text.Contains("Мой черновик") && input.Text.EndsWith("Смена сезона",StringComparison.Ordinal));
        var typed = input.Text;
        var ready = Find<Button>("Option.2");
        Click(ready);
        Assert.AreEqual("Ночь", draft.Decisions.Single().Answer);
        Assert.IsFalse(SpellCheck.GetIsEnabled(input));
        draft.Current = new("ending",Repeated,[],"Закрыть окно");
        Click(ready);
        Assert.HasCount(1,draft.Decisions);
        Open(8);
        Click(Find<Button>("Change.development"));
        Assert.AreEqual(typed,Find<TextBox>("Answer").Text);
        Click(Find<Button>("Advice"));
        Click(Find<Button>("AcceptAdvice"));
        Assert.AreEqual("Смена сезона",draft.Decisions.Single().Answer);
        typeof(SongClipControl).GetMethod("LightLeave",Flags)!.Invoke(view,[false]);
    }
}
