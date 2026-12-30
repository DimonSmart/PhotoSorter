using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using PhotoSorter.Workbench;
using PhotoSorterEngine;

namespace PhotoSorter.UI.Uno;

public sealed class GridCard(FileRow row, double tileSize) : ObservableObject
{
    public double Width => tileSize - 6;
    public double Height => tileSize;
    public string Caption => $"{Row.Date} · {Row.Action} · {Row.Attention}";
    public string Badge => Row.Result != null ? Row.Attention :
        string.Join(" · ", new[] {
            Row.Item.Action is ImportAction.Copy or ImportAction.Move ? "" : Row.Action,
            Row.Attention == "OK" ? "" : Row.Attention
        }.Where(value => value.Length > 0));
    private bool isSelected;
    public FileRow Row { get; } = row;
    public bool IsSelected
    {
        get => isSelected;
        set
        {
            if (SetProperty(ref isSelected, value))
            {
                OnPropertyChanged(nameof(BorderThickness));
                OnPropertyChanged(nameof(BorderBrush));
            }
        }
    }
    public Thickness BorderThickness => new(IsSelected ? 2 : 1);
    public Brush BorderBrush => new SolidColorBrush(IsSelected ? Microsoft.UI.Colors.DodgerBlue : Microsoft.UI.Colors.Gray);
}
