using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services;
using Control = System.Windows.Controls.Control;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Controls;

public sealed partial class ModelExpertWindow
{
    private void RenderFlash()
    {
        string Flash(string key) => _l("Music.Flash." + key);
        _parameters.Children.Add(MusicWishUi.Text(Flash("ExpertHint")));
        foreach (var group in MusicFlashCatalog.Parameters.GroupBy(p => p.Group)) {
            _parameters.Children.Add(MusicWishUi.Text(L("Group." + group.Key), true));
            foreach (var parameter in group) {
                var key = parameter.Key;
                if (parameter.Group is "Random" or "PlanSampling" or "Sequence") {
                    AddParameter(parameter);
                    continue;
                }
                var text = Flash(key);
                Control editor;
                if (key is "abc" or "preview") {
                    editor = MusicWishUi.Check(text, _draft.Integer(key) == 1, value => {
                        _draft.Values[key] = value ? 1 : 0;
                        if (key == "abc") Render();
                        Changed();
                    });
                } else if (parameter.Choices is { } choices) {
                    _parameters.Children.Add(MusicWishUi.Text(text));
                    var box = new ComboBox { ItemsSource = choices, SelectedIndex = _draft.Integer(key) };
                    box.SelectionChanged += (_, _) => {
                        if (box.SelectedIndex < 0) return;
                        _draft.Values[key] = box.SelectedIndex;
                        Changed();
                    };
                    editor = box;
                } else {
                    _parameters.Children.Add(MusicWishUi.Text(text));
                    var input = new TextBox { Text = Number(_draft.Get(key)), Padding = new(4) };
                    input.TextChanged += (_, _) => {
                        _draft.Values[key] = int.TryParse(input.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var value)
                            ? value : double.NaN;
                        Changed();
                    };
                    editor = input;
                }
                editor.Margin = new(0, 3, 0, 4);
                editor.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
                editor.MinWidth = 160;
                AutomationProperties.SetAutomationId(editor, "Music.Expert." + key);
                AutomationProperties.SetName(editor, text);
                _parameters.Children.Add(editor);
                _parameters.Children.Add(MusicWishUi.Text(Flash(key + ".Hint")));
            }
        }
    }
}
