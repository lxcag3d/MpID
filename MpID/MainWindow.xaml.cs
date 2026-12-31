using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Media;
using System.Collections.ObjectModel;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;
using TagLib;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace MpID;

public sealed partial class MainWindow : Window
{
    private readonly ObservableCollection<AudioEntry> _files = new();
    private byte[]? _coverBytes;

    public MainWindow()
    {
        InitializeComponent();
        FilesList.ItemsSource = _files;
        SystemBackdrop = new MicaBackdrop();
        try { AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico")); } catch { }
    }

    private async void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        picker.FileTypeFilter.Add(".mp3");
        var selected = await picker.PickMultipleFilesAsync();
        foreach (var file in selected) AddFile(file.Path);
    }

    private void AddFile(string path)
    {
        if (!System.IO.Path.GetExtension(path).Equals(".mp3", StringComparison.OrdinalIgnoreCase) ||
            _files.Any(x => x.Path.Equals(path, StringComparison.OrdinalIgnoreCase))) return;

        var entry = new AudioEntry(path);
        try
        {
            using var audio = TagLib.File.Create(path);
            entry.Title = audio.Tag.Title ?? "";
            entry.Artist = audio.Tag.Performers.FirstOrDefault() ?? "";
            entry.Album = audio.Tag.Album ?? "";
            if (audio.Tag.Pictures.Length > 0 && _coverBytes is null)
                _coverBytes = audio.Tag.Pictures[0].Data.Data;
        }
        catch (Exception ex) { StatusText.Text = $"Metadaten konnten nicht gelesen werden: {ex.Message}"; }

        if (string.IsNullOrWhiteSpace(entry.Title) || string.IsNullOrWhiteSpace(entry.Artist))
        {
            var parsed = ParseName(System.IO.Path.GetFileNameWithoutExtension(path));
            if (string.IsNullOrWhiteSpace(entry.Title)) entry.Title = parsed.Title;
            if (string.IsNullOrWhiteSpace(entry.Artist)) entry.Artist = parsed.Artist;
        }

        _files.Add(entry);
        FilesList.SelectedItem = entry;
        UpdateCount();
        if (_coverBytes is not null) _ = ShowCoverAsync(_coverBytes);
    }

    private static (string Artist, string Title) ParseName(string name)
    {
        name = System.Text.RegularExpressions.Regex.Replace(name, @"^\s*\d{1,3}\s*(?:[-._)]\s*)", "");
        var separator = name.IndexOf(" - ", StringComparison.Ordinal);
        return separator >= 0 ? (name[..separator].Trim(), name[(separator + 3)..].Trim()) : ("", name.Trim());
    }

