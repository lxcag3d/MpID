using Microsoft.UI.Xaml;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using NAudio.Wave;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using TagLib;
using File = System.IO.File;
using Path = System.IO.Path;
using Rectangle = Microsoft.UI.Xaml.Shapes.Rectangle;
using Polygon = Microsoft.UI.Xaml.Shapes.Polygon;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace MpID;

public sealed partial class MainWindow : Window
{
    private readonly ObservableCollection<AudioEntry> _files = new();
    private readonly ObservableCollection<string> _projects = new();
    private readonly string _dataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MpID");
    private readonly string _settingsFile;
    private AppSettings _settings = new();
    private byte[]? _coverBytes;
    private AudioFileReader? _audioReader;
    private WaveOutEvent? _waveOut;
    private DispatcherQueueTimer? _playbackTimer;
    private string? _currentProjectPath;
    private bool _changingLanguage;
    private bool _changingTheme;
    private bool _uiReady;
    private bool _isSelecting;
    private double _selectionStart;
    private double _selectionEnd = 1;
    private double _playheadPosition;
    private double _zoom = 1.0;
    private double _viewStart;
    private string? _waveformPath;
    private readonly List<(float Min, float Max)> _waveformPeaks = new();

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern short GetKeyState(int virtualKey);

    public MainWindow()
    {
        // XAML controls inside NavigationView.Content are not guaranteed to be
        // connected to the visual tree until the window has loaded. Defer all
        // visual-tree lookups and control initialization until then.
        _changingLanguage = true;
        _changingTheme = true;
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        _settingsFile = Path.Combine(_dataDirectory, "settings.json");
        Directory.CreateDirectory(_dataDirectory);
        _playbackTimer = DispatcherQueue.CreateTimer();
        _playbackTimer.Interval = TimeSpan.FromMilliseconds(250);
        _playbackTimer.Tick += (_, _) => UpdatePlaybackPosition();
        RootLayout.Loaded += RootLayout_Loaded;
    }

