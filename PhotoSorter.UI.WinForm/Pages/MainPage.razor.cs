using PhotoSorter.UI.WinForm.Data;
using PhotoSorterEngine;

namespace PhotoSorter.UI.WinForm.Pages
{
    public partial class MainPage
    {
        private PageStateEnum PageState;
        private bool IndicatoVisible;

        private FolderTreeItem _source;
        private FolderTreeItem _dest;
        private ImportPlan? _plan;
        private ImportResult? _result;

        public IEnumerable<object> Source
        {
            get
            {
                return _source.Folders.Values;
            }
        }

        public IEnumerable<object> Dest
        {
            get
            {
                return _dest.Folders.Values.ToHashSet();
            }
        }

        public HashSet<TreeItemBase> DestItems
        {
            get { return _dest.Folders.Values.ToHashSet(); }
        }

        private void PreviewReturnClick()
        {
            _plan = null;
            PageState = PageStateEnum.SelectFolders;
        }

        private void ResultReturnClick()
        {
            PageState = PageStateEnum.SelectFolders;
        }

        private async Task ExecuteClick()
        {
            if (_plan is not { } plan) return;
            _plan = null;
            IndicatoVisible = true;
            try
            {
                _result = await Task.Run(() => MainPageState.Execute(plan));
                PageState = PageStateEnum.ShowResult;
            }
            finally { IndicatoVisible = false; }
        }

        public async Task ShowPreviewClick(FoldersData folderData)
        {
            IndicatoVisible = true;
            try
            {
                await Task.Run(() =>
                {
                    _plan = MainPageState.GetSourcePreview(folderData.Source, folderData.Dest);
                    _source = MainPageState.ParseFolders(folderData.Source, _plan.Items, i => i.Source);
                    _dest = MainPageState.ParseFolders(folderData.Dest, _plan.Items.Where(i => i.Destination != null), i => i.Destination!);
                    PageState = PageStateEnum.PreviewFolders;
                });
            }
            finally
            {
                IndicatoVisible = false;
            }
        }
    }
}