    private void FilesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var selected = FilesList.SelectedItems.Cast<AudioEntry>().ToList();
        if (selected.Count == 1)
        {
            var item = selected[0];
            TitleBox.Text = item.Title;
            ArtistBox.Text = item.Artist;
            AlbumBox.Text = item.Album;
            try
            {
                using var f = TagLib.File.Create(item.Path);
                if (f.Tag.Pictures.Length > 0)
                {
                    _coverBytes = f.Tag.Pictures[0].Data.Data;
                    _ = ShowCoverAsync(_coverBytes);
                }
                else { _coverBytes = null; CoverPreview.Source = null; }
            }
            catch { }
        }
        else if (selected.Count > 1)
        {
            TitleBox.Text = "";
            StatusText.Text = $"{selected.Count} Dateien ausgewählt – Titel bleiben individuell.";
        }
    }

    private async void ChooseCover_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        foreach (var ext in new[] { ".jpg", ".jpeg", ".png", ".webp" }) picker.FileTypeFilter.Add(ext);
        var file = await picker.PickSingleFileAsync();
        if (file is null) return;
        _coverBytes = await System.IO.File.ReadAllBytesAsync(file.Path);
        await ShowCoverAsync(_coverBytes);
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
        catch { StatusText.Text = "Das Coverbild konnte nicht angezeigt werden."; }
    }

    private void ParseFilename_Click(object sender, RoutedEventArgs e)
    {
        var selected = SelectedOrAll();
        foreach (var file in selected)
        {
            var parsed = ParseName(System.IO.Path.GetFileNameWithoutExtension(file.Path));
            if (string.IsNullOrWhiteSpace(file.Title)) file.Title = parsed.Title;
            if (string.IsNullOrWhiteSpace(file.Artist)) file.Artist = parsed.Artist;
        }
        if (selected.Count == 1)
        {
            TitleBox.Text = selected[0].Title;
            ArtistBox.Text = selected[0].Artist;
        }
        StatusText.Text = $"Dateinamen für {selected.Count} Datei(en) ausgewertet.";
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        var selected = FilesList.SelectedItems.Cast<AudioEntry>().ToList();
        var targets = selected.Count > 0 ? selected : _files.ToList();
        if (targets.Count == 0) { StatusText.Text = "Bitte zuerst MP3-Dateien hinzufügen."; return; }

        var applyCommon = ApplyAllCheck.IsChecked == true;
        var single = selected.Count == 1;
        var title = TitleBox.Text?.Trim() ?? "";
        var artist = ArtistBox.Text?.Trim() ?? "";
        var album = AlbumBox.Text?.Trim() ?? "";
        var cover = _coverBytes;

        try
        {
            SaveProgress.Value = 0;
            if (cover is not null && OptimizeCheck.IsChecked == true)
                cover = await OptimizeCoverAsync(cover);

            for (var i = 0; i < targets.Count; i++)
            {
                var item = targets[i];
                var writeTitle = single && !string.IsNullOrWhiteSpace(title);
                var writeArtist = !string.IsNullOrWhiteSpace(artist) && (single || applyCommon);
                var writeAlbum = !string.IsNullOrWhiteSpace(album) && (single || applyCommon);
                await Task.Run(() =>
                {
                    using var audio = TagLib.File.Create(item.Path);
                    if (writeTitle) audio.Tag.Title = title;
                    if (writeArtist) audio.Tag.Performers = new[] { artist };
                    if (writeAlbum) audio.Tag.Album = album;
                    if (cover is not null && (single || applyCommon))
                        audio.Tag.Pictures = new IPicture[] { new Picture(new ByteVector(cover)) { Type = PictureType.FrontCover, MimeType = "image/jpeg", Description = "Front cover" } };
                    audio.Save();
                });

                if (writeTitle) item.Title = title;
                if (writeArtist) item.Artist = artist;
                if (writeAlbum) item.Album = album;
                SaveProgress.Value = (i + 1) * 100.0 / targets.Count;
                StatusText.Text = $"Speichere {i + 1} von {targets.Count}…";
            }
            StatusText.Text = $"Fertig – {targets.Count} Datei(en) gespeichert.";
        }
        catch (Exception ex) { StatusText.Text = "Fehler beim Speichern: " + ex.Message; }
    }

    private static async Task<byte[]> OptimizeCoverAsync(byte[] bytes)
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
        encoder.SetPixelData(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Ignore,
            500,
            500,
            decoder.DpiX,
            decoder.DpiY,
            pixels.DetachPixelData());
        await encoder.FlushAsync();

        var result = new byte[output.Size];
        output.Seek(0);
        using var reader = new DataReader(output);
        await reader.LoadAsync((uint)output.Size);
        reader.ReadBytes(result);
        return result;
    }

    private List<AudioEntry> SelectedOrAll() =>
        FilesList.SelectedItems.Count > 0 ? FilesList.SelectedItems.Cast<AudioEntry>().ToList() : _files.ToList();

    private void UpdateCount() => FileCountText.Text = _files.Count.ToString();

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        _files.Clear();
        _coverBytes = null;
        CoverPreview.Source = null;
        TitleBox.Text = ArtistBox.Text = AlbumBox.Text = "";
        UpdateCount();
        StatusText.Text = "Liste geleert.";
    }

    private void FilesList_DragOver(object sender, DragEventArgs e) =>
        e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;

    private async void FilesList_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems)) return;
        var items = await e.DataView.GetStorageItemsAsync();
        foreach (var item in items)
            if (item is StorageFile file) AddFile(file.Path);
    }

    private void Cover_DragOver(object sender, DragEventArgs e) =>
        e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy;

    private async void Cover_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems)) return;
        var items = await e.DataView.GetStorageItemsAsync();
        var file = items.OfType<StorageFile>().FirstOrDefault(f =>
            new[] { ".jpg", ".jpeg", ".png", ".webp" }.Contains(System.IO.Path.GetExtension(f.Path).ToLowerInvariant()));
        if (file is null) return;
        _coverBytes = await System.IO.File.ReadAllBytesAsync(file.Path);
        await ShowCoverAsync(_coverBytes);
        StatusText.Text = "Cover-Bild geladen.";
    }
}

public sealed class AudioEntry(string path)
{
    public string Path { get; } = path;
    public string Name => System.IO.Path.GetFileName(Path);
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
}
