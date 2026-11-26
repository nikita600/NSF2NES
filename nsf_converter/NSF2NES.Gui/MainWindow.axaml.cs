using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using NSF2NES.Core;
using Png2Chr = NSF2NES.Png2Chr;

namespace NSF2NES.Gui;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<string> _files = [];
    private bool _isConverting;
    private PreviewImages? _previewImages;
    private PreviewImages? _ceilingImages;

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
        BrowsePreviewImageButton.Click += OnBrowsePreviewImageClick;
        RefreshPreviewButton.Click += OnRefreshPreviewClick;
        PreviewStageList.SelectionChanged += (_, _) => UpdatePreviewImageControl();
        PreviewStageList.SelectedIndex = 3;
        BrowseCeilingImageButton.Click += OnBrowseCeilingImageClick;
        RefreshCeilingButton.Click += OnRefreshCeilingClick;
        CeilingStageList.SelectionChanged += (_, _) => UpdateCeilingImageControl();
        CeilingStageList.SelectedIndex = 3;
        WireImageSettings(ImageModeBox, ImageDitherBox, ImageStrengthSlider, ImageStrengthText);
        WireImageSettings(PreviewModeBox, PreviewDitherBox, PreviewStrengthSlider, PreviewStrengthText);

        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    // Same control set on the Convert and Image preview tabs. Mode tags: 0 = color,
    // -1 = grayscale, 1-3 = tint hues. Leaving color switches "None" to ordered
    // dither, which a 4-level ramp needs for mid-tones.
    private static void WireImageSettings(ComboBox mode, ComboBox dither, Slider strength, TextBlock strengthText)
    {
        void Sync()
        {
            strength.IsEnabled = dither.SelectedIndex > 0;
            strengthText.Text = strength.Value.ToString("0.00");
        }

        mode.SelectionChanged += (_, _) =>
        {
            if (ModeTag(mode) != 0 && dither.SelectedIndex == 0)
            {
                dither.SelectedIndex = 2;
            }
        };
        dither.SelectionChanged += (_, _) => Sync();
        strength.PropertyChanged += (_, e) =>
        {
            if (e.Property == Slider.ValueProperty)
            {
                Sync();
            }
        };
        Sync();
    }

    private static int ModeTag(ComboBox mode) => int.Parse((mode.SelectedItem as ComboBoxItem)?.Tag as string ?? "0");

    private static ImageSettings ReadImageSettings(ComboBox mode, ComboBox dither, Slider strength) => new(
        Grayscale: ModeTag(mode) < 0,
        Dither: (dither.SelectedItem as ComboBoxItem)?.Tag as string ?? "none",
        DitherStrength: Math.Round(strength.Value, 2),
        TintHues: Math.Max(0, ModeTag(mode)));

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
        ImageSettings imageSettings = ReadImageSettings(ImageModeBox, ImageDitherBox, ImageStrengthSlider);

        _isConverting = true;
        ConvertButton.IsEnabled = false;
        LogBox.Text = "";
        StatusText.Text = "Converting…";

        int failed = await Task.Run(() => ConvertAll(inputs, outputFolder, imagePath, imageSettings));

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
    private int ConvertAll(string[] inputs, string? outputFolder, string? imagePath, ImageSettings imageSettings)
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

            if (!ConvertOne(inputPath, outputPath, repoRoot, imagePath, imageSettings))
            {
                failed++;
            }
        }

        return failed;
    }

    private bool ConvertOne(string inputPath, string outputPath, string repoRoot, string? imagePath, ImageSettings imageSettings)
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
                    Mapper31RomBuilder.Build(repoRoot, header, Path.GetFullPath(inputPath), outputPath, imagePath, imageSettings);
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

    private async void OnBrowsePreviewImageClick(object? sender, RoutedEventArgs e)
    {
        IReadOnlyList<IStorageFile> picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select image (128x128 PNG)",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("PNG images") { Patterns = ["*.png"] }],
        });

        string? path = picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
        if (path is not null)
        {
            PreviewImagePathBox.Text = path;
        }
    }

    private async void OnRefreshPreviewClick(object? sender, RoutedEventArgs e)
    {
        string? imagePath = string.IsNullOrWhiteSpace(PreviewImagePathBox.Text) ? null : PreviewImagePathBox.Text;
        if (imagePath is null)
        {
            ClearPreviewImages();
            PreviewStatusText.Text = "Select an image first.";
            return;
        }

        ImageSettings settings = ReadImageSettings(PreviewModeBox, PreviewDitherBox, PreviewStrengthSlider);
        RefreshPreviewButton.IsEnabled = false;
        PreviewStatusText.Text = "Rendering…";

        try
        {
            string[] spr = ((PreviewSpritesBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "16x8").Split('x');
            int maxSprites = int.Parse(spr[0]), spriteHeight = int.Parse(spr[1]);
            (PreviewImages images, Png2Chr.ConvertResult result) =
                await Task.Run(() => RenderPreview(imagePath, settings, maxSprites, spriteHeight));
            _previewImages = images;
            UpdatePreviewImageControl();
            UpdatePreviewPalette(result);
            PreviewStatusText.Text = "Pick a stage above to inspect it.";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException)
        {
            ClearPreviewImages();
            PreviewStatusText.Text = $"Failed: {ex.Message}";
        }
        finally
        {
            RefreshPreviewButton.IsEnabled = true;
        }
    }

    private void ClearPreviewImages()
    {
        _previewImages = null;
        PreviewImageControl.Source = null;
        PreviewPaletteRows.Children.Clear();
    }

    private void UpdatePreviewImageControl()
    {
        PreviewImageControl.Source = (_previewImages, PreviewStageList.SelectedIndex) switch
        {
            (null, _) => null,
            (var images, 0) => images.Value.Source,
            (var images, 1) => images.Value.Background,
            (var images, 2) => images.Value.Sprites,
            (var images, _) => images.Value.Final,
        };
    }

    private readonly record struct PreviewImages(WriteableBitmap Source, WriteableBitmap Background, WriteableBitmap Sprites, WriteableBitmap Final);

    // Same options ImageIncGenerator.Generate uses to build the actual
    // ROM image data, so the preview matches what upload_image (ppu.s) shows.
    // Renders every stage Converter.Run produces (see NSF2NES.Png2Chr.ConvertResult):
    // the fitted source, the background-only render, the sprite-only render, and
    // the final background+sprite composite.
    // maxSprites/spriteHeight override the ROM budget to try larger sprite layers.
    private static (PreviewImages Images, Png2Chr.ConvertResult Result) RenderPreview(
        string imagePath, ImageSettings settings, int maxSprites, int spriteHeight)
    {
        Png2Chr.Options options = ImageIncGenerator.BuildOptions(imagePath, settings);
        options.MaxSprites = maxSprites;
        options.SpriteHeight = spriteHeight;

        Png2Chr.ConvertResult result = Png2Chr.Converter.Run(options);
        var images = new PreviewImages(
            ToBitmap(result.Target),
            ToBitmap(result.BgImage),
            ToBitmap(result.SprImage),
            ToBitmap(result.FinalImage));
        return (images, result);
    }

    // Backdrop is index 0 of every row in BgPalRgb already (see Converter.PalRgb) -
    // background palettes give up their own $3Fx0 slot to it (setup_palette), so
    // showing it there matches what upload_image actually writes to $3F00-$3F1F.
    private void UpdatePreviewPalette(Png2Chr.ConvertResult result)
    {
        PreviewPaletteRows.Children.Clear();

        for (int p = 0; p < result.BgPalRgb.Length; p++)
        {
            Color?[] colors = [.. result.BgPalRgb[p].Select(rgb => (Color?)ToColor(rgb))];
            PreviewPaletteRows.Children.Add(BuildPaletteRow($"BG{p}", colors));
        }

        for (int p = 0; p < result.SprPalettes.Count; p++)
        {
            Color?[] colors = [null, .. result.SprPalettes[p].Select(ci => (Color?)ToColor(Png2Chr.NesPalette.UsableRgb[ci]))];
            PreviewPaletteRows.Children.Add(BuildPaletteRow($"SPR{p}", colors));
        }
    }

    private async void OnBrowseCeilingImageClick(object? sender, RoutedEventArgs e)
    {
        IReadOnlyList<IStorageFile> picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select image (PNG)",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("PNG images") { Patterns = ["*.png"] }],
        });

        string? path = picked.Count > 0 ? picked[0].TryGetLocalPath() : null;
        if (path is not null)
        {
            CeilingImagePathBox.Text = path;
        }
    }

    private async void OnRefreshCeilingClick(object? sender, RoutedEventArgs e)
    {
        string? imagePath = string.IsNullOrWhiteSpace(CeilingImagePathBox.Text) ? null : CeilingImagePathBox.Text;
        if (imagePath is null)
        {
            ClearCeilingImages();
            CeilingStatusText.Text = "Select an image first.";
            return;
        }

        int blockSize = BlockSize32Radio.IsChecked == true ? 32 : 16;

        RefreshCeilingButton.IsEnabled = false;
        CeilingStatusText.Text = "Rendering…";

        try
        {
            (PreviewImages images, Png2Chr.BlockCeilingResult result) = await Task.Run(() => RenderCeiling(imagePath, blockSize));
            _ceilingImages = images;
            UpdateCeilingImageControl();
            UpdateCeilingPalette(result);
            CeilingStatusText.Text = $"{result.UsedColors.Length} distinct NES colors used in total (real hardware shows at most ~25 at once).";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException)
        {
            ClearCeilingImages();
            CeilingStatusText.Text = $"Failed: {ex.Message}";
        }
        finally
        {
            RefreshCeilingButton.IsEnabled = true;
        }
    }

    private void ClearCeilingImages()
    {
        _ceilingImages = null;
        CeilingImageControl.Source = null;
        CeilingPaletteSwatches.Children.Clear();
    }

    private void UpdateCeilingImageControl()
    {
        CeilingImageControl.Source = (_ceilingImages, CeilingStageList.SelectedIndex) switch
        {
            (null, _) => null,
            (var images, 0) => images.Value.Source,
            (var images, 1) => images.Value.Background,
            (var images, 2) => images.Value.Sprites,
            (var images, _) => images.Value.Final,
        };
    }

    // Independent per-block quality ceiling (see NSF2NES.Png2Chr.Converter.RunBlockCeiling):
    // no shared palette/OAM budget, so every block gets its own full 4+3 color
    // treatment. Not encodable to a real ROM - purely a visual reference for
    // how much the background+sprite layering trick can buy per block.
    private static (PreviewImages Images, Png2Chr.BlockCeilingResult Result) RenderCeiling(string imagePath, int blockSize)
    {
        var options = new Png2Chr.BlockCeilingOptions { Input = imagePath, BlockSize = blockSize };
        Png2Chr.BlockCeilingResult result = Png2Chr.Converter.RunBlockCeiling(options);
        var images = new PreviewImages(
            ToBitmap(result.Target),
            ToBitmap(result.BgImage),
            ToBitmap(result.SprImage),
            ToBitmap(result.FinalImage));
        return (images, result);
    }

    // Flat, deduplicated - blocks are independent, so there is no grouping
    // into 4-color hardware palettes here (see BlockCeilingResult.UsedColors).
    private void UpdateCeilingPalette(Png2Chr.BlockCeilingResult result)
    {
        CeilingPaletteSwatches.Children.Clear();
        foreach (int ci in result.UsedColors)
        {
            CeilingPaletteSwatches.Children.Add(CreateSwatch(ToColor(Png2Chr.NesPalette.UsableRgb[ci])));
        }
    }

    private static Color ToColor(double[] rgb) => Color.FromRgb((byte)rgb[0], (byte)rgb[1], (byte)rgb[2]);

    private static StackPanel BuildPaletteRow(string label, IReadOnlyList<Color?> colors)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0, Margin = new Thickness(0, 0, 0, 2) };
        row.Children.Add(new TextBlock
        {
            Text = label, Width = 44, VerticalAlignment = VerticalAlignment.Center,
            FontFamily = new FontFamily("Consolas,Menlo,monospace"),
        });
        foreach (Color? c in colors)
        {
            row.Children.Add(CreateSwatch(c));
        }
        return row;
    }

    // null = transparent (sprite palette slot 0 - there is no color there on real hardware).
    private static Border CreateSwatch(Color? color)
    {
        var border = new Border
        {
            Width = 22, Height = 22, Margin = new Thickness(2),
            BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1),
            Background = color is { } c ? new SolidColorBrush(c) : Brushes.Transparent,
        };
        if (color is null)
        {
            border.Child = new TextBlock
            {
                Text = "T", FontSize = 10, Opacity = 0.6,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
        }
        return border;
    }

    private static WriteableBitmap ToBitmap(Png2Chr.Image image)
    {
        var bitmap = new WriteableBitmap(
            new PixelSize(image.Width, image.Height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Opaque);

        var buffer = new byte[image.Width * image.Height * 4];
        for (int i = 0, si = 0; si < image.Rgb.Length; i += 4, si += 3)
        {
            buffer[i] = image.Rgb[si + 2];
            buffer[i + 1] = image.Rgb[si + 1];
            buffer[i + 2] = image.Rgb[si];
            buffer[i + 3] = 255;
        }

        using ILockedFramebuffer fb = bitmap.Lock();
        int rowBytes = image.Width * 4;
        if (fb.RowBytes == rowBytes)
        {
            Marshal.Copy(buffer, 0, fb.Address, buffer.Length);
        }
        else
        {
            for (int y = 0; y < image.Height; y++)
            {
                Marshal.Copy(buffer, y * rowBytes, fb.Address + y * fb.RowBytes, rowBytes);
            }
        }

        return bitmap;
    }

    private void Log(string line) =>
        Dispatcher.UIThread.Post(() => LogBox.Text += line + "\n");
}
