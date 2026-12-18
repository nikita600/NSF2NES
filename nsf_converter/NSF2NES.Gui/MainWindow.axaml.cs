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
    private readonly string? _repoRoot;
    private readonly PlayerScreen? _playerScreen;
    private readonly DispatcherTimer _imageDebounce = new() { Interval = TimeSpan.FromMilliseconds(250) };

    private NsfHeader? _header;
    private TargetMapper? _mapper;
    private Png2Chr.ConvertResult? _imageResult;
    private StageImages? _stages;
    private int _imageVersion;
    private string? _autoOutputPath;
    private bool _isConverting;
    private byte[]? _previewFont; // from the font atlas box; null = built-in
    private readonly List<TextBox> _trackTitleBoxes = [];
    private int? _previewTrack; // track whose title box last had focus; null = starting track

    public MainWindow()
    {
        InitializeComponent();
        Title = $"NSF2NES {NSF2NES.Cli.AppVersion.Current}";

        try
        {
            _repoRoot = RepoLayout.FindRoot(AppContext.BaseDirectory);
            _playerScreen = PlayerScreen.Load(_repoRoot);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            Log(ex.Message);
        }

        BrowseNsfButton.Click += OnBrowseNsfClick;
        BrowseNesButton.Click += OnBrowseNesClick;
        BrowseImageButton.Click += OnBrowseImageClick;
        ClearImageButton.Click += (_, _) => ImagePathBox.Text = "";
        BrowseFontButton.Click += OnBrowseFontClick;
        ClearFontButton.Click += (_, _) => FontPathBox.Text = "";
        FontPathBox.TextChanged += (_, _) => OnFontPathChanged();
        ConvertButton.Click += OnConvertClick;

        NsfPathBox.TextChanged += (_, _) => OnNsfPathChanged();
        TitleBox.TextChanged += (_, _) => UpdatePlayerScreen();
        ArtistBox.TextChanged += (_, _) => UpdatePlayerScreen();
        CopyrightBox.TextChanged += (_, _) => UpdatePlayerScreen();
        ImagePathBox.TextChanged += (_, _) => ScheduleImageRender();
        DefaultCoverBox.SelectionChanged += (_, _) => ScheduleImageRender();
        ImageModeBox.SelectionChanged += (_, _) => ScheduleImageRender();
        ImageDitherBox.SelectionChanged += (_, _) => ScheduleImageRender();
        ImageStrengthSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == Slider.ValueProperty)
            {
                ScheduleImageRender();
            }
        };
        WireImageSettings();

        StageList.SelectionChanged += (_, _) => UpdateStageImage();
        StageList.SelectedIndex = 3;

        _imageDebounce.Tick += async (_, _) =>
        {
            _imageDebounce.Stop();
            await RenderImageAsync();
        };

        AddHandler(DragDrop.DropEvent, OnDrop);

        OnNsfPathChanged();
        ScheduleImageRender();
    }

    // Mode tags: 0 = color, -1 = grayscale, 1-3 = tint hues. Leaving color
    // switches "None" to ordered dither, which a 4-level ramp needs for mid-tones.
    private void WireImageSettings()
    {
        void Sync()
        {
            ImageStrengthSlider.IsEnabled = ImageDitherBox.SelectedIndex > 0;
            ImageStrengthText.Text = ImageStrengthSlider.Value.ToString("0.00");
        }

        ImageModeBox.SelectionChanged += (_, _) =>
        {
            if (ModeTag() != 0 && ImageDitherBox.SelectedIndex == 0)
            {
                ImageDitherBox.SelectedIndex = 2;
            }
        };
        ImageDitherBox.SelectionChanged += (_, _) => Sync();
        ImageStrengthSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == Slider.ValueProperty)
            {
                Sync();
            }
        };
        Sync();
    }

    private int ModeTag() => int.Parse((ImageModeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "0");

    private ImageSettings ReadImageSettings() => new(
        Grayscale: ModeTag() < 0,
        Dither: (ImageDitherBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "none",
        DitherStrength: Math.Round(ImageStrengthSlider.Value, 2),
        TintHues: Math.Max(0, ModeTag()));

    // Item order matches the DefaultCover enum.
    private DefaultCover ReadDefaultCover() => (DefaultCover)Math.Max(0, DefaultCoverBox.SelectedIndex);

    // The NSF header's song info with the user's edits from the text boxes.
    private NsfHeader? EditedHeader() => _header is null ? null : _header with
    {
        SongName = TitleBox.Text ?? "",
        Artist = ArtistBox.Text ?? "",
        Copyright = CopyrightBox.Text ?? "",
        TrackTitles = ReadTrackTitles(),
    };

    private string[] ReadTrackTitles() => [.. _trackTitleBoxes.Select(box => box.Text ?? "")];

    private static string? NonEmpty(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    // ---------------------------------------------------------------- pickers

    private async void OnBrowseNsfClick(object? sender, RoutedEventArgs e)
    {
        IReadOnlyList<IStorageFile> picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select NSF file",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("NSF files") { Patterns = ["*.nsf"] }],
        });

        if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path)
        {
            NsfPathBox.Text = path;
        }
    }

    private async void OnBrowseNesClick(object? sender, RoutedEventArgs e)
    {
        string? current = NonEmpty(NesPathBox.Text);
        string? folder = current is not null ? Path.GetDirectoryName(current) : null;

        IStorageFile? picked = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save NES ROM as",
            DefaultExtension = "nes",
            SuggestedFileName = current is not null ? Path.GetFileName(current) : null,
            SuggestedStartLocation = folder is not null && Directory.Exists(folder)
                ? await StorageProvider.TryGetFolderFromPathAsync(folder)
                : null,
            FileTypeChoices = [new FilePickerFileType("NES ROM") { Patterns = ["*.nes"] }],
        });

        if (picked?.TryGetLocalPath() is { } path)
        {
            NesPathBox.Text = path;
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

        if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path)
        {
            ImagePathBox.Text = path;
        }
    }

    private async void OnBrowseFontClick(object? sender, RoutedEventArgs e)
    {
        IReadOnlyList<IStorageFile> picked = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select font atlas (PNG)",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("PNG images") { Patterns = ["*.png"] }],
        });

        if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path)
        {
            FontPathBox.Text = path;
        }
    }

    private void OnFontPathChanged()
    {
        _previewFont = null;
        StatusText.Text = "";
        if (NonEmpty(FontPathBox.Text) is { } path && File.Exists(path))
        {
            TryLoadFont(path, out _previewFont);
        }

        UpdatePlayerScreen();
    }

    private bool TryLoadFont(string path, out byte[]? font)
    {
        try
        {
            font = FontAtlas.Load(path);
            return true;
        }
        catch (InvalidDataException ex)
        {
            font = null;
            StatusText.Text = "Bad font atlas, see log.";
            Log(ex.Message);
            return false;
        }
    }

    // .nsf sets the input, .png sets the image; first of each wins.
    private void OnDrop(object? sender, DragEventArgs e)
    {
        string[] paths = [.. (e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>()];

        string? nsf = paths.FirstOrDefault(p => Path.GetExtension(p).Equals(".nsf", StringComparison.OrdinalIgnoreCase));
        string? png = paths.FirstOrDefault(p => Path.GetExtension(p).Equals(".png", StringComparison.OrdinalIgnoreCase));

        if (nsf is not null)
        {
            NsfPathBox.Text = nsf;
        }
        if (png is not null)
        {
            ImagePathBox.Text = png;
        }
    }

    // ---------------------------------------------------------------- NSF

    private void OnNsfPathChanged()
    {
        string? nsfPath = NonEmpty(NsfPathBox.Text);

        // Follow the NSF with a sibling .nes unless the user picked their own output.
        string? output = NonEmpty(NesPathBox.Text);
        if (output is null || output == _autoOutputPath)
        {
            _autoOutputPath = nsfPath is not null ? Path.ChangeExtension(nsfPath, ".nes") : null;
            NesPathBox.Text = _autoOutputPath ?? "";
        }

        _header = null;
        _mapper = null;

        if (nsfPath is null)
        {
            NsfInfoText.Text = "";
        }
        else if (!File.Exists(nsfPath))
        {
            NsfInfoText.Text = "File not found.";
        }
        else
        {
            try
            {
                _header = NsfHeader.Parse(File.ReadAllBytes(nsfPath));
                string mapperText;
                try
                {
                    _mapper = MapperSelector.Select(_header.ExpansionChips);
                    mapperText = $"{(int)_mapper} ({_mapper})";
                }
                catch (NotSupportedException ex)
                {
                    mapperText = ex.Message;
                }

                NsfInfoText.Text =
                    $"Songs:     {_header.TotalSongs} (starting at {_header.StartingSong})\n" +
                    $"Chips:     {_header.ExpansionChips}\n" +
                    $"Mapper:    {mapperText}";
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                NsfInfoText.Text = $"Can't read NSF: {ex.Message}";
            }
        }

        // Reset the song info boxes to the new NSF's header; edits don't carry over.
        TitleBox.Text = _header?.SongName ?? "";
        ArtistBox.Text = _header?.Artist ?? "";
        CopyrightBox.Text = _header?.Copyright ?? "";
        TitleBox.IsEnabled = ArtistBox.IsEnabled = CopyrightBox.IsEnabled = _header is not null;
        RebuildTrackTitles();

        UpdatePlayerScreen();
    }

    // One numbered box per track, empty for a new NSF. Focusing a box previews that track.
    private void RebuildTrackTitles()
    {
        TrackTitlesPanel.Children.Clear();
        _trackTitleBoxes.Clear();
        _previewTrack = null;

        int total = _header?.TotalSongs ?? 0;
        string format = total >= 100 ? "000" : "00";
        for (int track = 1; track <= total; track++)
        {
            int current = track;
            var box = new TextBox { MaxLength = SongText.MaxLength };
            box.TextChanged += (_, _) => UpdatePlayerScreen();
            box.GotFocus += (_, _) =>
            {
                _previewTrack = current;
                UpdatePlayerScreen();
            };
            _trackTitleBoxes.Add(box);

            var row = new DockPanel();
            var label = new TextBlock
            {
                Text = track.ToString(format), Width = 32, VerticalAlignment = VerticalAlignment.Center,
                FontFamily = new FontFamily("Consolas,Menlo,monospace"),
            };
            DockPanel.SetDock(label, Dock.Left);
            row.Children.Add(label);
            row.Children.Add(box);
            TrackTitlesPanel.Children.Add(row);
        }
    }

    // ---------------------------------------------------------------- image

    private void ScheduleImageRender()
    {
        _imageDebounce.Stop();
        _imageDebounce.Start();
    }

    private async Task RenderImageAsync()
    {
        int version = ++_imageVersion;
        string? imagePath = NonEmpty(ImagePathBox.Text);
        ImageSettings settings = ReadImageSettings();
        string? doneMessage = null;

        // No image: preview the default cover the ROM builder falls back to.
        if (imagePath is null)
        {
            if (_repoRoot is null)
            {
                ShowImageResult(null, "No image selected.");
                return;
            }
            imagePath = ImageIncGenerator.DefaultCoverPath(_repoRoot, ReadDefaultCover());
            settings = ImageSettings.Color;
            doneMessage = "No image selected, using the default cover.";
        }
        if (!File.Exists(imagePath))
        {
            ShowImageResult(null, "Image file not found.");
            return;
        }

        ImageStatusText.Text = "Rendering…";

        try
        {
            Png2Chr.ConvertResult result = await Task.Run(() =>
                Png2Chr.Converter.Run(ImageIncGenerator.BuildOptions(imagePath, settings)));
            if (version == _imageVersion)
            {
                ShowImageResult(result, doneMessage);
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException)
        {
            if (version == _imageVersion)
            {
                ShowImageResult(null, $"Failed: {ex.Message}");
            }
        }
    }

    private void ShowImageResult(Png2Chr.ConvertResult? result, string? message)
    {
        _imageResult = result;
        _stages = result is null ? null : new StageImages(
            ToBitmap(result.Target), ToBitmap(result.BgImage), ToBitmap(result.SprImage), ToBitmap(result.FinalImage));
        ImageStatusText.Text = message ?? "";
        UpdateStageImage();
        UpdatePalette();
        UpdatePlayerScreen();
    }

    private void UpdateStageImage()
    {
        StageImage.Source = (_stages, StageList.SelectedIndex) switch
        {
            (null, _) => null,
            (var s, 0) => s.Value.Source,
            (var s, 1) => s.Value.Background,
            (var s, 2) => s.Value.Sprites,
            (var s, _) => s.Value.Final,
        };
    }

    private readonly record struct StageImages(Bitmap Source, Bitmap Background, Bitmap Sprites, Bitmap Final);

    // Backdrop is index 0 of every row in BgPalRgb already (see Converter.PalRgb) -
    // background palettes give up their own $3Fx0 slot to it (setup_palette), so
    // showing it there matches what upload_image actually writes to $3F00-$3F1F.
    private void UpdatePalette()
    {
        PaletteRows.Children.Clear();
        if (_imageResult is not { } result)
        {
            return;
        }

        for (int p = 0; p < result.BgPalRgb.Length; p++)
        {
            Color?[] colors = [.. result.BgPalRgb[p].Select(rgb => (Color?)ToColor(rgb))];
            PaletteRows.Children.Add(BuildPaletteRow($"BG{p}", colors));
        }

        for (int p = 0; p < result.SprPalettes.Count; p++)
        {
            Color?[] colors = [null, .. result.SprPalettes[p].Select(ci => (Color?)ToColor(Png2Chr.NesPalette.UsableRgb[ci]))];
            PaletteRows.Children.Add(BuildPaletteRow($"SPR{p}", colors));
        }
    }

    // ---------------------------------------------------------------- player preview

    private void UpdatePlayerScreen()
    {
        if (_playerScreen is null)
        {
            return;
        }

        // Mapper 69 builds ignore --image (see ConvertOne).
        bool imageSupported = _mapper is not TargetMapper.Mapper69Sunsoft5B;
        Png2Chr.Image? image = imageSupported ? _imageResult?.FinalImage : null;

        ScreenLabel.Text = imageSupported || _imageResult is null
            ? "Player screen"
            : "Player screen (image not supported on mapper 69)";

        ScreenImage.Source = ToBitmap(_playerScreen.Render(EditedHeader(), image, _previewTrack, _previewFont));
    }

    // ---------------------------------------------------------------- convert

    private async void OnConvertClick(object? sender, RoutedEventArgs e)
    {
        if (_isConverting)
        {
            return;
        }

        string? inputPath = NonEmpty(NsfPathBox.Text);
        string? outputPath = NonEmpty(NesPathBox.Text);
        if (inputPath is null || !File.Exists(inputPath))
        {
            StatusText.Text = "Select an existing NSF first.";
            return;
        }
        if (outputPath is null)
        {
            StatusText.Text = "Select an output path.";
            return;
        }
        if (_repoRoot is null)
        {
            StatusText.Text = "Repository root not found, see log.";
            return;
        }

        if (!PlayerRamOptions.TryParseAddress(RamBaseBox.Text, 0x07FF, out int? ramBase))
        {
            StatusText.Text = "Player RAM: hex address up to $07FF, or empty for auto.";
            return;
        }
        if (!PlayerRamOptions.TryParseAddress(ZpBaseBox.Text, 0xFF, out int? zpBase))
        {
            StatusText.Text = "Zero page: hex address up to $FF, or empty for auto.";
            return;
        }

        // Re-read on every build, so edits to the atlas are picked up.
        byte[]? font = null;
        if (NonEmpty(FontPathBox.Text) is { } fontPath)
        {
            if (!TryLoadFont(fontPath, out font))
            {
                return;
            }
            _previewFont = font;
            UpdatePlayerScreen();
        }

        string? imagePath = NonEmpty(ImagePathBox.Text);
        ImageSettings imageSettings = ReadImageSettings();
        SongInfo songInfo = new(
            TitleBox.Text ?? "", ArtistBox.Text ?? "", CopyrightBox.Text ?? "", ReadTrackTitles(), ReadDefaultCover(),
            new PlayerRamOptions((ushort?)ramBase, (byte?)zpBase), font);
        string repoRoot = _repoRoot;

        _isConverting = true;
        ConvertButton.IsEnabled = false;
        LogBox.Text = "";
        StatusText.Text = "Converting…";

        // Background thread: the builders shell out to ca65/ld65 and block on exit.
        bool ok = await Task.Run(() => ConvertOne(inputPath, outputPath, repoRoot, imagePath, imageSettings, songInfo));

        StatusText.Text = ok ? $"Done: {outputPath}" : "Failed, see log.";
        ConvertButton.IsEnabled = true;
        _isConverting = false;
    }

    private readonly record struct SongInfo(
        string Title, string Artist, string Copyright, string[] TrackTitles, DefaultCover Cover, PlayerRamOptions Ram,
        byte[]? Font);

    private bool ConvertOne(
        string inputPath, string outputPath, string repoRoot, string? imagePath, ImageSettings imageSettings, SongInfo songInfo)
    {
        NsfHeader header;
        TargetMapper mapper;
        try
        {
            header = NsfHeader.Parse(File.ReadAllBytes(inputPath)) with
            {
                SongName = songInfo.Title,
                Artist = songInfo.Artist,
                Copyright = songInfo.Copyright,
                TrackTitles = songInfo.TrackTitles,
            };
            mapper = MapperSelector.Select(header.ExpansionChips);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
        {
            Log(ex.Message);
            return false;
        }

        Log($"Mapper: {(int)mapper} ({mapper})");

        try
        {
            switch (mapper)
            {
                case TargetMapper.Mapper31Nsf:
                    var (capture, ram) = Mapper31RomBuilder.Build(
                        repoRoot, header, Path.GetFullPath(inputPath), outputPath, imagePath, imageSettings, songInfo.Cover,
                        songInfo.Ram, songInfo.Font);
                    Log(ram.Summary);
                    Log(capture.Summary);
                    break;
                case TargetMapper.Mapper69Sunsoft5B:
                    if (imagePath is not null)
                    {
                        Log("Image is not supported on the Mapper 69 (Sunsoft 5B) target yet; ignoring.");
                    }
                    Log(Mapper69RomBuilder.Build(
                        repoRoot, header, Path.GetFullPath(inputPath), outputPath, songInfo.Ram, songInfo.Font).Summary);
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
        return true;
    }

    // ---------------------------------------------------------------- helpers

    private static Color ToColor(double[] rgb) => Color.FromRgb((byte)rgb[0], (byte)rgb[1], (byte)rgb[2]);

    private static StackPanel BuildPaletteRow(string label, IReadOnlyList<Color?> colors)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0 };
        row.Children.Add(new TextBlock
        {
            Text = label, Width = 40, VerticalAlignment = VerticalAlignment.Center,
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
            Width = 20, Height = 20, Margin = new Thickness(1),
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
