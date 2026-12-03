using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using SkiaSharp;

namespace PhotoViewer.Gui;

public partial class MainWindow : Window
{
    private readonly string _statePath;
    private readonly AppState _state;
    private readonly List<(Photo Photo, CheckBox Check, TextBox XBox, TextBox YBox)> _collageRows = new();
    private string _collageSignature = "";
    private SKBitmap? _currentSkBitmap;
    private WriteableBitmap? _currentBitmap;
    private bool _isUpdatingUi;

    private static readonly IBrush NormalStatusBrush = new SolidColorBrush(Color.Parse("#525252"));
    private static readonly IBrush ErrorStatusBrush = new SolidColorBrush(Color.Parse("#DC2626"));

    public MainWindow() : this("state.json")
    {
    }

    public MainWindow(string statePath)
    {
        _statePath = statePath;
        bool stateExisted = File.Exists(_statePath);
        _state = AppState.LoadFromFile(_statePath);
        if (!stateExisted && _state.Photos.Count == 0)
            TryLoadInitialSample();

        InitializeComponent();

        Closing += (_, _) =>
        {
            try
            {
                _state.SaveToFile(_statePath);
            }
            catch
            {
                // Не блокируем закрытие окна при ошибке записи состояния.
            }

            _currentBitmap?.Dispose();
            _currentSkBitmap?.Dispose();
        };

        string startStatus = stateExisted
            ? $"Загружено состояние из '{_statePath}' (фото: {_state.Photos.Count})"
            : _state.Photos.Count > 0
                ? "Открыто тестовое изображение mountain_lake.jpg"
                : "Новое состояние приложения";

        RefreshView(startStatus);
    }

    private void TryLoadInitialSample()
    {
        string[] candidates =
        {
            Path.Combine(AppContext.BaseDirectory, "тестовые_фото", "mountain_lake.jpg"),
            Path.Combine("тестовые_фото", "mountain_lake.jpg"),
            Path.Combine("PhotoViewer.Gui", "тестовые_фото", "mountain_lake.jpg")
        };

        foreach (string path in candidates)
        {
            if (!File.Exists(path))
                continue;

            _state.Photos.Add(PhotoRasterService.OpenRealPhoto(Path.GetFullPath(path)));
            _state.CurrentIndex = 0;
            return;
        }
    }

    private void RefreshView(string? statusMessage = null, bool isError = false)
    {
        _isUpdatingUi = true;
        try
        {
            var photo = _state.GetCurrentPhoto();

            PhotosComboBox.ItemsSource = _state.Photos
                .Select((p, i) => $"{i + 1}. {Path.GetFileName(p.FilePath)} ({p.Width}x{p.Height})")
                .ToList();
            PhotosComboBox.SelectedIndex = photo != null ? _state.CurrentIndex : -1;

            RebuildCollagePanelIfNeeded();

            if (photo == null)
            {
                _currentSkBitmap?.Dispose();
                _currentSkBitmap = null;
                _currentBitmap?.Dispose();
                _currentBitmap = null;
                PreviewImage.Source = null;
                EmptyHintTextBlock.IsVisible = true;
                SampleColorDot.IsVisible = false;
                ChangesListBox.ItemsSource = Array.Empty<string>();
                UndoButton.IsEnabled = false;
                ExportButton.IsEnabled = false;
                ClosePhotoButton.IsEnabled = false;
                CollageButton.IsEnabled = false;
            }
            else
            {
                EmptyHintTextBlock.IsVisible = false;
                UndoButton.IsEnabled = photo.History.Count > 0;
                ExportButton.IsEnabled = true;
                ClosePhotoButton.IsEnabled = true;
                CollageButton.IsEnabled = true;

                var historyItems = new List<string>();
                foreach (var item in photo.CollageItems)
                    historyItems.Add($"[Коллаж] {Path.GetFileName(item.PhotoPath)} ({item.Width}x{item.Height}) в ({item.X}, {item.Y})");
                foreach (var label in photo.Labels)
                    historyItems.Add($"[Надпись] \"{label.Text}\" в ({label.X}, {label.Y}), {label.Color}");
                foreach (var change in photo.Changes)
                    historyItems.Add($"- {change}");
                ChangesListBox.ItemsSource = historyItems;

                var newSkBitmap = PhotoRasterService.RenderBitmap(photo, _state.Photos);
                var newBitmap = PhotoRasterService.ToAvaloniaBitmap(newSkBitmap);
                PreviewImage.Source = newBitmap;
                _currentBitmap?.Dispose();
                _currentBitmap = newBitmap;
                _currentSkBitmap?.Dispose();
                _currentSkBitmap = newSkBitmap;

                CropWidthBox.Text = photo.Width.ToString();
                CropHeightBox.Text = photo.Height.ToString();
            }

            if (statusMessage != null)
                SetStatus(statusMessage, isError);
            else if (photo != null)
                SetStatus($"Фото: {photo.FilePath} ({photo.Width}x{photo.Height}), шагов в истории: {photo.History.Count}", isError: false);
            else
                SetStatus("Нет открытых фотографий", isError: false);
        }
        finally
        {
            _isUpdatingUi = false;
        }
    }

