using PhotoSorter.Workbench;
using Windows.Storage.Pickers;

namespace PhotoSorter.UI.Uno;

public sealed class DesktopFolderSelection : IFolderSelection
{
    public async Task<string?> PickAsync()
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        return (await picker.PickSingleFolderAsync())?.Path;
    }
}
