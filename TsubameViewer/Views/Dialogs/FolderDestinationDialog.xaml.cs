using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.DependencyInjection;
using I18NPortable;
using TsubameViewer.Core.Models.SourceFolders;
using TsubameViewer.Helpers;
using TsubameViewer.Services;
using Windows.Storage;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;

namespace TsubameViewer.Views.Dialogs;

public sealed partial class FolderDestinationDialog : ContentDialog
{
    readonly SourceStorageItemsRepository _sourceStorageItemsRepository;
    readonly RangeObservableCollection<FolderDestinationEntry> _registeredRoots = [];
    readonly RangeObservableCollection<FolderDestinationEntry> _allFolders = [];
    readonly RangeObservableCollection<FolderDestinationEntry> _visibleFolders = [];
    FolderDestinationEntry? _currentRoot;
    StorageFolder? _currentFolder;
    StorageFolder? _selectedFolder;
    int _folderLoadVersion;

    public FolderDestinationDialog(
        SourceStorageItemsRepository sourceStorageItemsRepository,
        StorageFolder? startingFolder,
        string? selectedFolderPath)
    {
        InitializeComponent();
        _sourceStorageItemsRepository = sourceStorageItemsRepository;
        StartingFolder = startingFolder;
        SelectedFolderPath = selectedFolderPath;
        IsPrimaryButtonEnabled = false;
        IsSecondaryButtonEnabled = false;
        foreach (var registration in _sourceStorageItemsRepository.GetParsistantItemsFromCache().OrderBy(x => x.Order))
        {
            if (string.IsNullOrWhiteSpace(registration.Path)
                || _registeredRoots.Any(x => string.Equals(x.Path, registration.Path, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var name = Path.GetFileName(registration.Path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(name)) { name = registration.Path; }
            _registeredRoots.Add(new FolderDestinationEntry(name, registration.Path));
        }

        _allFolders.AddRange(_registeredRoots);
        RefreshVisibleFolders();
    }

    public List<FolderDestinationBreadcrumb> Breadcrumbs { get; } = [];

    StorageFolder? StartingFolder { get; }
    string? SelectedFolderPath { get; }
    public StorageFolder? SelectedFolder => _selectedFolder;

    public async Task InitializeAsync()
    {
        await InitializeLocationAsync(StartingFolder, SelectedFolderPath);
    }

    async Task InitializeLocationAsync(StorageFolder? startingFolder, string? selectedFolderPath)
    {
        StorageFolder? selectedFolder = null;
        if (!string.IsNullOrWhiteSpace(selectedFolderPath))
        {
            selectedFolder = await _sourceStorageItemsRepository.TryGetStorageItemFromPath(selectedFolderPath) as StorageFolder;
        }

        _currentRoot = FindRegisteredRoot(selectedFolder?.Path ?? startingFolder?.Path);
        if (_currentRoot == null)
        {
            CurrentFolderText.Text = "MoveToFolder_SelectRegisteredFolder".Translate();
            return;
        }

        var rootFolder = await ResolveFolderAsync(_currentRoot.Path);
        if (rootFolder == null)
        {
            _currentRoot = null;
            CurrentFolderText.Text = "MoveToFolder_SelectRegisteredFolder".Translate();
            return;
        }

        if (selectedFolder != null && IsWithinRoot(selectedFolder.Path, _currentRoot.Path))
        {
            _selectedFolder = selectedFolder;
            var parentPath = Path.GetDirectoryName(selectedFolder.Path);
            _currentFolder = string.IsNullOrEmpty(parentPath) || !IsWithinRoot(parentPath, _currentRoot.Path)
                ? rootFolder
                : await ResolveFolderAsync(parentPath) ?? rootFolder;
        }
        else if (startingFolder != null && IsWithinRoot(startingFolder.Path, _currentRoot.Path))
        {
            _currentFolder = startingFolder;
            _selectedFolder = startingFolder;
        }
        else
        {
            _currentFolder = rootFolder;
            _selectedFolder = rootFolder;
        }

        UpdateDestinationDisplay();
        await LoadCurrentFolderAsync();
    }

    FolderDestinationEntry? FindRegisteredRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) { return null; }
        return _registeredRoots
            .Where(root => IsWithinRoot(path, root.Path))
            .OrderByDescending(root => root.Path.Length)
            .FirstOrDefault();
    }

    static bool IsWithinRoot(string path, string rootPath)
    {
        return string.Equals(path, rootPath, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(rootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    async Task<StorageFolder?> ResolveFolderAsync(string path)
    {
        return await _sourceStorageItemsRepository.TryGetStorageItemFromPath(path) as StorageFolder;
    }

    async Task LoadCurrentFolderAsync()
    {
        var version = ++_folderLoadVersion;
        _allFolders.Clear();
        if (_currentFolder == null)
        {
            _allFolders.AddRange(_registeredRoots);
        }
        else
        {
            var children = await _currentFolder.GetFoldersAsync();
            if (version != _folderLoadVersion) { return; }
            _allFolders.AddRange(children.Select(folder => new FolderDestinationEntry(folder.Name, folder.Path, folder)));
        }

        CurrentFolderText.Text = _currentFolder?.Path ?? "MoveToFolder_SelectRegisteredFolder".Translate();
        ParentFolderButton.IsEnabled = CanNavigateToParent();
        RegisteredFoldersButton.IsEnabled = _currentFolder != null;
        AddFolderInCurrentFolderButton.IsEnabled = _currentFolder != null;
        UseCurrentFolderButton.IsEnabled = _currentFolder != null || FolderListView.SelectedItem != null;
        RebuildBreadcrumbs();
        RefreshVisibleFolders();
        FolderListView.SelectedItem = _visibleFolders.FirstOrDefault(folder =>
            string.Equals(folder.Path, _selectedFolder?.Path, StringComparison.OrdinalIgnoreCase));
    }

    bool CanNavigateToParent()
    {
        if (_currentFolder == null || _currentRoot == null) { return false; }
        var parentPath = Path.GetDirectoryName(_currentFolder.Path);
        return !string.IsNullOrEmpty(parentPath)
            && !string.Equals(parentPath, _currentFolder.Path, StringComparison.OrdinalIgnoreCase)
            && IsWithinRoot(parentPath, _currentRoot.Path);
    }

    void RebuildBreadcrumbs()
    {
        Breadcrumbs.Clear();
        if (_currentFolder == null || _currentRoot == null) { return; }

        var pathChain = new List<string>();
        var path = _currentFolder.Path;
        while (IsWithinRoot(path, _currentRoot.Path))
        {
            pathChain.Add(path);
            if (string.Equals(path, _currentRoot.Path, StringComparison.OrdinalIgnoreCase)) { break; }
            var parentPath = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(parentPath)) { break; }
            path = parentPath;
        }

        pathChain.Reverse();
        foreach (var breadcrumbPath in pathChain)
        {
            var name = string.Equals(breadcrumbPath, _currentRoot.Path, StringComparison.OrdinalIgnoreCase)
                ? _currentRoot.Name
                : Path.GetFileName(breadcrumbPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            Breadcrumbs.Add(new FolderDestinationBreadcrumb(name, breadcrumbPath));
        }
    }

    async void RegisteredFoldersButton_Click(object sender, RoutedEventArgs e)
    {
        _currentRoot = null;
        _currentFolder = null;
        await LoadCurrentFolderAsync();
    }

    async void OpenFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var entry = (sender as FrameworkElement)?.DataContext as FolderDestinationEntry
            ?? FolderListView.SelectedItem as FolderDestinationEntry;
        if (entry != null)
        {
            FolderListView.SelectedItem = entry;
            await NavigateToFolderAsync(entry);
        }
    }

    void RefreshVisibleFolders()
    {
        var query = SearchBox.Text;
        IEnumerable<FolderDestinationEntry> matches = _allFolders;
        if (!string.IsNullOrWhiteSpace(query))
        {
            var regexes = new List<Regex>();
            MigemoService.TryAddQueryTerms(query, regexes);
            matches = matches.Where(folder => MigemoService.IsMatch(folder.Name, query, regexes));
        }

        _visibleFolders.Clear();
        _visibleFolders.AddRange(matches);
        //OpenFolderButton.IsEnabled = FolderListView.SelectedItem is FolderDestinationEntry;
        UseCurrentFolderButton.IsEnabled = _currentFolder != null || FolderListView.SelectedItem is FolderDestinationEntry;
    }

    async Task NavigateToFolderAsync(FolderDestinationEntry entry)
    {
        var folder = entry.Folder ?? await ResolveFolderAsync(entry.Path);
        if (folder == null)
        {
            RemoveUnavailableRoot(entry);
            return;
        }
        _currentRoot = FindRegisteredRoot(folder.Path);
        if (_currentRoot == null) { return; }
        _currentFolder = folder;
        await LoadCurrentFolderAsync();
    }

    void RemoveUnavailableRoot(FolderDestinationEntry entry)
    {
        if (!_registeredRoots.Remove(entry)) { return; }
        _allFolders.Remove(entry);
        CurrentFolderText.Text = "MoveToFolder_FolderUnavailable".Translate();
        RefreshVisibleFolders();
    }

    void UpdateDestinationDisplay()
    {
        SelectedDestinationText.Text = _selectedFolder == null
            ? "MoveToFolder_NoDestinationSelected".Translate()
            : "MoveToFolder_SelectedDestination".Translate(_selectedFolder.Path);
        IsPrimaryButtonEnabled = _selectedFolder != null;
        IsSecondaryButtonEnabled = _selectedFolder != null;
    }

    void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshVisibleFolders();

    async void FolderListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FolderListView.SelectedItem is FolderDestinationEntry entry)
        {
            await SetSelectedFolderAsync(entry);
        }
    }

    async Task SetSelectedFolderAsync(FolderDestinationEntry entry)
    {
        var folder = entry.Folder ?? await ResolveFolderAsync(entry.Path);
        if (folder == null)
        {
            RemoveUnavailableRoot(entry);
        }
        else
        {
            _selectedFolder = folder;
            UpdateDestinationDisplay();
            //OpenFolderButton.IsEnabled = true;
            UseCurrentFolderButton.IsEnabled = true;
        }
    }

    async void SelectFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is FolderDestinationEntry entry)
        {
            FolderListView.SelectedItem = entry;
            await SetSelectedFolderAsync(entry);
        }
    }

    async void ParentFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (!CanNavigateToParent() || _currentFolder == null) { return; }
        var parentPath = Path.GetDirectoryName(_currentFolder.Path);
        if (string.IsNullOrEmpty(parentPath)) { return; }
        var parentFolder = await ResolveFolderAsync(parentPath);
        if (parentFolder != null)
        {
            _currentFolder = parentFolder;
            await LoadCurrentFolderAsync();
        }
    }

    async void UseCurrentFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentFolder != null)
        {
            _selectedFolder = _currentFolder;
            UpdateDestinationDisplay();
        }
        else if (FolderListView.SelectedItem is FolderDestinationEntry entry)
        {
            await SetSelectedFolderAsync(entry);
        }
    }

    async void BreadcrumbButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string path
            && await ResolveFolderAsync(path) is { } folder)
        {
            _currentFolder = folder;
            _currentRoot = FindRegisteredRoot(path);
            await LoadCurrentFolderAsync();
        }
    }

    void Dialog_ButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (_selectedFolder == null) { args.Cancel = true; }
    }

    void Backdrop_Tapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
        Hide();
    }

    void DialogSurface_Tapped(object sender, TappedRoutedEventArgs e) => e.Handled = true;

    void AddFolderInCurrentFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentFolder == null) { return; }

        CreateFolderNameTextBox.Text = string.Empty;
        CreateFolderErrorText.Visibility = Visibility.Collapsed;
        CreateFolderButton.IsEnabled = false;
    }

    void CreateFolderFlyout_Opened(object sender, object e)
    {
        CreateFolderNameTextBox.Focus(FocusState.Programmatic);
    }

    void CancelCreateFolderButton_Click(object sender, RoutedEventArgs e)
    {
        CreateFolderFlyout.Hide();
    }

    void CreateFolderNameTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        CreateFolderButton.IsEnabled = !string.IsNullOrWhiteSpace(CreateFolderNameTextBox.Text);
        CreateFolderErrorText.Visibility = Visibility.Collapsed;
    }

    void CreateFolderNameTextBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.OriginalKey != VirtualKey.Enter) { return; }
        e.Handled = true;
        if (CreateFolderButton.IsEnabled)
        {
            CreateFolderButton_Click(CreateFolderButton, new RoutedEventArgs());
        }
    }

    async void CreateFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var parentFolder = _currentFolder;
        if (parentFolder == null) { return; }

        var name = CreateFolderNameTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name)) { return; }

        AsyncTaskErrorHandler.Handle(async () =>
        {
            try
            {
                await parentFolder.GetFolderAsync(name);
                CreateFolderErrorText.Visibility = Visibility.Visible;
                return;
            }
            catch (FileNotFoundException)
            {
            }

            StorageFolder? newFolder = null;
            var writeAccessHelper = Ioc.Default.GetRequiredService<StorageWriteAccessHelper>();
            var isCreated = await writeAccessHelper.RunWithAccessRetryAsync(
                new[] { parentFolder.Path },
                async () => newFolder = await parentFolder.CreateFolderAsync(name, CreationCollisionOption.FailIfExists),
                async grants =>
                {
                    var writableFolder = await grants.GetFolderAsync(parentFolder.Path);
                    newFolder = await writableFolder.CreateFolderAsync(name, CreationCollisionOption.FailIfExists);
                });
            if (!isCreated) { return; }
            if (newFolder == null) { throw new InvalidOperationException("The folder was not created."); }

            _selectedFolder = newFolder;
            CreateFolderFlyout.Hide();
            SearchBox.Text = string.Empty;
            UpdateDestinationDisplay();
            await LoadCurrentFolderAsync();
        });
    }
}

public sealed class FolderDestinationEntry
{
    public FolderDestinationEntry(string name, string path, StorageFolder? folder = null)
    {
        Name = name;
        Path = path;
        Folder = folder;
    }

    public string Name { get; }
    public string Path { get; }
    public StorageFolder? Folder { get; }
}

public sealed class FolderDestinationBreadcrumb
{
    public FolderDestinationBreadcrumb(string name, string path)
    {
        Name = name;
        Path = path;
    }

    public string Name { get; }
    public string Path { get; }
}
