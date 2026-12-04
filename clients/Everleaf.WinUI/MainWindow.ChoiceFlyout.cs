using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace Everleaf;

public sealed partial class MainWindow
{
    public sealed record ChoiceMenuItem(string Label, string Detail, bool Selected)
    {
        public string Checkmark => Selected ? "✓" : "";
        public Windows.UI.Text.FontWeight Weight => new() { Weight = Selected ? (ushort)600 : (ushort)400 };
    }

    private void SetChoiceFlyout(Button button, string currentLabel, IReadOnlyList<ChoiceMenuItem> items, Action<int> choose)
    {
        var resources = Microsoft.UI.Xaml.Application.Current.Resources;
        var caption = new Grid { ColumnSpacing = 9 };
        caption.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        caption.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        caption.Children.Add(new TextBlock { Text = currentLabel, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        var chevron = new FontIcon { Glyph = "\uE70D", FontSize = 10, Foreground = (Brush)resources["QuietBrush"], VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(chevron, 1);
        caption.Children.Add(chevron);
        button.Content = caption;
        AutomationProperties.SetItemStatus(button, currentLabel);

        var list = new ListView
        {
            ItemsSource = items, IsItemClickEnabled = true, SelectionMode = ListViewSelectionMode.None,
            Width = 232, MaxHeight = 264,
            ItemTemplate = (DataTemplate)resources["ChoiceFlyoutRowTemplate"],
            ItemContainerStyle = (Style)resources["ChoiceFlyoutRow"]
        };
        list.Resources["ListViewItemBackgroundPointerOver"] = resources["HoverBrush"];
        list.Resources["ListViewItemBackgroundPressed"] = resources["ActiveBrush"];
        AutomationProperties.SetName(list, AutomationProperties.GetName(button));
        var flyout = new Flyout
        {
            Content = list, Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            FlyoutPresenterStyle = (Style)resources["ChoiceFlyoutPresenter"],
            SystemBackdrop = new DesktopAcrylicBackdrop()
        };
        flyout.Opened += (_, _) => _openChoiceFlyout = flyout;
        flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(_openChoiceFlyout, flyout)) _openChoiceFlyout = null;
        };
        list.ItemClick += (_, args) =>
        {
            if (args.ClickedItem is not ChoiceMenuItem item) return;
            for (var index = 0; index < items.Count; index++)
            {
                if (!ReferenceEquals(items[index], item)) continue;
                flyout.Hide();
                choose(index);
                return;
            }
        };
        button.Flyout = flyout;
    }
}
