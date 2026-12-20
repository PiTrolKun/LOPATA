using AIHub.Models;
using AIHub.Services;
using AIHub.Services.VideoRepair;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Point = System.Windows.Point;
using Color = System.Windows.Media.Color;
using MessageBox = System.Windows.MessageBox;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Panel = System.Windows.Controls.Panel;
using Cursors = System.Windows.Input.Cursors;
using Rectangle = System.Windows.Shapes.Rectangle;
using Path = System.IO.Path;

namespace AIHub.Controls;

public partial class VideoRepairView
{
    string StateText(VrpLayer l) => l.Id==P.Job?.LayerId?T("InProgress"):
        !l.Enabled?T("Disabled"):l.AcceptedId!=""?T("Enabled"):l.Variants.Count>0?T("Review"):T("Draft");
    string Describe(VrpLayer l) => $"{l.Name}   {Stamp(l.Edit.StartFrame)} – {Stamp(l.Edit.EndFrame)}   ·   {StateText(l)}";

    void AddLayer(bool initial=false)
    {
        if (!Ready || cropping || !initial && extra!=null) return;
        var copyRange=Selected != null && position >= Edit.StartFrame && position < Edit.EndFrame;
        var layer=new VrpLayer { Name=F("Layer",P.Layers.Count+1),
            Edit=new VrpEdit {StartFrame=copyRange?Edit.StartFrame:position,
                EndFrame=copyRange?Edit.EndFrame:session.SuggestedEnd(position),Seed=Random.Shared.Next()} };
        P.Layers.Add(layer); SelectLayer(layer);
    }
    void SelectLayer(VrpLayer layer)
    {
        if (cropping || extra!=null && P.SelectedLayerId!="" && P.SelectedLayerId!=layer.Id) return;
        bool reset=candidate!=null;
        // An accepted preview already has the exact stack used for playback and export.
        bool keep=reset && Selected is { Enabled:true } current && current.AcceptedId==candidate!.Id
            && previewFile!=null && refreshing==null;
        bool selectionChanged=P.SelectedLayerId!=layer.Id;
        candidate=null; stroke=null;
        P.SelectedLayerId=layer.Id;
        ClearTracking();
        updating=true;
        LayerName.Text=layer.Name; Prompt.Text=Edit.Prompt;
        updating=false;
        _=UpdateSampleAsync();
        ShowAnchors(); RenderVariants(); Display(true); DrawFilm(); RefreshEnabled(); Profile();
        if (keep)
        {
            LayoutFrame();
            ReviewControls();
            MarkButtons();
            if (Status.Text!=T("Unsaved")) Say(T("Ready"));
        }
        else if (reset) UpdatePreview();
        if (selectionChanged) Changed();
    }

    void ApplyViewSettings(VrpEdit e)
    {
        bool surface=e.Method=="surface";
        Expression.Visibility=Show(e.Method=="detail");
        Expression.ToolTip=T("ExpressionHelp");
        Highlight(Expression,e.Expression);
        Highlight(Normal,!e.Lite && !surface); Highlight(Lite,e.Lite && !surface);
        Highlight(ControlNet,e.ControlNet && !surface); Highlight(Detail,e.Method=="detail"); Highlight(Surface,surface);
        ProfileHint.Text=T(surface?"SurfaceHelp":e.Method=="detail"?"DetailHelp":e.ControlNet?"ControlHelp":e.Lite?"LiteHelp":"NormalHelp");
        Surface.ToolTip=T("SurfaceHelp"); Detail.ToolTip=T("DetailHelp");
    }
    void Profile() { if (Selected!=null) ApplyViewSettings(Edit); }
    async Task<bool> OfferDownloadAsync(bool lite, bool control, bool expression)
    {
        if (!components.NeedsDownload(lite, control, expression)) return true;
        bool ready = false;
        await WorkAsync(async ct =>
        {
            ready = await components.PrepareAsync(owner, lite, control, ct, expression);
        }, "Checking");
        return ready && !disposed;
    }

    async Task ProfileAsync(bool lite, bool control, bool? expression = null)
    {
        if (!Writable || Running) return;
        var edit = Edit;
        bool preserve = edit.Method == "detail" && (expression ?? edit.Expression);
        bool surface = edit.Method == "surface";
        if (!surface && lite == edit.Lite && control == edit.ControlNet && preserve == edit.Expression) return;
        try
        {
            bool adding = surface || lite != edit.Lite || control && !edit.ControlNet || preserve && !edit.Expression;
            if (adding && !await OfferDownloadAsync(lite, control, preserve)) return;
            edit.Expression = preserve;
            edit.Lite = lite;
            edit.ControlNet = control;
            if (surface) edit.Method = "model";
            Profile();
            Changed();
        }
        catch (Exception ex) { Error(ex); }
    }
}
