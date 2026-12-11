using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using PhotoSorter.Workbench;

namespace PhotoSorter.UI.Uno;

public sealed class GridCard(FileRow row) : ObservableObject
{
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
