using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using NSF2NES.Core;

namespace NSF2NES.Gui;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<string> _files = [];
    private bool _isConverting;

    public MainWindow()
    {
        InitializeComponent();

        FilesList.ItemsSource = _files;

        AddFilesButton.Click += OnAddFilesClick;
        RemoveFilesButton.Click += OnRemoveFilesClick;
        ClearFilesButton.Click += (_, _) => _files.Clear();
        BrowseOutputButton.Click += OnBrowseOutputClick;
        BrowseImageButton.Click += OnBrowseImageClick;
        ConvertButton.Click += OnConvertClick;

        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private async void OnAddFilesClick(object? sender, RoutedEventArgs e)
    {
        IReadOnlyList<IStorageFile> picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select NSF files",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("NSF files") { Patterns = ["*.nsf"] }],
        });

        AddFiles(picked.Select(f => f.TryGetLocalPath()).OfType<string>());
    }

    private void OnRemoveFilesClick(object? sender, RoutedEventArgs e)
    {
        foreach (string path in FilesList.SelectedItems!.Cast<string>().ToList())
        {
            _files.Remove(path);
        }
    }

    private async void OnBrowseOutputClick(object? sender, RoutedEventArgs e)
    {
        IReadOnlyList<IStorageFolder> picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select output folder",
        });

        string? path = picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
        if (path is not null)
        {
            OutputFolderBox.Text = path;
        }
    }

    private async void OnBrowseImageClick(object? sender, RoutedEventArgs e)
    {
        IReadOnlyList<IStorageFile> picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select menu image (128x128 PNG)",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("PNG images") { Patterns = ["*.png"] }],
        });

        string? path = picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
        if (path is not null)
        {
            ImagePathBox.Text = path;
        }
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        IStorageItem[]? files = e.DataTransfer.TryGetFiles();
        if (files is null)
        {
            return;
        }

        IEnumerable<string> paths = files
            .Select(f => f.TryGetLocalPath())
            .OfType<string>()
            .Where(p => Path.GetExtension(p).Equals(".nsf", StringComparison.OrdinalIgnoreCase));

        AddFiles(paths);
    }

    private void AddFiles(IEnumerable<string> paths)
    {
        foreach (string path in paths)
        {
            if (!_files.Contains(path))
            {
                _files.Add(path);
            }
        }
    }

    private async void OnConvertClick(object? sender, RoutedEventArgs e)
    {
        if (_isConverting || _files.Count == 0)
        {
            return;
        }

        string[] inputs = [.. _files];
        string? outputFolder = string.IsNullOrWhiteSpace(OutputFolderBox.Text) ? null : OutputFolderBox.Text;
        string? imagePath = string.IsNullOrWhiteSpace(ImagePathBox.Text) ? null : ImagePathBox.Text;

        _isConverting = true;
        ConvertButton.IsEnabled = false;
        LogBox.Text = "";
        StatusText.Text = "Converting…";

        int failed = await Task.Run(() => ConvertAll(inputs, outputFolder, imagePath));

        StatusText.Text = failed == 0
            ? $"Done: {inputs.Length}/{inputs.Length} converted."
            : $"Done: {inputs.Length - failed}/{inputs.Length} converted, {failed} failed.";
        ConvertButton.IsEnabled = true;
        _isConverting = false;
    }

    // Runs on a background thread: RepoLayout/Mapper31RomBuilder shell out to
    // ca65/ld65 and block on process exit (see NSF2NES.Core/ProcessRunner.cs).
    // Conversions must stay sequential - Mapper31RomBuilder.Build overwrites
    // shared files under nes_player/ (song.inc, mapper31.cfg, ...) per call.
    private int ConvertAll(string[] inputs, string? outputFolder, string? imagePath)
    {
        string repoRoot;
        try
        {
            repoRoot = RepoLayout.FindRoot(AppContext.BaseDirectory);
        }
        catch (DirectoryNotFoundException ex)
        {
            Log(ex.Message);
            return inputs.Length;
        }

        if (outputFolder is not null)
        {
            Directory.CreateDirectory(outputFolder);
        }

        int failed = 0;
        foreach (string inputPath in inputs)
        {
            string outputPath = outputFolder is not null
                ? Path.Combine(outputFolder, Path.GetFileNameWithoutExtension(inputPath) + ".nes")
                : Path.ChangeExtension(inputPath, ".nes");

            if (!ConvertOne(inputPath, outputPath, repoRoot, imagePath))
            {
                failed++;
            }
        }

        return failed;
    }

    private bool ConvertOne(string inputPath, string outputPath, string repoRoot, string? imagePath)
    {
        byte[] data;
        try
        {
            data = File.ReadAllBytes(inputPath);
        }
        catch (IOException ex)
        {
            Log($"Failed to read '{inputPath}': {ex.Message}");
            return false;
        }

        NsfHeader header;
        try
        {
            header = NsfHeader.Parse(data);
        }
        catch (InvalidDataException ex)
        {
            Log($"Failed to parse '{inputPath}': {ex.Message}");
            return false;
        }

        TargetMapper mapper;
        try
        {
            mapper = MapperSelector.Select(header.ExpansionChips);
        }
        catch (NotSupportedException ex)
        {
            Log(ex.Message);
            return false;
        }

        Log($"Song:      {header.SongName}");
        Log($"Artist:    {header.Artist}");
        Log($"Copyright: {header.Copyright}");
        Log($"Songs:     {header.TotalSongs} (starting at {header.StartingSong})");
        Log($"Chips:     {header.ExpansionChips}");
        Log($"Mapper:    {(int)mapper} ({mapper})");

        try
        {
            switch (mapper)
            {
                case TargetMapper.Mapper31Nsf:
                    Mapper31RomBuilder.Build(repoRoot, header, Path.GetFullPath(inputPath), outputPath, imagePath);
                    break;
                case TargetMapper.Mapper69Sunsoft5B:
                    if (imagePath is not null)
                    {
                        Log("--image is not supported on the Mapper 69 (Sunsoft 5B) target yet; ignoring.");
                    }
                    Mapper69RomBuilder.Build(repoRoot, header, Path.GetFullPath(inputPath), outputPath);
                    break;
                default:
                    Log($"ROM generation for mapper {(int)mapper} ({mapper}) is not implemented yet.");
                    return false;
            }
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException)
        {
            Log($"Build failed: {ex.Message}");
            return false;
        }

        Log($"Wrote {outputPath}");
        Log("");
        return true;
    }

    private void Log(string line) =>
        Dispatcher.UIThread.Post(() => LogBox.Text += line + "\n");
}
