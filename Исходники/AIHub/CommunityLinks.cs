using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace AIHub;

internal static class CommunityLinks
{
    internal const string Telegram = "https://t.me/LOPATA_AI_Hub";

    internal static Canvas TelegramIcon()
    {
        var icon = new Canvas { Width = 24, Height = 24 };
        icon.Children.Add(new Ellipse
        {
            Width = 24, Height = 24,
            Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(38, 165, 228))
        });
        icon.Children.Add(new System.Windows.Shapes.Path
        {
            Fill = System.Windows.Media.Brushes.White,
            Data = Geometry.Parse("M4.6,11.3 L18.3,5.9 Q19.4,5.5 19.1,7 L16.9,17.7 " +
                "Q16.7,18.9 15.6,18.2 L10.5,14.4 Q9.9,14 10.6,13.4 L16.3,8.5 " +
                "Q16.6,8.1 16,8.4 L8.6,13 Q8.1,13.3 7.4,13.1 L4.6,12.2 Q3.4,11.8 4.6,11.3 Z")
        });
        return icon;
    }
}
