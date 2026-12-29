using System.Windows;
using AIHub.Services.SongClip;
using W = System.Windows.Controls;
using M = System.Windows.Media;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private UIElement VoiceControls()
    {
        static W.Button Compact(W.Button button)
        {
            button.Padding = new(5, 5, 5, 5);
            button.FontSize = 15;
            button.VerticalAlignment = VerticalAlignment.Stretch;
            return button;
        }

        void Add(string prefix, string name)
        {
            var item = Mat.AddPart(prefix, MT(name));
            LightChanged(); LightRefresh();
            if (_voiceRanges.Length > 0) ChooseVoices(item.Id);
        }

        W.Button Plus(string prefix, string name)
        {
            var button = Compact(LightButton(prefix + "+", () => Add(prefix, name), "Materials.Add." + name, true));
            button.Background = new M.SolidColorBrush(VoiceTint(prefix));
            button.FontSize = 19;
            return button;
        }

        var choices = MS();
        var manual = MS();
        var buttons = MS();
        var existing = Mat.Parts is [var part] && (part.Id.StartsWith('Ж') || part.Id.StartsWith('М')) ? part : null;
        var solo = Compact(MB("Solo", () =>
        {
            if (existing != null)
            {
                FixSoloVoice(existing);
                return;
            }
            buttons.IsEnabled = false;
            manual.Visibility = Visibility.Collapsed;
            choices.Children.Add(SoloChoices());
        }));
        buttons.Children.Add(MG((1, Plus("Ж", "Female")), (1, Plus("М", "Male")), (2, solo)));
        buttons.IsEnabled = !Mat.SinglePerformer;
        if (Mat.SinglePerformer)
        {
            var id = Mat.Parts[0].Id;
            return MS(buttons, LightButton(MT("AssignSolo", id), () => MarkVoice([id]), "Materials.Assign"));
        }

        W.TextBlock Caption(string text)
        {
            var hint = MaterialHint(text);
            hint.TextAlignment = TextAlignment.Center;
            hint.FontSize = 13;
            return hint;
        }
        solo.ToolTip = MT("SoloHint");
        manual.Children.Add(MG((1, Caption(MT("NextVoice", Mat.NextId("Ж")))),
            (1, Caption(MT("NextVoice", Mat.NextId("М")))),
            (2, Caption(existing == null ? MT("SoloChoose") : MT("SoloAll", existing.Id)))));
        manual.Children.Add(MG((1, Compact(MB("Other", () => Add("Г", "Other")))), (1, Compact(MB("Choir", () => Add("Х", "Choir"))))));
        manual.Children.Add(MG((1, Compact(MB("Assign", () => ChooseVoices(), true))), (1, Compact(MB("Clear", () => MarkVoice(null))))));
        return MS(buttons, manual, choices);
    }

    private UIElement SoloChoices()
    {
        W.StackPanel Voices(string prefix, string label)
        {
            var options = MS();
            var voices = Mat.Parts.Where(p => p.Id.StartsWith(prefix, StringComparison.Ordinal)).ToList();
            if (voices.Count == 0) voices.Add(new LightPart { Id = Mat.NextId(prefix), Name = MT(label) });
            foreach (var voice in voices)
            {
                var button = LightButton(voice.Id + " · " + voice.Name, () => FixSoloVoice(voice),
                    "Materials.Solo." + voice.Id, true);
                button.Background = new M.SolidColorBrush(VoiceTint(prefix));
                options.Children.Add(button);
            }
            return options;
        }
        var selection = MS(LightText(MT("SoloHint"), 15));
        if (Mat.Parts.Count > 0) selection.Children.Add(LightText(MT("SoloReplace"), 15, true));
        selection.Children.Add(MG((1, Voices("Ж", "Female")), (1, Voices("М", "Male"))));
        selection.Children.Add(MB("Cancel", LightRefresh));
        return selection;
    }

    private void FixSoloVoice(LightPart voice)
    {
        Mat.FixSinglePerformer(voice, _project.Timings);
        ResetVoiceEditor();
        if (Mat.Cards.Count > 0) UpdateLightReferences();
        LightChanged(); LightRefresh(); Checkpoint();
    }
}