    private void RootLayout_Loaded(object sender, RoutedEventArgs e)
    {
        RootLayout.Loaded -= RootLayout_Loaded;

        SettingsView.Loaded += SettingsView_Loaded;
        try
        {
            AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
            var titleBar = AppWindow.TitleBar;
            titleBar.BackgroundColor = Windows.UI.Color.FromArgb(255, 27, 30, 37);
            titleBar.ForegroundColor = Windows.UI.Color.FromArgb(255, 245, 245, 246);
            titleBar.ButtonBackgroundColor = Windows.UI.Color.FromArgb(0, 27, 30, 37);
            titleBar.ButtonForegroundColor = Windows.UI.Color.FromArgb(255, 235, 235, 238);
            titleBar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(255, 54, 60, 70);
            titleBar.ButtonHoverForegroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255);
            titleBar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(255, 112, 57, 48);
            titleBar.ButtonPressedForegroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255);
            titleBar.InactiveBackgroundColor = Windows.UI.Color.FromArgb(255, 23, 26, 32);
            titleBar.InactiveForegroundColor = Windows.UI.Color.FromArgb(255, 157, 163, 173);
        }
        catch { }
        RootLayout.KeyDown += RootLayout_KeyDown;

        TrimStartSlider.Minimum = 0;
        TrimStartSlider.Maximum = 1000;
        TrimStartSlider.Value = 0;
        TrimEndSlider.Minimum = 0;
        TrimEndSlider.Maximum = 1000;
        TrimEndSlider.Value = 1000;

        LoadSettings();
        GetListView("LibraryList").ItemsSource = _files;
        GetListView("RecentList").ItemsSource = _files;
        GetListView("EditorTrackCombo").ItemsSource = _files;
        GetListView("ConvertList").ItemsSource = _files;
        GetListView("ProjectList").ItemsSource = _projects;
        _uiReady = true;
        _changingLanguage = false;
        _changingTheme = false;
        ApplyLanguage();
        ApplyTheme();
        RefreshOverview();
        UpdateFfmpegStatus();
        RootNav.SelectedItem = RootNav.MenuItems[0];
        try { AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico")); } catch { }
    }

    private void RootNav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        var tag = args.SelectedItemContainer?.Tag?.ToString() ?? "home";
        HomeView.Visibility = tag == "home" ? Visibility.Visible : Visibility.Collapsed;
        LibraryView.Visibility = tag == "library" ? Visibility.Visible : Visibility.Collapsed;
        EditorView.Visibility = tag == "editor" ? Visibility.Visible : Visibility.Collapsed;
        ConvertView.Visibility = tag == "convert" ? Visibility.Visible : Visibility.Collapsed;
        ProjectsView.Visibility = tag == "projects" ? Visibility.Visible : Visibility.Collapsed;
        SettingsView.Visibility = tag == "settings" ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Navigate(string tag)
    {
        foreach (var item in RootNav.MenuItems.OfType<NavigationViewItem>().Concat(RootNav.FooterMenuItems.OfType<NavigationViewItem>()))
            if (item.Tag?.ToString() == tag) { RootNav.SelectedItem = item; return; }
    }

    private async void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        foreach (var ext in new[] { ".mp3", ".wav", ".flac", ".m4a", ".aac", ".wma", ".ogg", ".opus", ".aiff", ".ape" }) picker.FileTypeFilter.Add(ext);
        var selected = await picker.PickMultipleFilesAsync();
        foreach (var file in selected) AddFile(file.Path);
        RefreshOverview();
    }

    private void AddFile(string path)
    {
        if (_files.Any(x => x.Path.Equals(path, StringComparison.OrdinalIgnoreCase))) return;
        var entry = new AudioEntry(path);
        try
        {
            using var audio = TagLib.File.Create(path);
            entry.Title = audio.Tag.Title ?? "";
            entry.Artist = audio.Tag.Performers.FirstOrDefault() ?? "";
            entry.Album = audio.Tag.Album ?? "";
            entry.AlbumArtist = audio.Tag.AlbumArtists.FirstOrDefault() ?? "";
            entry.Genre = audio.Tag.Genres.FirstOrDefault() ?? "";
            entry.Year = audio.Tag.Year;
            entry.Track = audio.Tag.Track;
            entry.Disc = audio.Tag.Disc;
            entry.Duration = audio.Properties.Duration;
            if (audio.Tag.Pictures.Length > 0) entry.Cover = audio.Tag.Pictures[0].Data.Data;
        }
        catch { }
        if (string.IsNullOrWhiteSpace(entry.Title))
        {
            var parsed = ParseName(Path.GetFileNameWithoutExtension(path));
            entry.Title = parsed.Title;
            if (string.IsNullOrWhiteSpace(entry.Artist)) entry.Artist = parsed.Artist;
        }
        _files.Add(entry);
        RefreshOverview();
        if (entry.Cover is not null && _files.Count == 1) { _coverBytes = entry.Cover; _ = ShowCoverAsync(_coverBytes); }
    }

    private static (string Artist, string Title) ParseName(string name)
    {
        name = System.Text.RegularExpressions.Regex.Replace(name, @"^\s*\d{1,3}\s*(?:[-._)]\s*)", "");
        var separator = name.IndexOf(" - ", StringComparison.Ordinal);
        return separator >= 0 ? (name[..separator].Trim(), name[(separator + 3)..].Trim()) : ("", name.Trim());
    }

    private void RefreshOverview()
    {
        GetTextBlock("TrackCountText").Text = $"{_files.Count} {(_settings.Language == "de" ? "Titel" : "tracks")}";
        GetTextBlock("ProjectCountText").Text = $"{_projects.Count} {(_settings.Language == "de" ? "Projekte" : "projects")}";
        FileCountPlaceholder();
    }
    private void FileCountPlaceholder() { }

    private void LibraryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (GetListView("LibraryList").SelectedItems.Count == 1)
        {
            GetListView("EditorTrackCombo").SelectedItem = GetListView("LibraryList").SelectedItem;
            Navigate("editor");
        }
    }

    private void RecentList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (GetListView("RecentList").SelectedItem is AudioEntry entry) { GetListView("EditorTrackCombo").SelectedItem = entry; Navigate("editor"); }
    }

    private void EditorTrackCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (GetListView("EditorTrackCombo").SelectedItem is not AudioEntry item) return;
        _zoom = 1.0; _viewStart = 0; _playheadPosition = 0; _selectionStart = 0; _selectionEnd = 0; _waveformPath = null; _waveformPeaks.Clear();
        ZoomLevelText.Text = "100%";
        TimelineTimeText.Text = $"00:00.000 – {item.Duration:mm\\:ss\\.fff}";
        TitleBox.Text = item.Title;
        ArtistBox.Text = item.Artist;
        AlbumBox.Text = item.Album;
        AlbumArtistBox.Text = item.AlbumArtist;
        GenreBox.Text = item.Genre;
        YearBox.Value = item.Year;
        TrackNumberBox.Value = item.Track;
        DiscNumberBox.Value = item.Disc;
        _coverBytes = item.Cover;
        if (_coverBytes is not null) _ = ShowCoverAsync(_coverBytes); else CoverPreview.Source = null;
        GetTextBlock("EditorStatusText").Text = item.Name;
        TrimStartSlider.Value = 0;
        TrimEndSlider.Value = 1000;
        UpdateTrimLabels();
        DrawWaveform(item.Path);
    }

    private async Task ShowCoverAsync(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
            CoverPreview.Source = bitmap;
        }
        catch { GetTextBlock("EditorStatusText").Text = "Cover image could not be decoded."; }
    }

    private async void ChooseCover_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        foreach (var ext in new[] { ".jpg", ".jpeg", ".png", ".webp" }) picker.FileTypeFilter.Add(ext);
        var file = await picker.PickSingleFileAsync();
        if (file is null) return;
        _coverBytes = await File.ReadAllBytesAsync(file.Path);
        await ShowCoverAsync(_coverBytes);
    }

    private async void SaveTags_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetListView("EditorTrackCombo").SelectedItem as AudioEntry;
        if (selected is null) { GetTextBlock("EditorStatusText").Text = "Choose a track first."; return; }
        try
        {
            // Snapshot every control value on the UI thread before entering Task.Run.
            // Accessing WinUI dependency objects from a worker thread can throw range/thread errors.
            var title = TitleBox.Text.Trim();
            var artist = ArtistBox.Text.Trim();
            var album = AlbumBox.Text.Trim();
            var albumArtist = AlbumArtistBox.Text.Trim();
            var genre = GenreBox.Text.Trim();
            var performers = SplitPeople(ArtistBox.Text);
            var albumArtists = SplitPeople(AlbumArtistBox.Text);
            var genres = SplitPeople(GenreBox.Text);
            var year = SafeUInt(YearBox.Value, 9999);
            var trackNumber = SafeUInt(TrackNumberBox.Value, 999);
            var discNumber = SafeUInt(DiscNumberBox.Value, 99);
            var cover = _coverBytes;
            var coverWarning = string.Empty;
            if (cover is not null && OptimizeCheck.IsChecked == true)
            {
                try { cover = await OptimizeCoverAsync(cover); }
                catch (Exception coverEx) { coverWarning = " Cover image kept unchanged (" + coverEx.GetType().Name + ")."; }
            }
            await Task.Run(() =>
            {
                using var audio = TagLib.File.Create(selected.Path);
                var originalPictures = audio.Tag.Pictures?.ToArray() ?? Array.Empty<IPicture>();
                var artworkChanged = false;
                audio.Tag.Title = title;
                audio.Tag.Performers = performers;
                audio.Tag.Album = album;
                audio.Tag.AlbumArtists = albumArtists;
                audio.Tag.Genres = genres;
                audio.Tag.Year = year;
                audio.Tag.Track = trackNumber;
                audio.Tag.Disc = discNumber;
                if (cover is not null)
                {
                    var mime = DetectImageMimeType(cover);
                    if (mime is not null)
                    {
                        try
                        {
                            audio.Tag.Pictures = new IPicture[]
                            {
                                new Picture(new ByteVector(cover))
                                {
                                    Type = PictureType.FrontCover,
                                    MimeType = mime,
                                    Description = "Front cover"
                                }
                            };
                            artworkChanged = true;
                        }
                        catch (ArgumentException)
                        {
                            coverWarning = " Tags saved; this audio format rejected the new cover image.";
                        }
                    }
                }
                try
                {
                    audio.Save();
                }
                catch (ArgumentException) when (artworkChanged)
                {
                    // Retry the metadata write with the original artwork. Some
                    // container/tag combinations reject newly embedded pictures.
                    audio.Tag.Pictures = originalPictures;
                    audio.Save();
                    coverWarning = " Tags saved; the previous cover was kept because this file rejected the new artwork.";
                }
            });
            selected.Title = title;
            selected.Artist = artist;
            selected.Album = album;
            selected.AlbumArtist = albumArtist;
            selected.Genre = genre;
            selected.Year = year;
            selected.Track = trackNumber;
            selected.Disc = discNumber;
            selected.Cover = cover;
            _coverBytes = cover;
            GetTextBlock("EditorStatusText").Text = "Tags saved successfully." + coverWarning;
            RefreshOverview();
        }
        catch (Exception ex)
        {
            GetTextBlock("EditorStatusText").Text = "Save failed: " + ex.GetType().Name + " - " + ex.Message;
        }
    }

    private static uint SafeUInt(double value, uint maximum)
        => !double.IsFinite(value) ? 0u : (uint)Math.Clamp(Math.Truncate(value), 0, maximum);

    private static string? DetectImageMimeType(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF) return "image/jpeg";
        if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47) return "image/png";
        if (bytes.Length >= 6 && System.Text.Encoding.ASCII.GetString(bytes, 0, 6).StartsWith("GIF", StringComparison.Ordinal)) return "image/gif";
        if (bytes.Length >= 12 && System.Text.Encoding.ASCII.GetString(bytes, 0, 4) == "RIFF" && System.Text.Encoding.ASCII.GetString(bytes, 8, 4) == "WEBP") return "image/webp";
        if (bytes.Length >= 2 && bytes[0] == 0x42 && bytes[1] == 0x4D) return "image/bmp";
        return null;
    }

    private static string[] SplitPeople(string value) => value.Split(new[] { ';', ',' }, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private static async Task<byte[]> OptimizeCoverAsync(byte[] bytes)
    {
        // Artwork optimization is optional: unsupported codecs or unusual image
        // dimensions must never prevent otherwise valid metadata from being saved.
        try
        {
            using var input = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(input))
            {
                writer.WriteBytes(bytes);
                await writer.StoreAsync();
                await writer.FlushAsync();
                writer.DetachStream();
            }
            input.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(input);
            if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0) return bytes;
            var side = Math.Min(decoder.PixelWidth, decoder.PixelHeight);
            var transform = new BitmapTransform
            {
                Bounds = new BitmapBounds
                {
                    X = (decoder.PixelWidth - side) / 2,
                    Y = (decoder.PixelHeight - side) / 2,
                    Width = side,
                    Height = side
                },
                ScaledWidth = 500,
                ScaledHeight = 500
            };
            var pixels = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Ignore,
                transform,
                ExifOrientationMode.IgnoreExifOrientation,
                ColorManagementMode.DoNotColorManage);
            using var output = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output);
            var dpiX = double.IsFinite(decoder.DpiX) && decoder.DpiX >= 1 && decoder.DpiX <= 1200 ? decoder.DpiX : 96;
            var dpiY = double.IsFinite(decoder.DpiY) && decoder.DpiY >= 1 && decoder.DpiY <= 1200 ? decoder.DpiY : 96;
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, 500, 500, dpiX, dpiY, pixels.DetachPixelData());
            await encoder.FlushAsync();
            if (output.Size == 0 || output.Size > 32 * 1024 * 1024) return bytes;
            var result = new byte[(int)output.Size];
            output.Seek(0);
            using var reader = new DataReader(output);
            await reader.LoadAsync((uint)output.Size);
            reader.ReadBytes(result);
            return result;
        }
        catch
        {
            return bytes;
        }
    }

    private void ParseFilename_Click(object sender, RoutedEventArgs e)
    {
        if (GetListView("EditorTrackCombo").SelectedItem is not AudioEntry item) return;
        var parsed = ParseName(Path.GetFileNameWithoutExtension(item.Path));
        if (!string.IsNullOrWhiteSpace(parsed.Artist)) ArtistBox.Text = parsed.Artist;
        TitleBox.Text = parsed.Title;
        GetTextBlock("EditorStatusText").Text = "Filename parsed.";
    }

    private void DrawWaveform(string path)
    {
        WaveformCanvas.Children.Clear();
        try
        {
            if (!string.Equals(_waveformPath, path, StringComparison.OrdinalIgnoreCase) || _waveformPeaks.Count == 0)
            {
                _waveformPeaks.Clear();
                using var reader = new AudioFileReader(path);
                var samples = new float[2048 * reader.WaveFormat.Channels];
                while (true)
                {
                    var read = reader.Read(samples, 0, samples.Length);
                    if (read == 0) break;
                    float minimum = 0;
                    float maximum = 0;
                    for (var i = 0; i < read; i++)
                    {
                        minimum = Math.Min(minimum, samples[i]);
                        maximum = Math.Max(maximum, samples[i]);
                    }
                    _waveformPeaks.Add((minimum, maximum));
                }
                _waveformPath = path;
            }
            if (_waveformPeaks.Count == 0) return;
            var width = Math.Max(1, WaveformCanvas.ActualWidth);
            var height = Math.Max(1, WaveformCanvas.ActualHeight);
            var visibleRange = 1.0 / _zoom;
            var first = Math.Clamp((int)Math.Floor(_viewStart * _waveformPeaks.Count), 0, _waveformPeaks.Count - 1);
            var last = Math.Clamp((int)Math.Ceiling((_viewStart + visibleRange) * _waveformPeaks.Count), first + 1, _waveformPeaks.Count);
            var visibleCount = last - first;
            var step = Math.Max(1, (int)Math.Ceiling(visibleCount / Math.Max(1, width / 2.5)));
            // Subtle editor grid and a centered waveform with equal positive/negative amplitude.
            var gridBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(32, 180, 188, 198));
            for (var line = 1; line < 4; line++)
            {
                var grid = new Rectangle { Width = 1, Height = height, Fill = gridBrush, IsHitTestVisible = false };
                Canvas.SetLeft(grid, width * line / 4.0); Canvas.SetTop(grid, 0); WaveformCanvas.Children.Add(grid);
            }
            var center = new Rectangle { Width = width, Height = 1, Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(72, 200, 205, 212)), IsHitTestVisible = false };
            Canvas.SetLeft(center, 0); Canvas.SetTop(center, height / 2); WaveformCanvas.Children.Add(center);
            var brush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 229, 112, 91));
            for (var i = first; i < last; i += step)
            {
                var minimum = 0f;
                var maximum = 0f;
                var limit = Math.Min(last, i + step);
                for (var sample = i; sample < limit; sample++)
                {
                    minimum = Math.Min(minimum, _waveformPeaks[sample].Min);
                    maximum = Math.Max(maximum, _waveformPeaks[sample].Max);
                }
                var top = height / 2 - maximum * height * 0.42;
                var bottom = height / 2 - minimum * height * 0.42;
                var barHeight = Math.Max(2, bottom - top);
                var sourcePosition = i / (double)_waveformPeaks.Count;
                var x = (sourcePosition - _viewStart) * _zoom * width;
                var rect = new Rectangle { Width = Math.Max(1.5, 2.0 * _zoom), Height = barHeight, Fill = brush, RadiusX = 1, RadiusY = 1, IsHitTestVisible = false };
                Canvas.SetLeft(rect, x);
                Canvas.SetTop(rect, top);
                WaveformCanvas.Children.Add(rect);
            }
            DrawTimelineRuler();
            DrawTimelineOverlays();
        }
        catch { GetTextBlock("EditorStatusText").Text = "Waveform preview is unavailable for this codec."; }
    }

    private double TimelinePosition(double x)
    {
        var visibleRange = 1.0 / _zoom;
        return Math.Clamp(_viewStart + (x / Math.Max(1, WaveformCanvas.ActualWidth)) * visibleRange, 0, 1);
    }

    private void DrawTimelineRuler()
    {
        if (TimelineRulerCanvas is null || TimelineRulerCanvas.ActualWidth <= 0) return;
        TimelineRulerCanvas.Children.Clear();
        var track = FindTaggedListView(this.Content as DependencyObject, "EditorTrackCombo")?.SelectedItem as AudioEntry;
        if (track is null || track.Duration.TotalSeconds <= 0) return;
        var width = TimelineRulerCanvas.ActualWidth;
        var duration = track.Duration.TotalSeconds;
        var visibleStart = _viewStart * duration;
        var visibleEnd = Math.Min(duration, (_viewStart + 1.0 / _zoom) * duration);
        var visibleSeconds = Math.Max(0.001, visibleEnd - visibleStart);
        var rawStep = visibleSeconds / Math.Max(1, width / 92.0);
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(0.001, rawStep))));
        var normalized = rawStep / magnitude;
        var step = (normalized <= 1 ? 1 : normalized <= 2 ? 2 : normalized <= 5 ? 5 : 10) * magnitude;
        var firstTick = Math.Ceiling(visibleStart / step) * step;
        for (var seconds = firstTick; seconds <= visibleEnd; seconds += step)
        {
            var x = ((seconds / duration) - _viewStart) * _zoom * width;
            var tick = new Rectangle { Width = 1, Height = 7, Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(150, 145, 151, 160)), IsHitTestVisible = false };
            Canvas.SetLeft(tick, x); Canvas.SetTop(tick, 0); TimelineRulerCanvas.Children.Add(tick);
            var labelTime = TimeSpan.FromSeconds(seconds);
            var labelText = labelTime.TotalHours >= 1 ? labelTime.ToString(@"hh\:mm\:ss") : labelTime.ToString(@"mm\:ss");
            var label = new TextBlock { Text = labelText, FontSize = 10, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(210, 190, 185, 188)), IsHitTestVisible = false };
            Canvas.SetLeft(label, Math.Min(Math.Max(0, x + 4), Math.Max(0, width - 58))); Canvas.SetTop(label, 9); TimelineRulerCanvas.Children.Add(label);
        }
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => SetZoom(Math.Min(32, _zoom * 1.5));
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => SetZoom(Math.Max(1, _zoom / 1.5));
    private void ZoomFit_Click(object sender, RoutedEventArgs e) { _viewStart = 0; SetZoom(1); }
    private void ClearSelection_Click(object sender, RoutedEventArgs e)
    {
        _selectionStart = _playheadPosition; _selectionEnd = _playheadPosition;
        UpdateTimelineSelection();
    }
    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        _selectionStart = 0; _selectionEnd = 1;
        UpdateTimelineSelection();
    }
    private void SetZoom(double value)
    {
        var center = _viewStart + 0.5 / _zoom;
        _zoom = Math.Clamp(value, 1, 32);
        var range = 1.0 / _zoom;
        _viewStart = Math.Clamp(center - range / 2, 0, 1 - range);
        if (ZoomLevelText is not null) ZoomLevelText.Text = $"{_zoom * 100:0}%";
        if (!string.IsNullOrEmpty(_waveformPath)) DrawWaveform(_waveformPath);
    }
    private void TimelineRulerCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => DrawTimelineRuler();

    private void WaveformCanvas_PointerPressed(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (GetListView("EditorTrackCombo").SelectedItem is not AudioEntry) return;
        _isSelecting = true;
        _selectionStart = TimelinePosition(e.GetCurrentPoint(WaveformCanvas).Position.X);
        _selectionEnd = _selectionStart;
        _playheadPosition = _selectionStart;
        DrawTimelineOverlays();
        WaveformCanvas.CapturePointer(e.Pointer);
        UpdateTimelineSelection();
    }

    private void WaveformCanvas_PointerMoved(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (!_isSelecting) return;
        _selectionEnd = TimelinePosition(e.GetCurrentPoint(WaveformCanvas).Position.X);
        UpdateTimelineSelection();
    }

    private void WaveformCanvas_PointerReleased(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        if (!_isSelecting) return;
        _selectionEnd = TimelinePosition(e.GetCurrentPoint(WaveformCanvas).Position.X);
        _isSelecting = false;
        WaveformCanvas.ReleasePointerCapture(e.Pointer);
        if (Math.Abs(_selectionEnd - _selectionStart) < 0.002)
        {
            _selectionStart = _selectionEnd;
            if (_audioReader is not null) _audioReader.Position = (long)(_playheadPosition * _audioReader.Length);
        }
        UpdateTimelineSelection();
    }

    private void UpdateTimelineSelection()
    {
        var left = Math.Min(_selectionStart, _selectionEnd);
        var right = Math.Max(_selectionStart, _selectionEnd);
        TrimStartSlider.Value = left * 1000;
        TrimEndSlider.Value = right * 1000;
        DrawTimelineOverlays();
        if (GetListView("EditorTrackCombo").SelectedItem is AudioEntry item)
        {
            var a = TimeSpan.FromSeconds(item.Duration.TotalSeconds * left);
            var b = TimeSpan.FromSeconds(item.Duration.TotalSeconds * right);
            TimelineTimeText.Text = $"{a:mm\\:ss\\.fff} – {b:mm\\:ss\\.fff}";
        }
    }

    private void DrawTimelineOverlays()
    {
        if (WaveformCanvas is null || WaveformCanvas.ActualWidth <= 0) return;
        foreach (var item in WaveformCanvas.Children.OfType<FrameworkElement>().Where(x => x.Tag is string tag && (tag == "SelectionOverlay" || tag == "PlayheadLine" || tag == "PlayheadMarker" || tag == "SelectionStartHandle" || tag == "SelectionEndHandle")).ToList())
            WaveformCanvas.Children.Remove(item);
        var width = WaveformCanvas.ActualWidth;
        var height = WaveformCanvas.ActualHeight;
        var x1 = (Math.Min(_selectionStart, _selectionEnd) - _viewStart) * _zoom * width;
        var x2 = (Math.Max(_selectionStart, _selectionEnd) - _viewStart) * _zoom * width;
        var left = Math.Clamp(x1, 0, width);
        var right = Math.Clamp(x2, 0, width);
        if (right > left)
        {
            var selection = new Rectangle { Tag = "SelectionOverlay", Width = right - left, Height = height, Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(82, 225, 91, 67)), IsHitTestVisible = false };
            Canvas.SetLeft(selection, left); Canvas.SetTop(selection, 0); WaveformCanvas.Children.Add(selection);
            var startHandle = new Rectangle { Tag = "SelectionStartHandle", Width = 2, Height = height, Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(230, 245, 112, 88)), IsHitTestVisible = false };
            Canvas.SetLeft(startHandle, left); Canvas.SetTop(startHandle, 0); WaveformCanvas.Children.Add(startHandle);
            var endHandle = new Rectangle { Tag = "SelectionEndHandle", Width = 2, Height = height, Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(230, 245, 112, 88)), IsHitTestVisible = false };
            Canvas.SetLeft(endHandle, Math.Max(left, right - 2)); Canvas.SetTop(endHandle, 0); WaveformCanvas.Children.Add(endHandle);
        }
        var playheadX = (_playheadPosition - _viewStart) * _zoom * width;
        if (playheadX >= 0 && playheadX <= width)
        {
            var playhead = new Rectangle { Tag = "PlayheadLine", Width = 2, Height = height, Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 245, 112, 88)), IsHitTestVisible = false };
            Canvas.SetLeft(playhead, playheadX); Canvas.SetTop(playhead, 0); WaveformCanvas.Children.Add(playhead);
            var marker = new Polygon
            {
                Tag = "PlayheadMarker",
                Points = new PointCollection
                {
                    new Windows.Foundation.Point(playheadX - 6, 0),
                    new Windows.Foundation.Point(playheadX + 6, 0),
                    new Windows.Foundation.Point(playheadX, 10)
                },
                Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 245, 112, 88)),
                IsHitTestVisible = false
            };
            WaveformCanvas.Children.Add(marker);
        }
    }

    private void RootLayout_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(RootLayout.XamlRoot);
        if (focused is Microsoft.UI.Xaml.Controls.TextBox || focused is NumberBox || focused is PasswordBox) return;
        var controlDown = (GetKeyState(0x11) & 0x8000) != 0;
        var shiftDown = (GetKeyState(0x10) & 0x8000) != 0;
        if (controlDown && e.Key == Windows.System.VirtualKey.S)
        {
            e.Handled = true;
            SaveProject_Click(this, new RoutedEventArgs());
            return;
        }
        if (controlDown && e.Key == Windows.System.VirtualKey.A)
        {
            e.Handled = true;
            _selectionStart = 0;
            _selectionEnd = 1;
            _playheadPosition = 0;
            UpdateTimelineSelection();
            return;
        }
        if (e.Key == Windows.System.VirtualKey.Home || e.Key == Windows.System.VirtualKey.End)
        {
            e.Handled = true;
            _playheadPosition = e.Key == Windows.System.VirtualKey.Home ? 0 : 1;
            if (_audioReader is not null) _audioReader.Position = (long)(_playheadPosition * _audioReader.Length);
            DrawTimelineOverlays();
            return;
        }
        if (shiftDown && (e.Key == Windows.System.VirtualKey.Left || e.Key == Windows.System.VirtualKey.Right))
        {
            e.Handled = true;
            if (GetListView("EditorTrackCombo").SelectedItem is AudioEntry track)
            {
                if (Math.Abs(_selectionEnd - _selectionStart) < 0.000001) _selectionStart = _playheadPosition;
                var step = 0.1 / Math.Max(0.1, track.Duration.TotalSeconds);
                _playheadPosition = Math.Clamp(_playheadPosition + (e.Key == Windows.System.VirtualKey.Left ? -step : step), 0, 1);
                _selectionEnd = _playheadPosition;
                if (_audioReader is not null) _audioReader.Position = (long)(_playheadPosition * _audioReader.Length);
                UpdateTimelineSelection();
            }
            return;
        }
        if (e.Key == Windows.System.VirtualKey.Space)
        {
            e.Handled = true;
            if (_waveOut?.PlaybackState == PlaybackState.Playing) { _waveOut.Pause(); _playbackTimer?.Stop(); }
            else Play_Click(this, new RoutedEventArgs());
        }
        else if (e.Key == Windows.System.VirtualKey.Delete)
        {
            e.Handled = true;
            DeleteSelection_Click(this, new RoutedEventArgs());
        }
        else if (e.Key == Windows.System.VirtualKey.Left || e.Key == Windows.System.VirtualKey.Right)
        {
            var duration = (GetListView("EditorTrackCombo").SelectedItem as AudioEntry)?.Duration.TotalSeconds ?? 60;
            var delta = 0.1 / Math.Max(0.1, duration);
            _playheadPosition = Math.Clamp(_playheadPosition + (e.Key == Windows.System.VirtualKey.Left ? -delta : delta), 0, 1);
            if (_audioReader is not null) _audioReader.Position = (long)(_playheadPosition * _audioReader.Length);
            DrawTimelineOverlays();
        }
        else if (e.Key == Windows.System.VirtualKey.Home)
        {
            _playheadPosition = 0; if (_audioReader is not null) _audioReader.Position = 0; DrawTimelineOverlays();
        }
        else if (e.Key == Windows.System.VirtualKey.End)
        {
            _playheadPosition = 1; if (_audioReader is not null) _audioReader.Position = _audioReader.Length; DrawTimelineOverlays();
        }
        else if (e.Key == Windows.System.VirtualKey.F)
        {
            e.Handled = true;
            ZoomFit_Click(this, new RoutedEventArgs());
        }
        else if (e.Key == Windows.System.VirtualKey.A && (GetKeyState(0x11) & 0x8000) != 0)
        {
            SelectAll_Click(this, new RoutedEventArgs()); e.Handled = true;
        }
        else if (e.Key == Windows.System.VirtualKey.Escape)
        {
            ClearSelection_Click(this, new RoutedEventArgs()); e.Handled = true;
        }
        else if (e.Key == Windows.System.VirtualKey.Add)
        {
            e.Handled = true;
            ZoomIn_Click(this, new RoutedEventArgs());
        }
        else if (e.Key == Windows.System.VirtualKey.Subtract)
        {
            e.Handled = true;
            ZoomOut_Click(this, new RoutedEventArgs());
        }
    }

    private async void DeleteSelection_Click(object sender, RoutedEventArgs e)
    {
        if (GetListView("EditorTrackCombo").SelectedItem is not AudioEntry item) return;
        var start = Math.Min(_selectionStart, _selectionEnd);
        var end = Math.Max(_selectionStart, _selectionEnd);
        if (end - start < 0.001) { GetTextBlock("EditorStatusText").Text = "Drag across the waveform to select audio first."; return; }
        var ffmpeg = ResolveFfmpeg();
        if (ffmpeg is null) { GetTextBlock("EditorStatusText").Text = "FFmpeg is required for destructive editing."; return; }
        var duration = item.Duration.TotalSeconds;
        var from = duration * start;
        var to = duration * end;
        if (from <= 0 && to >= duration) { GetTextBlock("EditorStatusText").Text = "Select less than the entire track."; return; }
        var outputDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "MpID Edits");
        Directory.CreateDirectory(outputDirectory);
        var output = Path.Combine(outputDirectory, Path.GetFileNameWithoutExtension(item.Path) + "-edited-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".flac");
        var filter = from <= 0
            ? $"[0:a]atrim=start={to.ToString("0.######", CultureInfo.InvariantCulture)},asetpts=PTS-STARTPTS[out]"
            : to >= duration
                ? $"[0:a]atrim=end={from.ToString("0.######", CultureInfo.InvariantCulture)},asetpts=PTS-STARTPTS[out]"
                : $"[0:a]atrim=end={from.ToString("0.######", CultureInfo.InvariantCulture)},asetpts=PTS-STARTPTS[a];[0:a]atrim=start={to.ToString("0.######", CultureInfo.InvariantCulture)},asetpts=PTS-STARTPTS[b];[a][b]concat=n=2:v=0:a=1[out]";
        try
        {
            StopPlayback();
            var info = new ProcessStartInfo { FileName = ffmpeg, UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            foreach (var arg in new[] { "-hide_banner", "-y", "-i", item.Path, "-filter_complex", filter, "-map", "[out]", "-c:a", "flac", output }) info.ArgumentList.Add(arg);
            using var process = Process.Start(info) ?? throw new InvalidOperationException("FFmpeg could not be started.");
            var error = await process.StandardError.ReadToEndAsync(); await process.WaitForExitAsync();
            if (process.ExitCode != 0) throw new InvalidOperationException(error.Split('\n').LastOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "FFmpeg failed.");
            AddFile(output);
            GetTextBlock("EditorStatusText").Text = "Selection removed. Edited FLAC saved to: " + output;
            _selectionStart = 0; _selectionEnd = 1; UpdateTimelineSelection();
        }
        catch (Exception ex) { GetTextBlock("EditorStatusText").Text = "Edit failed: " + ex.Message; }
    }

    private void TrimSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e) => UpdateTrimLabels();

    private void UpdateTrimLabels()
    {
        // The editor page is collapsed at startup. Its controls may not have
        // entered the visual tree yet when the sliders raise ValueChanged.
        // Treat missing controls as "not ready" instead of failing app startup.
        var startText = FindTaggedTextBlock(this.Content as DependencyObject, "TrimStartText");
        var endText = FindTaggedTextBlock(this.Content as DependencyObject, "TrimEndText");
        var trackList = FindTaggedListView(this.Content as DependencyObject, "EditorTrackCombo");
        if (startText is null || endText is null || trackList is null) return;

        var duration = (trackList.SelectedItem as AudioEntry)?.Duration ?? TimeSpan.Zero;
        var start = TimeSpan.FromTicks((long)(duration.Ticks * TrimStartSlider.Value / 1000));
        var end = TimeSpan.FromTicks((long)(duration.Ticks * TrimEndSlider.Value / 1000));
        startText.Text = $"Start: {start:mm\\:ss}";
        endText.Text = $"End: {end:mm\\:ss}";
    }

    private async void ExportTrim_Click(object sender, RoutedEventArgs e)
    {
        if (GetListView("EditorTrackCombo").SelectedItem is not AudioEntry item) { GetTextBlock("EditorStatusText").Text = "Choose a track first."; return; }
        var ffmpeg = ResolveFfmpeg();
        if (ffmpeg is null) { GetTextBlock("EditorStatusText").Text = "FFmpeg is required for audio trimming. Configure it in Settings."; return; }
        var duration = item.Duration.TotalSeconds;
        var start = duration * TrimStartSlider.Value / 1000d;
        var end = duration * TrimEndSlider.Value / 1000d;
        if (end <= start) { GetTextBlock("EditorStatusText").Text = "The end position must be after the start position."; return; }
        var outputDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "MpID Edits");
        Directory.CreateDirectory(outputDirectory);
        var output = Path.Combine(outputDirectory, Path.GetFileNameWithoutExtension(item.Path) + "-trimmed.flac");
        try
        {
            var info = new ProcessStartInfo { FileName = ffmpeg, UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true };
            foreach (var arg in new[] { "-hide_banner", "-y", "-i", item.Path, "-map", "0:a:0", "-af", $"atrim=start={start.ToString("0.###", CultureInfo.InvariantCulture)}:end={end.ToString("0.###", CultureInfo.InvariantCulture)},asetpts=PTS-STARTPTS", "-c:a", "flac", output }) info.ArgumentList.Add(arg);
            using var process = Process.Start(info) ?? throw new InvalidOperationException("FFmpeg could not be started.");
            var error = await process.StandardError.ReadToEndAsync(); await process.WaitForExitAsync();
            if (process.ExitCode != 0) throw new InvalidOperationException(error.Split('\n').LastOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? "FFmpeg failed.");
            GetTextBlock("EditorStatusText").Text = $"Trimmed FLAC exported: {output}";
        }
        catch (Exception ex) { GetTextBlock("EditorStatusText").Text = "Trim failed: " + ex.Message; }
    }

    private void WaveformCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (GetListView("EditorTrackCombo").SelectedItem is AudioEntry item) DrawWaveform(item.Path);
    }

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (GetListView("EditorTrackCombo").SelectedItem is not AudioEntry item) { GetTextBlock("EditorStatusText").Text = "Choose a track first."; return; }
        try
        {
            if (_waveOut?.PlaybackState == PlaybackState.Playing)
            {
                _waveOut.Pause(); _playbackTimer?.Stop();
                GetTextBlock("EditorStatusText").Text = "Paused: " + item.Name;
                return;
            }
            if (_waveOut?.PlaybackState == PlaybackState.Paused)
            {
                _waveOut.Play();
                _playbackTimer?.Start();
                GetTextBlock("EditorStatusText").Text = "Resumed: " + item.Name;
                return;
            }
            StopPlayback();
            _audioReader = new AudioFileReader(item.Path);
            _audioReader.Position = (long)(_playheadPosition * _audioReader.Length);
            _waveOut = new WaveOutEvent();
            _waveOut.Init(_audioReader);
            _waveOut.Play();
            _playbackTimer?.Start();
            GetTextBlock("EditorStatusText").Text = "Playing: " + item.Name;
        }
        catch (Exception ex) { StopPlayback(); GetTextBlock("EditorStatusText").Text = "Playback unavailable: " + ex.Message; }
    }

    private void Stop_Click(object sender, RoutedEventArgs e) { StopPlayback(); _playheadPosition = 0; DrawTimelineOverlays(); GetTextBlock("EditorStatusText").Text = "Playback stopped."; }
    private void StopPlayback()
    {
        _playbackTimer?.Stop();
        _waveOut?.Stop();
        _waveOut?.Dispose(); _waveOut = null;
        _audioReader?.Dispose(); _audioReader = null;
    }
    private void UpdatePlaybackPosition()
    {
        if (_audioReader is not null)
        {
            _playheadPosition = (double)_audioReader.Position / Math.Max(1, _audioReader.Length);
            if (GetListView("EditorTrackCombo").SelectedItem is AudioEntry item)
            {
                var current = TimeSpan.FromSeconds(item.Duration.TotalSeconds * _playheadPosition);
                TimelineTimeText.Text = $"{current:mm\\:ss\\.fff} / {item.Duration:mm\\:ss\\.fff}";
            }
            DrawTimelineOverlays();
            if (_audioReader.Position >= _audioReader.Length) StopPlayback();
        }
    }

    private void GoEditor_Click(object sender, RoutedEventArgs e) => Navigate("editor");
    private void GoConvert_Click(object sender, RoutedEventArgs e) => Navigate("convert");
    private void RemoveSelected_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in GetListView("LibraryList").SelectedItems.Cast<AudioEntry>().ToList()) _files.Remove(item);
        RefreshOverview();
    }

    private void NewProject_Click(object sender, RoutedEventArgs e)
    {
        _currentProjectPath = null;
        _files.Clear();
        _coverBytes = null;
        RefreshOverview();
        Navigate("projects");
    }

    private async void OpenProject_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker(); InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this)); picker.FileTypeFilter.Add(".mpidproj");
        var file = await picker.PickSingleFileAsync(); if (file is null) return;
        try
        {
            var project = JsonSerializer.Deserialize<ProjectDocument>(await File.ReadAllTextAsync(file.Path)) ?? new ProjectDocument();
            _files.Clear(); foreach (var path in project.Files.Where(File.Exists)) AddFile(path);
            _currentProjectPath = file.Path;
            if (!_projects.Contains(file.Path)) _projects.Add(file.Path);
            RefreshOverview(); Navigate("library");
        }
        catch (Exception ex) { GetTextBlock("EditorStatusText").Text = "Could not open project: " + ex.Message; }
    }

    private async void SaveProject_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_currentProjectPath))
        {
            var picker = new FileSavePicker(); InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this)); picker.SuggestedFileName = "My MpID Project"; picker.FileTypeChoices.Add("MpID project", new List<string> { ".mpidproj" });
            var file = await picker.PickSaveFileAsync(); if (file is null) return; _currentProjectPath = file.Path;
        }
        try
        {
            var project = new ProjectDocument { Name = Path.GetFileNameWithoutExtension(_currentProjectPath), Files = _files.Select(x => x.Path).ToList(), Updated = DateTimeOffset.Now };
            await File.WriteAllTextAsync(_currentProjectPath, JsonSerializer.Serialize(project, new JsonSerializerOptions { WriteIndented = true }));
            if (!_projects.Contains(_currentProjectPath)) _projects.Add(_currentProjectPath);
            RefreshOverview(); GetTextBlock("EditorStatusText").Text = "Project saved.";
        }
        catch (Exception ex) { GetTextBlock("EditorStatusText").Text = "Project save failed: " + ex.Message; }
    }

    private async void ProjectList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (GetListView("ProjectList").SelectedItem is not string path || !File.Exists(path)) return;
        try
        {
            var project = JsonSerializer.Deserialize<ProjectDocument>(await File.ReadAllTextAsync(path));
            if (project is null) return;
            _files.Clear(); foreach (var file in project.Files.Where(File.Exists)) AddFile(file);
            _currentProjectPath = path; RefreshOverview(); Navigate("library");
        }
        catch { }
    }

    private async void Convert_Click(object sender, RoutedEventArgs e)
    {
        var selected = GetListView("ConvertList").SelectedItems.Cast<AudioEntry>().ToList();
        if (selected.Count == 0) selected = _files.ToList();
        if (selected.Count == 0) { GetTextBlock("ConvertStatusText").Text = "Add or select audio files first."; return; }
        var ffmpeg = ResolveFfmpeg();
        if (ffmpeg is null) { GetTextBlock("ConvertStatusText").Text = "FFmpeg not found. Set its path in Settings."; return; }
        var tag = (GetListView("FormatCombo").SelectedItem as ListViewItem)?.Tag?.ToString() ?? "mp3";
        var quality = GetListView("QualityCombo").SelectedIndex;
        var outputDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "MpID Exports");
        Directory.CreateDirectory(outputDirectory);
        ConvertProgress.Value = 0;
        for (var i = 0; i < selected.Count; i++)
        {
            var item = selected[i];
            var output = Path.Combine(outputDirectory, Path.GetFileNameWithoutExtension(item.Path) + "." + tag);
            var codecArgs = tag switch
            {
                "wav" => "-c:a pcm_s24le",
                "flac" => "-c:a flac -compression_level 8",
                "mp3" => quality == 2 ? "-c:a libmp3lame -b:a 320k" : quality == 0 ? "-c:a libmp3lame -b:a 128k" : "-c:a libmp3lame -q:a 2",
                "aac" => quality == 0 ? "-c:a aac -b:a 128k" : "-c:a aac -b:a 256k",
                "m4a" => quality == 2 ? "-c:a alac" : quality == 0 ? "-c:a aac -b:a 128k" : "-c:a aac -b:a 256k",
                "ogg" => quality == 2 ? "-c:a flac" : quality == 0 ? "-c:a libvorbis -q:a 3" : "-c:a libvorbis -q:a 6",
                "opus" => quality == 0 ? "-c:a libopus -b:a 64k" : "-c:a libopus -b:a 160k",
                "wma" => "-c:a wmav2 -b:a 192k",
                _ => "-c:a copy"
            };
            var args = $"-hide_banner -y -i \"{item.Path}\" -map_metadata 0 {codecArgs} \"{output}\"";
            try
            {
                using var process = new Process { StartInfo = new ProcessStartInfo { FileName = ffmpeg, Arguments = args, UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true } };
                process.Start(); var error = await process.StandardError.ReadToEndAsync(); await process.WaitForExitAsync();
                if (process.ExitCode != 0) throw new InvalidOperationException(error.Split('\n').LastOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "FFmpeg failed.");
                GetTextBlock("ConvertStatusText").Text = $"Converted {i + 1}/{selected.Count}: {Path.GetFileName(output)}";
            }
            catch (Exception ex) { GetTextBlock("ConvertStatusText").Text = $"Conversion failed: {ex.Message}"; }
            ConvertProgress.Value = (i + 1) * 100.0 / selected.Count;
        }
        GetTextBlock("ConvertStatusText").Text = $"Finished. Output: {outputDirectory}";
    }

    private string? ResolveFfmpeg()
    {
        var configured = _settings.FfmpegPath;
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;
        var bundled = Path.Combine(AppContext.BaseDirectory, "Tools", "ffmpeg.exe");
        if (File.Exists(bundled)) return bundled;
        var path = Environment.GetEnvironmentVariable("PATH")?.Split(Path.PathSeparator).Select(x => Path.Combine(x, "ffmpeg.exe")).FirstOrDefault(File.Exists);
        return path;
    }

    private async void BrowseFfmpeg_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker(); InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this)); picker.FileTypeFilter.Add(".exe");
        var file = await picker.PickSingleFileAsync(); if (file is null) return;
        FfmpegPathBox.Text = file.Path; _settings.FfmpegPath = file.Path; SaveSettings(); UpdateFfmpegStatus();
    }

    private void UpdateFfmpegStatus() => SetTextBlock("FfmpegStatusText", ResolveFfmpeg() is null ? "FFmpeg not configured" : "FFmpeg ready");
    private void LoadSettings()
    {
        try { if (File.Exists(_settingsFile)) _settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_settingsFile)) ?? new(); } catch { }
        FfmpegPathBox.Text = _settings.FfmpegPath ?? "";
        // SettingsView starts collapsed; its controls are not in the visual tree yet.
        // Selection is applied when the user opens Settings.
    }

    private void SettingsView_Loaded(object sender, RoutedEventArgs e)
    {
        ApplySavedSettingsSelections();
    }

    private void ApplySavedSettingsSelections()
    {
        var languageCombo = FindTaggedListView(SettingsView, "LanguageCombo");
        var themeCombo = FindTaggedListView(SettingsView, "ThemeCombo");
        if (languageCombo is null || themeCombo is null) return;

        _changingLanguage = true;
        _changingTheme = true;
        try
        {
            var lang = _settings.Language ?? "auto";
            languageCombo.SelectedIndex = lang == "en" ? 1 : lang == "de" ? 2 : 0;
            themeCombo.SelectedIndex = _settings.Theme == "light" ? 1 : _settings.Theme == "dark" ? 2 : 0;
        }
        finally
        {
            _changingLanguage = false;
            _changingTheme = false;
        }
    }

    private void SaveSettings() { Directory.CreateDirectory(_dataDirectory); File.WriteAllText(_settingsFile, JsonSerializer.Serialize(_settings, new JsonSerializerOptions { WriteIndented = true })); }
    private void SaveSettings_Click(object sender, RoutedEventArgs e) { _settings.FfmpegPath = FfmpegPathBox.Text.Trim(); SaveSettings(); UpdateFfmpegStatus(); }
    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_changingLanguage || sender is not ListView list || list.SelectedItem is not ListViewItem item) return;
        _settings.Language = item.Tag?.ToString() ?? "auto"; SaveSettings(); ApplyLanguage();
    }
    private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_changingTheme || sender is not ListView list || list.SelectedItem is not ListViewItem item) return;
        _settings.Theme = item.Tag?.ToString() ?? "default"; SaveSettings(); ApplyTheme();
    }
    private string ActiveLanguage()
    {
        if (_settings.Language is "en" or "de") return _settings.Language;
        var windows = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        return windows == "de" ? "de" : "en";
    }
    private void ApplyTheme()
    {
        var theme = _settings.Theme switch { "light" => ElementTheme.Light, "dark" => ElementTheme.Dark, _ => ElementTheme.Default };
        RootNav.RequestedTheme = theme;
    }
    // Resolve ListView controls by Tag instead of generated XAML fields.
    private ListView GetListView(string key)
    {
        if (FindTaggedListView(this.Content as DependencyObject, key) is { } result) return result;
        throw new InvalidOperationException($"The list element '{key}' could not be found in the visual tree.");
    }

    private static ListView? FindTaggedListView(DependencyObject? root, string key)
    {
        if (root is null) return null;
        if (root is ListView listView && root is FrameworkElement element && string.Equals(element.Tag as string, key, StringComparison.Ordinal)) return listView;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var found = FindTaggedListView(VisualTreeHelper.GetChild(root, i), key);
            if (found is not null) return found;
        }
        return null;
    }

    // TextBlock references are resolved by Tag rather than generated x:Name fields.
    // This avoids WinUI compiled-XAML field casts that have caused startup failures on some runtimes.
    private TextBlock GetTextBlock(string key)
    {
        if (FindTaggedTextBlock(this.Content as DependencyObject, key) is { } result) return result;
        throw new InvalidOperationException($"The text element '{key}' could not be found in the visual tree.");
    }

    private static TextBlock? FindTaggedTextBlock(DependencyObject? root, string key)
    {
        if (root is null) return null;
        if (root is TextBlock textBlock && root is FrameworkElement element && string.Equals(element.Tag as string, key, StringComparison.Ordinal)) return textBlock;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var found = FindTaggedTextBlock(VisualTreeHelper.GetChild(root, i), key);
            if (found is not null) return found;
        }
        return null;
    }

    private void SetTextBlock(string key, string value)
    {
        // Collapsed NavigationView pages may not be materialized yet. Skip their labels
        // during startup; the same method runs again when language settings change.
        var textBlock = FindTaggedTextBlock(this.Content as DependencyObject, key);
        if (textBlock is not null) textBlock.Text = value;
    }

    private void ApplyLanguage()
    {
        var de = ActiveLanguage() == "de";
        _changingLanguage = true;
        SetTextBlock("BrandSubtitle", de ? "Audio-Arbeitsbereich" : "Audio workspace");
        var navItems = RootNav.MenuItems.OfType<NavigationViewItem>().ToList();
        if (navItems.Count >= 5) { navItems[0].Content = de ? "Start" : "Home"; navItems[1].Content = de ? "Mediathek" : "Library"; navItems[2].Content = de ? "Audio-Editor" : "Audio editor"; navItems[3].Content = de ? "Konverter" : "Converter"; navItems[4].Content = de ? "Projekte" : "Projects"; }
        var settingsItem = RootNav.FooterMenuItems.OfType<NavigationViewItem>().FirstOrDefault();
        if (settingsItem is not null) settingsItem.Content = de ? "Einstellungen" : "Settings";
        SetTextBlock("HomeTitle", de ? "Dein Audio-Arbeitsbereich" : "Your audio workspace");
        SetTextBlock("HomeDescription", de ? "Metadaten verwalten, Audio bearbeiten und Formate konvertieren." : "Manage metadata, edit audio and convert formats in one place.");
        SetTextBlock("QuickAddTitle", de ? "Audiodateien hinzufügen" : "Add audio files");
        SetTextBlock("QuickProjectTitle", de ? "Neues Projekt" : "New project");
        SetTextBlock("QuickConvertTitle", de ? "Audio konvertieren" : "Convert audio");
        SetTextBlock("RecentTitle", de ? "Zuletzt hinzugefügt" : "Recently added");
        SetTextBlock("OverviewTitle", de ? "Bibliotheksübersicht" : "Library overview");
        SetTextBlock("TipTitle", de ? "Hinweis zur Qualität" : "A note about quality");
        SetTextBlock("TipText", de ? "Verlustfreie Formate erhalten das dekodierte Quellaudio. Bereits entfernte Informationen aus verlustbehafteten Dateien lassen sich nicht wiederherstellen." : "Lossless formats preserve the decoded source audio. Converting a lossy file to a lossless format cannot restore information that was already removed.");
        SetTextBlock("LibraryTitle", de ? "Mediathek" : "Library");
        SetTextBlock("LibraryDescription", de ? "Deine importierten Audiodateien." : "Your imported audio files.");
        SetTextBlock("EditorTitle", de ? "Audio-Editor" : "Audio editor");
        SetTextBlock("EditorDescription", de ? "Tags bearbeiten und die Audio-Wellenform ansehen." : "Edit tags and inspect the audio waveform.");
        SetTextBlock("PlayLabel", de ? "Wiedergabe" : "Play");
        SetTextBlock("StopLabel", de ? "Stopp" : "Stop");
        SetTextBlock("WaveformTitle", de ? "Wellenform-Vorschau" : "Waveform preview");
        SetTextBlock("CoverButtonLabel", de ? "Cover auswählen" : "Choose cover");
        SetTextBlock("ParseLabel", de ? "Dateiname auswerten" : "Parse filename");
        SetTextBlock("SaveTagsLabel", de ? "Tags speichern" : "Save tags");
        SetTextBlock("ConvertTitle", de ? "Audiokonverter" : "Audio converter");
        SetTextBlock("ConvertDescription", de ? "Zwischen gängigen Audioformaten mit FFmpeg konvertieren." : "Convert between popular audio formats with FFmpeg.");
        SetTextBlock("TrimTitle", de ? "Ausschnitt schneiden" : "Trim selection");
        SetTextBlock("TrimExportLabel", de ? "Ausschnitt exportieren" : "Export selection");
        SetTextBlock("QualityNote", de ? "Verlustfreie Ausgabe erhält das dekodierte Quellaudio. Aus verlustbehafteten Quellen lässt sich verlorene Qualität nicht zurückholen." : "Lossless output preserves the decoded source; lossy source audio cannot be restored.");
        SetTextBlock("ConvertAddLabel", de ? "Dateien hinzufügen" : "Add files");
        SetTextBlock("FfmpegBrowseLabel", de ? "FFmpeg suchen" : "Locate FFmpeg");
        SetTextBlock("ConvertButtonLabel", de ? "Auswahl konvertieren" : "Convert selected");
        SetTextBlock("ProjectsTitle", de ? "Projekte" : "Projects");
        SetTextBlock("ProjectsDescription", de ? "Dateilisten und Bearbeitungssitzungen als MpID-Projekte speichern." : "Save track lists and editing sessions as MpID projects.");
        SetTextBlock("SettingsTitle", de ? "Einstellungen" : "Settings");
        SetTextBlock("SettingsDescription", de ? "MpID Studio anpassen." : "Personalize MpID Studio.");
        SetTextBlock("AppearanceTitle", de ? "Darstellung und Sprache" : "Appearance and language");
        SetTextBlock("AudioToolsTitle", de ? "Audio-Werkzeuge" : "Audio tools");
        SetTextBlock("FfmpegPathLabel", de ? "Pfad zur FFmpeg-Anwendung" : "FFmpeg executable path");
        SetTextBlock("EditorTrackHeader", de ? "Ausgewählter Titel" : "Selected track");
        TitleBox.Header = de ? "Titel" : "Title";
        ArtistBox.Header = de ? "Interpret" : "Artist";
        AlbumBox.Header = de ? "Album" : "Album";
        AlbumArtistBox.Header = de ? "Album-Interpret" : "Album artist";
        GenreBox.Header = de ? "Genre" : "Genre";
        YearBox.Header = de ? "Jahr" : "Year";
        TrackNumberBox.Header = de ? "Titelnummer" : "Track number";
        DiscNumberBox.Header = de ? "CD-Nummer" : "Disc number";
        OptimizeCheck.Content = de ? "Auf 500 × 500 zuschneiden" : "Crop to 500 × 500";
        SetTextBlock("FormatHeader", de ? "Ausgabeformat" : "Output format");
        SetTextBlock("QualityHeader", de ? "Kodierungsqualität" : "Encoding quality");
        SetTextBlock("LanguageHeader", de ? "App-Sprache" : "App language");
        SetTextBlock("ThemeHeader", de ? "App-Design" : "App theme");
        FfmpegPathBox.PlaceholderText = de ? "ffmpeg.exe oder vollständiger Pfad" : "ffmpeg.exe or full path";
        var formatCombo = FindTaggedListView(this.Content as DependencyObject, "FormatCombo"); if (formatCombo is not null && formatCombo.Items.Count >= 8) { ((ListViewItem)formatCombo.Items[0]).Content = de ? "MP3 — komprimiert" : "MP3 — compressed"; ((ListViewItem)formatCombo.Items[1]).Content = de ? "WAV — verlustfrei" : "WAV — PCM lossless"; ((ListViewItem)formatCombo.Items[2]).Content = de ? "FLAC — verlustfrei" : "FLAC — lossless"; ((ListViewItem)formatCombo.Items[3]).Content = de ? "AAC — komprimiert" : "AAC — compressed"; ((ListViewItem)formatCombo.Items[4]).Content = de ? "M4A — AAC-Container" : "M4A — AAC container"; ((ListViewItem)formatCombo.Items[5]).Content = de ? "OGG — Vorbis" : "OGG — Vorbis"; ((ListViewItem)formatCombo.Items[6]).Content = de ? "OPUS — effizient" : "OPUS — efficient"; }
        var qualityCombo = FindTaggedListView(this.Content as DependencyObject, "QualityCombo"); if (qualityCombo is not null && qualityCombo.Items.Count >= 3) { ((ListViewItem)qualityCombo.Items[0]).Content = de ? "Kleine Datei" : "Small file"; ((ListViewItem)qualityCombo.Items[1]).Content = de ? "Hohe Qualität" : "High quality"; ((ListViewItem)qualityCombo.Items[2]).Content = de ? "Verlustfrei (wenn unterstützt)" : "Lossless (when supported)"; }
        SetTextBlock("SaveSettingsLabel", de ? "Einstellungen speichern" : "Save settings");
        _changingLanguage = false;
    }


}

public sealed class AudioEntry(string path)
{
    public string Path { get; } = path;
    public string Name => System.IO.Path.GetFileName(Path);
    public string Format => System.IO.Path.GetExtension(Path).TrimStart('.').ToUpperInvariant();
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public string AlbumArtist { get; set; } = "";
    public string Genre { get; set; } = "";
    public uint Year { get; set; }
    public uint Track { get; set; }
    public uint Disc { get; set; }
    public TimeSpan Duration { get; set; }
    public byte[]? Cover { get; set; }
}
public sealed class AppSettings { public string? Language { get; set; } = "auto"; public string? Theme { get; set; } = "default"; public string? FfmpegPath { get; set; } }
public sealed class ProjectDocument { public string Name { get; set; } = "New project"; public List<string> Files { get; set; } = new(); public DateTimeOffset Updated { get; set; } = DateTimeOffset.Now; }
