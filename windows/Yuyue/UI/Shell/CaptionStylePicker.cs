using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;
using Yuyue.Core;
using Yuyue.Design;

namespace Yuyue.UI.Shell;

/// <summary>
/// Every style in one uniform grid, 竖笺 last like any other card. The desktop caption's
/// quick sheet and the settings dialog both use this, so a style card only ever has one look
/// (same as Apple's <c>CaptionStylePicker</c> / Android's <c>CaptionStylePicker</c>).
/// </summary>
internal static class CaptionStylePicker
{
    public static StackPanel Build(bool dark, int columns, Action onChanged)
    {
        var service = DesktopCaptionService.Shared;
        var p = ThemeHelper.Palette(dark);
        var accent = service.AppAccent(dark);
        var selected = service.Settings.Style;

        var panel = new StackPanel { Spacing = 8 };
        var styles = DesktopCaptionService.AllStyles.ToList();
        var grid = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        for (int c = 0; c < columns; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        int rows = (styles.Count + columns - 1) / columns;
        for (int r = 0; r < rows; r++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int i = 0; i < styles.Count; i++)
        {
            var st = styles[i];
            var card = BuildCard(st, st.Id == selected, accent, p, () =>
            {
                service.UpdateSettings(s => s with { Style = st.Id });
                onChanged();
            });
            Grid.SetRow(card, i / columns);
            Grid.SetColumn(card, i % columns);
            grid.Children.Add(card);
        }
        panel.Children.Add(grid);
        return panel;
    }

    /// <summary>One style tile: name + signature dot, short tag below. Selected = the app tint, 1.5px.</summary>
    private static Button BuildCard(CaptionStyleMeta st, bool selected, Color accent, YYPalette p, Action onClick)
    {
        var dot = new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = new SolidColorBrush(ColorFromArgb(st.Signature)),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var name = new TextBlock
        {
            Text = L10n.T(st.Name),
            FontSize = 12,
            FontWeight = selected ? FontWeights.SemiBold : FontWeights.Medium,
            Foreground = ThemeHelper.Brush(p.T1),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(dot, 1);
        head.Children.Add(name);
        head.Children.Add(dot);

        // Flat: a soft fill, no hairline; the selected card is the tint's 1.5px stroke.
        var bg = new SolidColorBrush(selected ? Color.FromArgb(15, accent.R, accent.G, accent.B) : p.Inset);
        var btn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(9, 7, 9, 7),
            CornerRadius = new CornerRadius(10),
            Background = bg,
            BorderBrush = new SolidColorBrush(selected ? accent : Color.FromArgb(0, 0, 0, 0)),
            BorderThickness = new Thickness(selected ? 1.5 : 0),
            UseSystemFocusVisuals = false,
            Content = new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    head,
                    new TextBlock
                    {
                        Text = L10n.T(st.Tag),
                        FontSize = 10,
                        Foreground = ThemeHelper.Brush(p.T3),
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    },
                },
            },
        };
        btn.Resources["ButtonBackground"] = bg;
        btn.Resources["ButtonBackgroundPointerOver"] = bg;
        btn.Resources["ButtonBackgroundPressed"] = bg;
        btn.Click += (_, _) => onClick();
        return btn;
    }

    private static Color ColorFromArgb(uint argb) =>
        Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
}
