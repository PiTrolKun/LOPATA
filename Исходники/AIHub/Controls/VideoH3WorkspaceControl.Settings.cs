using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using AIHub.Models;
using AIHub.Services.VideoPreparation;

namespace AIHub.Controls;

internal sealed partial class VideoH3WorkspaceControl
{
    private TextBlock _rawLabel = new();
    private System.Windows.Controls.ComboBox? _resolution;
    private System.Windows.Controls.Button _exportVideo = new(), _sendEditor = new();
    internal Func<int, bool>? ConfirmDenoSwitch { get; set; }
    private bool UsesDeno => S.DenoOutput != 0;
    private string ResolutionChoice => UsesDeno ? "deno-" + S.DenoOutput : S.Width + " × " + S.Height;
    private void BuildSettings()
    {
        var building = _building; _building = true; _settings.Children.Clear();
        var basic = Group(_settings, "H3Basic", true);
        S.RunMode = "automatic";
        Preset(basic, "H3TargetSeconds", S.TargetSeconds, [0, 15, 30, 60, 90, 120, 180, 300, 600, 1800, 3600], v => S.TargetSeconds = v, "H3ProjectDuration"); Hint(basic, "H3TargetHint");
        Preset(basic, "H3ClipSeconds", S.ClipSeconds, [5, 8, 10, 12, 15], v => S.ClipSeconds = v); Hint(basic, "H3DurationHint");
        Pick(basic, "H3Aspect", S.Aspect, VideoH3WorkspaceState.Aspects, v => { S.Aspect = v; SetResolution(.98); }, true);
        var draft = new VideoH3Settings { Aspect = S.Aspect }; VideoH3WorkspaceState.Resolution(draft, .4);
        var native = new VideoH3Settings { Aspect = S.Aspect }; VideoH3WorkspaceState.Resolution(native, .98);
        var resolutions = new[] { (draft.Width, draft.Height), (native.Width, native.Height), (S.Width, S.Height) }.Distinct().ToArray();
        _resolution = Pick(basic, "H3Resolution", ResolutionChoice,
            resolutions.Select(r => r.Item1 + " × " + r.Item2)
                .Concat(S.DenoQuality == DenoQuality.None || !UsesDeno ? ["deno-1080", "deno-2160"] : new[] { "deno-2160" }), v =>
        {
            if (v.StartsWith("deno-", StringComparison.Ordinal))
                S.OutputHeight = S.DenoOutput = S.DenoQuality == DenoQuality.None ? int.Parse(v.AsSpan(5), CultureInfo.InvariantCulture) : 2160;
            else
            {
                if (UsesDeno) S.OutputHeight = 0;
                S.DenoOutput = 0;
                var size = v.Split('×'); S.Width = int.Parse(size[0]); S.Height = int.Parse(size[1]);
            }
            _drafts.Remove("H3Width"); _drafts.Remove("H3Height"); BuildSettings();
            BuildFiles();
        }, true);
        for (var i = 0; i < resolutions.Length; i++)
        {
            var r = resolutions[i]; var id = r.Item1 + " × " + r.Item2;
            var caption = id + (r == (draft.Width, draft.Height) ? " · " + T("H3DraftResolution") : r == (native.Width, native.Height) ? " · " + T("H3NativeResolution") : "");
            _resolution.Items[i] = new Choice(id, caption);
        }
        if (_resolution.Items.Count == resolutions.Length + 2)
            _resolution.Items[resolutions.Length] = new Choice("deno-1080", "Deno RTX · 1080p");
        _resolution.Items[_resolution.Items.Count - 1] = new Choice("deno-2160", "Deno RTX · 4K");
        _resolution.SelectedItem = _resolution.Items.OfType<Choice>().Single(c => c.Id == ResolutionChoice);
        Hint(basic, "H3FpsHint");
        if (UsesDeno)
        {
            var steps = S.DenoTurbo ? VideoH3DenoProfile.TurboSteps : S.DenoSteps == 0 ? 30 : S.DenoSteps;
            Preset(basic, "H3Steps", steps, [8, 12, 16, 20, 24, 30, 32, 40, 50],
                v => S.DenoSteps = (int)v).IsEnabled = !S.DenoTurbo;
            var accelerationHint = S.DenoTurbo ? "SongClip.DenoAccelerateWithTurbo" : "SongClip.DenoAccelerateHint";
            Check(basic, "H3DenoAccelerate", S.DenoTurbo || S.DenoAccelerate,
                v => S.DenoAccelerate = v, enabled: !S.DenoTurbo, hint: _l(accelerationHint));
            Check(basic, "H3DenoTurbo", S.DenoTurbo, v => { S.DenoTurbo = v; BuildSettings(); },
                hint: T("H3DenoTurboHint"));
            var quality = new DenoQualityOptions(key => _l(key), "VideoPrep.H3DenoQuality", value =>
            {
                S.DenoQuality = value;
                if (value != DenoQuality.None)
                {
                    S.DenoOutput = S.OutputHeight = 2160;
                    _building = true;
                    try { _resolution.SelectedItem = _resolution.Items.OfType<Choice>().Single(choice => choice.Id == ResolutionChoice); }
                    finally { _building = false; }
                }
                BuildFiles();
                Changed();
            });
            quality.Refresh(S.DenoQuality, supportsPerformer: false);
            basic.Children.Add(quality);
        }
        else
            Preset(basic, "H3Steps", S.Steps, [8, 12, 16, 20, 24, 32, 40, 50], v => S.Steps = (int)v);
        Number(basic, "H3Seed", S.Seed, -1, 9007199254740991, v => S.Seed = (long)v, true); Hint(basic, "H3SeedHint");
        Pick(basic, "H3Audio", S.AudioMode, ["native", "mute"], v => S.AudioMode = v);
        Pick(basic, "H3ReferenceSize", S.ReferenceSize, ["match", "max"], v => S.ReferenceSize = v); Hint(basic, "H3ReferenceSizeHint");
        if (S.Turbo != "off" || !string.IsNullOrEmpty(S.ContentLoraFile))
        {
            basic.Children.Add(Label(T("H3LegacySettings")));
            basic.Children.Add(ActionButton("H3ResetLegacy", "ResetLegacy", () =>
            { S.Turbo = "off"; S.TurboFile = ""; S.ContentLoraFile = ""; BuildSettings(); Changed(); }));
        }
        var continuation = Group(_settings, "H3ContinuationGroup");
        Pick(continuation, "H3Continuation", S.Continuation, VideoH3WorkspaceState.Operations, v => S.Continuation = v);
        Pick(continuation, "H3PinMode", S.PinMode, ["masked", "guide", "both"], v => S.PinMode = v);
        Pick(continuation, "H3ContextFrames", S.ContextFrames.ToString(CultureInfo.InvariantCulture), ["5", "22", "39", "56", "90", "141"], v => S.ContextFrames = int.Parse(v, CultureInfo.InvariantCulture), true);
        Preset(continuation, "H3AudioContext", S.AudioContextFrames, [0, 5, 22, 39, 56, 90, 141, 240], v => S.AudioContextFrames = (int)v, "H3AsVideo");
        Preset(continuation, "H3MaskHold", S.MaskHold, [0, .1, .25, .5, .75, 1], v => S.MaskHold = v);
        Preset(continuation, "H3MaskRamp", S.MaskRampFrames, [0, 5, 17, 34, 51, 90, 141, 256], v => S.MaskRampFrames = (int)v); Hint(continuation, "H3ContextHint");
        var engine = Group(_settings, "H3EngineGroup");
        Pick(engine, "H3Sampler", S.Sampler, ["res_multistep", "euler"], v => S.Sampler = v, true);
        Pick(engine, "H3Scheduler", S.Scheduler, ["simple", "beta"], v => S.Scheduler = v, true);
        Preset(engine, "H3VideoShift", S.VideoShift, [1, 3, 6, 8, 10, 12, 16, 20, 30, 40], v => S.VideoShift = (int)v);
        Preset(engine, "H3AudioShift", S.AudioShift, [1, 2, 3, 6, 8, 12, 20, 40], v => S.AudioShift = (int)v);
        if (!UsesDeno)
            Pick(engine, "H3Attention", S.Attention, Lite ? ["pytorch"] : ["pytorch", "sage"], v => S.Attention = v, true);
        if (!Lite && !UsesDeno)
        {
        Check(engine, "H3Spectrum", S.Spectrum, v => S.Spectrum = v);
        Check(engine, "H3KitchenUnavailable", false, _ => { }, false);
        Check(engine, "H3SparseUnavailable", false, _ => { }, false); Hint(engine, "H3AccelerationHint");
        }
        var memory = Group(_settings, "H3MemoryGroup");
        Pick(memory, "H3Memory", S.MemoryMode, ["auto", "gpu", "offload"], v => S.MemoryMode = v);
        Preset(memory, "H3Reserve", S.VramReserveGb, [0, 1, 2, 3, 4, 6, 8, 12, 16], v => S.VramReserveGb = v);
        if (!Lite)
        {
        Preset(memory, "H3Window", S.WindowSeconds, [1, 2, 3, 5, 8, 10, 15], v => S.WindowSeconds = v);
        Preset(memory, "H3Overlap", S.OverlapSeconds, [0, .25, .5, 1, 1.3, 2, 3, 5], v => S.OverlapSeconds = v);
        }
        Preset(memory, "H3DecodeWindow", S.DecodeSeconds, [1, 2, 3, 5, 8, 10, 15], v => S.DecodeSeconds = v); Hint(memory, Lite ? "H3LiteMemoryHint" : "H3MemoryHint");
        if (!Lite && !UsesDeno)
        {
        var upscale = Group(_settings, "H3UpscaleGroup");
        Check(upscale, "H3Upscale", S.Upscale, v => S.Upscale = v);
        Preset(upscale, "H3UpscaleSize", S.UpscaleMegapixels, [.5, 1, 2, 3, 4, 6, 8], v => S.UpscaleMegapixels = v);
        Preset(upscale, "H3Refine", S.RefineAmount, [0, .1, .2, .3, .5, .75, 1], v => S.RefineAmount = v);
        Preset(upscale, "H3RefineSteps", S.RefineSteps, [4, 8, 10, 12, 16, 20, 32, 50], v => S.RefineSteps = (int)v);
        Check(upscale, "H3KeepAudio", S.PreserveAudio, v => S.PreserveAudio = v);
        Check(upscale, "H3TemporalChunking", true, _ => { }, false); Hint(upscale, "H3UpscaleHint");

        }
        _building = building;
    }
    private void SetResolution(double megapixels)
    {
        VideoH3WorkspaceState.Resolution(S, megapixels); _drafts.Remove("H3Width"); _drafts.Remove("H3Height");
        BuildSettings(); Changed();
    }
    private void BuildFiles()
    {
        var building = _building; _building = true; _files.Children.Clear();
        var heading = Label(T("H3ProjectGroup")); heading.FontWeight = FontWeights.SemiBold; _files.Children.Add(heading);
        _files.Children.Add(Label(_project.Title)); Hint(_files, "H3ProjectFormat");
        TextField(_files, "H3ExportName", S.ExportName, v => S.ExportName = v);
        QualityChoice(_files);
        Preset(_files, "H3OutputHeight", S.OutputHeight, UsesDeno && S.DenoQuality != DenoQuality.None
            ? [720, 2160] : [0, 720, 1080, 2160], v => SetOutputHeight((int)v), "H3AsVideo");
        Hint(_files, UsesDeno ? "H3DenoSizeHint" : "H3ScaleHint");
        Hint(_files, "H3FutureFile");
        _files.Children.Add(ActionButton("Save", "Save", () => Request(SaveRequested)));
        _files.Children.Add(ActionButton("H3SaveAs", "SaveAs", () => Request(SaveAsRequested)));
        _files.Children.Add(ActionButton("H3ExportPreparation", "ExportPreparation", () => Request(ExportRequested)));
        _exportVideo = ActionButton("H3ExportVideo", "H3ExportVideo", () => _ = ExportVideoAsync()); _files.Children.Add(_exportVideo);
        _sendEditor = ActionButton("H3SendEditor", "H3SendEditor", () => { if (SelectedVideo is { } path) SendEditorRequested?.Invoke(path); }); _files.Children.Add(_sendEditor);
        RefreshResultActions();
        _rawLabel = Label("");
        _files.Children.Add(_rawLabel); RefreshRequestedSummary();
        _building = building;
    }
    private void SetOutputHeight(int height)
    {
        S.OutputHeight = height;
        var previous = S.DenoOutput;
        if (height == 720) S.DenoOutput = 0;
        else if (height is 1080 or 2160 && (UsesDeno || AskDenoSwitch(height)))
            S.OutputHeight = S.DenoOutput = S.DenoQuality == DenoQuality.None ? height : 2160;
        if (previous != S.DenoOutput) { BuildSettings(); BuildFiles(); }
    }

