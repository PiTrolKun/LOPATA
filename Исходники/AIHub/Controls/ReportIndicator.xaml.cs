using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AIHub.Services.Reports;

namespace AIHub.Controls;

public partial class ReportIndicator : System.Windows.Controls.Button
{
    private ReportActivity _activity;

    public ReportIndicator()
    {
        InitializeComponent();
        Loaded += (_, _) => SystemParameters.StaticPropertyChanged += MotionChanged;
        Unloaded += (_, _) => SystemParameters.StaticPropertyChanged -= MotionChanged;
        IsVisibleChanged += (_, _) => Animate();
    }

    private void MotionChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(SystemParameters.ClientAreaAnimation))
            Dispatcher.InvokeAsync(Animate);
    }

    internal void Present(ReportActivity activity, string description)
    {
        ToolTip = description;
        AutomationProperties.SetName(this, description);
        if (_activity == activity) return;
        _activity = activity;
        Spade.Visibility = activity == ReportActivity.Sending ? Visibility.Collapsed : Visibility.Visible;
        Arrows.Visibility = activity == ReportActivity.Sending ? Visibility.Visible : Visibility.Collapsed;
        SetResourceReference(ForegroundProperty, activity switch
        {
            ReportActivity.Collecting or ReportActivity.Checking => "TextPrimaryBrush",
            ReportActivity.Error or ReportActivity.Invalid or ReportActivity.Conflict => "FirstLaunchDownloadAllBrush",
            _ => "TextSecondaryBrush"
        });
        Animate();
    }

    private void Animate()
    {
        Tilt.BeginAnimation(RotateTransform.AngleProperty, null);
        Dig.BeginAnimation(TranslateTransform.YProperty, null);
        Jump.BeginAnimation(TranslateTransform.XProperty, null);
        if (!IsVisible || !SystemParameters.ClientAreaAnimation) return;
        if (_activity == ReportActivity.Collecting)
        {
            Tilt.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(-18, 12, TimeSpan.FromMilliseconds(420))
            {
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, AccelerationRatio = .45
            });
            Dig.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-2, 2, TimeSpan.FromMilliseconds(420))
            {
                AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, AccelerationRatio = .45
            });
        }
        else if (_activity == ReportActivity.Sending)
        {
            var jump = new DoubleAnimationUsingKeyFrames
            {
                Duration = TimeSpan.FromMilliseconds(720), RepeatBehavior = RepeatBehavior.Forever
            };
            jump.KeyFrames.Add(new DiscreteDoubleKeyFrame(4, TimeSpan.Zero));
            jump.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, TimeSpan.FromMilliseconds(220)));
            jump.KeyFrames.Add(new DiscreteDoubleKeyFrame(-4, TimeSpan.FromMilliseconds(440)));
            Jump.BeginAnimation(TranslateTransform.XProperty, jump);
        }
    }
}