    private void RebuildCollagePanelIfNeeded()
    {
        string sig = string.Join("|", _state.Photos.Select((p, i) => $"{i}:{p.FilePath}:{p.Width}x{p.Height}"));
        if (sig == _collageSignature)
            return;

        _collageSignature = sig;
        _collageRows.Clear();
        CollageItemsPanel.Children.Clear();

        if (_state.Photos.Count == 0)
        {
            CollageWidthBox.Text = "800";
            CollageHeightBox.Text = "600";
            return;
        }

        CollageWidthBox.Text = Math.Max(1, _state.Photos.Sum(p => p.Width)).ToString();
        CollageHeightBox.Text = Math.Max(1, _state.Photos.Max(p => p.Height)).ToString();

        int nextX = 0;
        for (int i = 0; i < _state.Photos.Count; i++)
        {
            var item = _state.Photos[i];
            var check = new CheckBox
            {
                IsChecked = true,
                Width = 140,
                VerticalAlignment = VerticalAlignment.Center,
                Content = new TextBlock
                {
                    Text = $"#{i + 1} {Path.GetFileName(item.FilePath)}",
                    FontSize = 12,
                    TextTrimming = TextTrimming.CharacterEllipsis
                }
            };
            var xBox = new TextBox { Text = nextX.ToString(), Width = 48, FontSize = 12 };
            var yBox = new TextBox { Text = "0", Width = 48, FontSize = 12 };
            nextX += item.Width;

            CollageItemsPanel.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                Children = { check, xBox, yBox }
            });
            _collageRows.Add((item, check, xBox, yBox));
        }
    }

    private void SetStatus(string message, bool isError)
    {
        StatusTextBlock.Text = message;
        StatusTextBlock.Foreground = isError ? ErrorStatusBrush : NormalStatusBrush;
    }

    private Photo RequirePhoto() =>
        _state.GetCurrentPhoto() ?? throw new InvalidOperationException("Сначала откройте фото");

    private void Execute(Func<string> action)
    {
        try
        {
            RefreshView(action(), isError: false);
        }
        catch (Exception ex)
        {
            SetStatus($"Ошибка: {ex.Message}", isError: true);
        }
    }

    private async void OnOpenClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Открыть фотографии",
                AllowMultiple = true,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("Изображения")
                    {
                        Patterns = new[] { "*.jpg", "*.jpeg", "*.png", "*.bmp", "*.gif", "*.webp" }
                    }
                }
            });

            int opened = 0;
            foreach (var file in files)
            {
                string? path = file.TryGetLocalPath();
                if (string.IsNullOrWhiteSpace(path))
                    continue;

                _state.Photos.Add(PhotoRasterService.OpenRealPhoto(path));
                _state.CurrentIndex = _state.Photos.Count - 1;
                opened++;
            }

            if (opened > 0)
                RefreshView($"Открыто фото: {opened}");
        }
        catch (Exception ex)
        {
            SetStatus($"Ошибка: {ex.Message}", isError: true);
        }
    }

    private async void OnExportClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var photo = RequirePhoto();
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Сохранить файл",
                SuggestedFileName = Path.GetFileNameWithoutExtension(photo.FilePath) + "_edited.png",
                DefaultExtension = "png",
                FileTypeChoices = new[]
                {
                    new FilePickerFileType("PNG") { Patterns = new[] { "*.png" } },
                    new FilePickerFileType("JPEG") { Patterns = new[] { "*.jpg", "*.jpeg" } },
                    new FilePickerFileType("WebP") { Patterns = new[] { "*.webp" } }
                }
            });

            string? path = file?.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path))
                return;

            PhotoRasterService.SaveToImageFile(photo, path, _state.Photos);
            SetStatus($"Сохранено в '{path}'", isError: false);
        }
        catch (Exception ex)
        {
            SetStatus($"Ошибка: {ex.Message}", isError: true);
        }
    }

    private void OnSaveSessionClick(object? sender, RoutedEventArgs e) =>
        Execute(() => { _state.SaveToFile(_statePath); return $"Сессия сохранена в '{_statePath}'"; });

    private void OnUndoClick(object? sender, RoutedEventArgs e) =>
        Execute(() => { PhotoEditor.Undo(RequirePhoto()); return "Последнее изменение отменено"; });

    private void OnClosePhotoClick(object? sender, RoutedEventArgs e) =>
        Execute(() => { _state.CloseCurrentPhoto(); return "Текущее фото закрыто"; });

    private void OnPhotoSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingUi)
            return;

        int idx = PhotosComboBox.SelectedIndex;
        if (idx >= 0 && idx < _state.Photos.Count)
        {
            _state.CurrentIndex = idx;
            RefreshView();
        }
    }

    private void OnRotateLeftClick(object? sender, RoutedEventArgs e) =>
        Execute(() => { PhotoEditor.Rotate(RequirePhoto(), clockwise: false); return "Поворот на 90° влево"; });

    private void OnRotateRightClick(object? sender, RoutedEventArgs e) =>
        Execute(() => { PhotoEditor.Rotate(RequirePhoto(), clockwise: true); return "Поворот на 90° вправо"; });

    private void OnCropClick(object? sender, RoutedEventArgs e) =>
        Execute(() =>
        {
            int x = ParseInt(CropXBox, "X");
            int y = ParseInt(CropYBox, "Y");
            int w = ParseInt(CropWidthBox, "Ширина");
            int h = ParseInt(CropHeightBox, "Высота");
            PhotoEditor.Crop(RequirePhoto(), x, y, w, h);
            CropXBox.Text = "0";
            CropYBox.Text = "0";
            return $"Обрезано до {w}x{h}";
        });

    private void OnApplyBrightnessClick(object? sender, RoutedEventArgs e) =>
        Execute(() =>
        {
            int delta = ParseInt(BrightnessBox, "Яркость");
            PhotoEditor.AdjustBrightness(RequirePhoto(), delta);
            return $"Яркость изменена на {delta}";
        });

    private void OnAdjustColorsClick(object? sender, RoutedEventArgs e) =>
        Execute(() =>
        {
            int dr = ParseInt(DeltaRBox, "dR");
            int dg = ParseInt(DeltaGBox, "dG");
            int db = ParseInt(DeltaBBox, "dB");
            PhotoEditor.AdjustColors(RequirePhoto(), dr, dg, db);
            return $"Сдвиг RGB ({dr}, {dg}, {db})";
        });

    private void OnInvertClick(object? sender, RoutedEventArgs e) =>
        Execute(() => { PhotoEditor.InvertColors(RequirePhoto()); return "Инверсия цветов применена"; });

    private void OnGrayscaleClick(object? sender, RoutedEventArgs e) =>
        Execute(() => { PhotoEditor.ApplyGrayscale(RequirePhoto()); return "Применены оттенки серого"; });

    private void OnSetPixelClick(object? sender, RoutedEventArgs e) =>
        Execute(() =>
        {
            int x = ParseInt(PointXBox, "X");
            int y = ParseInt(PointYBox, "Y");
            var color = ParseColor();
            PhotoEditor.SetPixel(RequirePhoto(), x, y, color);
            return $"Пиксель ({x}, {y}) изменён на {color}";
        });

    private void OnAddTextClick(object? sender, RoutedEventArgs e) =>
        Execute(() =>
        {
            string text = LabelTextBox.Text ?? "";
            int x = ParseInt(PointXBox, "X");
            int y = ParseInt(PointYBox, "Y");
            var color = ParseColor();
            PhotoEditor.AddText(RequirePhoto(), text, x, y, color);
            return $"Добавлена надпись \"{text}\" в ({x}, {y})";
        });

    private void OnCreateCollageClick(object? sender, RoutedEventArgs e) =>
        Execute(() =>
        {
            if (_state.Photos.Count == 0)
                throw new InvalidOperationException("Нет фотографий для коллажа");

            int width = ParseInt(CollageWidthBox, "Ширина");
            int height = ParseInt(CollageHeightBox, "Высота");

            var items = new List<(Photo Photo, int X, int Y)>();
            foreach (var row in _collageRows)
            {
                if (row.Check.IsChecked != true)
                    continue;

                items.Add((row.Photo, ParseInt(row.XBox, "X"), ParseInt(row.YBox, "Y")));
            }

            if (items.Count == 0)
                throw new InvalidOperationException("Выберите хотя бы одно фото");

            string collageName = NextCollageName();
            var collage = PhotoEditor.CreateCollage(collageName, width, height, Pixel.Black, items);
            _state.Photos.Add(collage);
            _state.CurrentIndex = _state.Photos.Count - 1;
            return $"Создан коллаж {collage.Width}x{collage.Height}";
        });

    private string NextCollageName()
    {
        int n = 1;
        while (_state.Photos.Any(p => p.FilePath == $"collage_{n}.png"))
            n++;
        return $"collage_{n}.png";
    }

    private void OnPreviewPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_currentSkBitmap == null || PreviewImage.Bounds.Width <= 0 || PreviewImage.Bounds.Height <= 0)
            return;

        Point pos = e.GetPosition(PreviewImage);
        double imgW = _currentSkBitmap.Width;
        double imgH = _currentSkBitmap.Height;
        double ctrlW = PreviewImage.Bounds.Width;
        double ctrlH = PreviewImage.Bounds.Height;

        double scale = Math.Min(ctrlW / imgW, ctrlH / imgH);
        double offsetX = (ctrlW - imgW * scale) / 2.0;
        double offsetY = (ctrlH - imgH * scale) / 2.0;

        int px = (int)((pos.X - offsetX) / scale);
        int py = (int)((pos.Y - offsetY) / scale);
        if (px < 0 || px >= _currentSkBitmap.Width || py < 0 || py >= _currentSkBitmap.Height)
            return;

        PointXBox.Text = px.ToString();
        PointYBox.Text = py.ToString();
        CropXBox.Text = px.ToString();
        CropYBox.Text = py.ToString();
        CropWidthBox.Text = Math.Max(1, _currentSkBitmap.Width - px).ToString();
        CropHeightBox.Text = Math.Max(1, _currentSkBitmap.Height - py).ToString();

        Pixel color = PhotoRasterService.ReadPixel(_currentSkBitmap, px, py);
        SampleColorDot.Background = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B));
        SampleColorDot.IsVisible = true;
        SetStatus($"Координаты ({px}, {py}), цвет: {color}", isError: false);
    }

    private static int ParseInt(TextBox box, string fieldName)
    {
        if (!int.TryParse(box.Text?.Trim(), out int value))
            throw new FormatException($"Поле «{fieldName}» должно быть целым числом");
        return value;
    }

    private Pixel ParseColor() =>
        Pixel.FromRgb(ParseInt(ColorRBox, "R"), ParseInt(ColorGBox, "G"), ParseInt(ColorBBox, "B"));
}