    private bool AskDenoSwitch(int height)
    {
        if (ConfirmDenoSwitch is { } confirm) return confirm(height);
        if (Window.GetWindow(this) is not { } owner) return false;
        var size = height == 2160 ? "4K" : "1080p";
        return System.Windows.MessageBox.Show(owner, string.Format(CultureInfo.CurrentCulture, T("H3DenoSwitch"), size),
            "Deno RTX", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes) == MessageBoxResult.Yes;
    }
    private void QualityChoice(StackPanel panel)
    {
        var percent = VideoH3Quality.ToPercent(S.Crf);
        var values = new[] { 20, 40, 60, 80, 90, 100, percent }.Distinct().Order().ToArray();
        var choice = Pick(panel, "H3Quality", percent.ToString(CultureInfo.InvariantCulture),
            values.Select(v => v.ToString(CultureInfo.InvariantCulture)),
            v => S.Crf = VideoH3Quality.ToCrf(int.Parse(v, CultureInfo.InvariantCulture)), true);
        for (var i = 0; i < values.Length; i++) choice.Items[i] = new Choice(values[i].ToString(CultureInfo.InvariantCulture), values[i] + "%");
        choice.SelectedItem = choice.Items.OfType<Choice>().Single(c => c.Id == percent.ToString(CultureInfo.InvariantCulture));
        choice.ToolTip = T("H3QualityHint");
    }
    private void RefreshRequestedSummary()
    {
        _rawLabel.Text = T("H3RawDuration") + " " + (VideoH3WorkspaceState.RawFrames(S.ClipSeconds) / 24d).ToString("0.###", CultureInfo.CurrentCulture);
        _resultMode.Text = T(S.RunMode == "review" ? "H3EmptyFragments" : "H3EmptyWholeVideo");
        if (_resolution is not null)
        {
            var value = ResolutionChoice;
            var building = _building; _building = true;
            if (!_resolution.Items.OfType<Choice>().Any(c => c.Id == value)) _resolution.Items.Add(new Choice(value, value));
            _resolution.SelectedItem = _resolution.Items.OfType<Choice>().Single(c => c.Id == value); _building = building;
        }
    }
}
