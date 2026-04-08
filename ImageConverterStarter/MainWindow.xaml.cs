using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImageMagick;
using Microsoft.Win32;
using PdfiumViewer.Core;
using PdfiumViewer.Enums;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Bmp;
using SixLabors.ImageSharp.Formats.Gif;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.Formats.Tiff;
using SixLabors.ImageSharp.Formats.Webp;
using Drawing = System.Drawing;
using DrawingImaging = System.Drawing.Imaging;

namespace ImageConverterStarter;

public partial class MainWindow : Window
{
    private const int PdfPreviewDpi = 110;
    private const int PdfExportDpi = 144;
    private const int PdfPreviewMaxDimension = 1800;
    private static readonly string[] AvifExtensions = [".avif"];
    private const double PreviewZoomStep = 1.2;
    private const double PreviewMinZoom = 0.1;
    private const double PreviewMaxZoom = 8.0;
    private string? _selectedFilePath;
    private LoadedContentKind _loadedContentKind;
    private int _pdfPageCount;
    private int _currentPdfPageNumber;
    private readonly List<ImageTrayItem> _imageTrayItems = [];
    private int _selectedImageTrayIndex = -1;
    private bool _previewIsFitMode = true;
    private bool _isPanningPreview;
    private double _previewBaseScale = 1.0;
    private double _previewUserZoom = 1.0;
    private double _previewPanX;
    private double _previewPanY;
    private Point _previewPanStartPoint;
    private double _previewPanStartX;
    private double _previewPanStartY;

    public MainWindow()
    {
        InitializeComponent();
        UpdatePdfControls();
    }

    private enum LoadedContentKind
    {
        None,
        Image,
        Pdf
    }

    private sealed class ImageTrayItem
    {
        public required string FilePath { get; init; }
        public required string DisplayName { get; init; }
        public required BitmapSource PreviewSource { get; init; }
    }

    private void OpenImageButton_OnClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open File",
            Filter = "Supported Files|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.tif;*.tiff;*.webp;*.avif;*.pdf|All Files|*.*",
            Multiselect = true
        };

        if (dialog.ShowDialog(this) == true)
        {
            LoadFiles(dialog.FileNames);
        }
    }

    private void PreviewPdfPageButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_loadedContentKind != LoadedContentKind.Pdf || string.IsNullOrWhiteSpace(_selectedFilePath))
        {
            return;
        }

        if (!TryGetSelectedPdfPage(out var pageNumber))
        {
            return;
        }

        ShowPdfPreview(_selectedFilePath, pageNumber);
    }

    private void PreviousPdfPageButton_OnClick(object sender, RoutedEventArgs e)
    {
        NavigatePdfPage(-1);
    }

    private void NextPdfPageButton_OnClick(object sender, RoutedEventArgs e)
    {
        NavigatePdfPage(1);
    }

    private void FitPreviewButton_OnClick(object sender, RoutedEventArgs e)
    {
        SetPreviewFitMode();
    }

    private void ActualSizePreviewButton_OnClick(object sender, RoutedEventArgs e)
    {
        SetPreviewZoom(1.0, resetPan: true, fitMode: false);
    }

    private void ZoomOutPreviewButton_OnClick(object sender, RoutedEventArgs e)
    {
        AdjustPreviewZoom(1 / PreviewZoomStep);
    }

    private void ZoomInPreviewButton_OnClick(object sender, RoutedEventArgs e)
    {
        AdjustPreviewZoom(PreviewZoomStep);
    }

    private void PreviewViewport_OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_previewIsFitMode)
        {
            SetPreviewFitMode();
        }
    }

    private void PreviewViewport_OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (PreviewImage.Source is not BitmapSource)
        {
            return;
        }

        var factor = e.Delta > 0 ? PreviewZoomStep : 1 / PreviewZoomStep;
        ZoomPreviewAt(e.GetPosition(PreviewViewport), factor);
        e.Handled = true;
    }

    private void PreviewViewport_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!CanPanPreview())
        {
            return;
        }

        _isPanningPreview = true;
        _previewPanStartPoint = e.GetPosition(PreviewViewport);
        _previewPanStartX = _previewPanX;
        _previewPanStartY = _previewPanY;
        PreviewViewport.CaptureMouse();
        PreviewViewport.Cursor = Cursors.SizeAll;
    }

    private void PreviewViewport_OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isPanningPreview)
        {
            return;
        }

        var currentPoint = e.GetPosition(PreviewViewport);
        _previewPanX = _previewPanStartX + (currentPoint.X - _previewPanStartPoint.X);
        _previewPanY = _previewPanStartY + (currentPoint.Y - _previewPanStartPoint.Y);
        ApplyPreviewTransform();
    }

    private void PreviewViewport_OnMouseLeftButtonUp(object sender, MouseEventArgs e)
    {
        if (!_isPanningPreview)
        {
            return;
        }

        _isPanningPreview = false;
        PreviewViewport.ReleaseMouseCapture();
        PreviewViewport.Cursor = CanPanPreview() ? Cursors.SizeAll : Cursors.Arrow;
    }

    private void ConvertButton_OnClick(object sender, RoutedEventArgs e)
    {
        var selectedFormat = (OutputFormatComboBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Content?.ToString() ?? "PNG";

        if (string.IsNullOrWhiteSpace(_selectedFilePath))
        {
            MessageBox.Show(this, "Pick or drop a file first so we have something to convert.", "No File Selected");
            return;
        }

        if (_loadedContentKind == LoadedContentKind.None)
        {
            MessageBox.Show(this, "The current file did not finish loading, so there is nothing ready to convert yet.", "File Not Ready");
            return;
        }

        if (!TryResolveOutputFormat(selectedFormat, out var encoder, out var defaultExtension))
        {
            MessageBox.Show(this, $"{selectedFormat} export is not wired yet in the current build.", "Format Not Yet Supported");
            return;
        }

        var suggestedPath = Path.ChangeExtension(_selectedFilePath, defaultExtension);
        var dialog = new SaveFileDialog
        {
            Title = $"Save as {selectedFormat}",
            Filter = CreateSaveFilter(selectedFormat, defaultExtension),
            DefaultExt = $".{defaultExtension}",
            AddExtension = true,
            FileName = Path.GetFileName(suggestedPath),
            InitialDirectory = Path.GetDirectoryName(suggestedPath)
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            if (_loadedContentKind == LoadedContentKind.Pdf)
            {
                if (!TryGetSelectedPdfPage(out var pageNumber))
                {
                    return;
                }

                ConvertPdfPage(_selectedFilePath, dialog.FileName, pageNumber, selectedFormat, encoder);
            }
            else
            {
                ConvertImageFile(_selectedFilePath, dialog.FileName, selectedFormat, encoder);
            }

            StatusText.Text = "Conversion complete";
            StatusText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(65, 96, 69));

            MessageBox.Show(this, $"Saved converted output to:\n{dialog.FileName}", "Conversion Complete");
        }
        catch (Exception ex)
        {
            StatusText.Text = "Conversion failed";
            StatusText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(140, 54, 54));

            MessageBox.Show(this, $"The file could not be converted.\n\n{ex.Message}", "Conversion Failed");
        }
    }

    private void DropZone_OnDragEnter(object sender, DragEventArgs e)
    {
        e.Effects = HasFileDrop(e) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void DropZone_OnDrop(object sender, DragEventArgs e)
    {
        if (!HasFileDrop(e))
        {
            return;
        }

        var files = (string[]?)e.Data.GetData(DataFormats.FileDrop);
        if (files is null || files.Length == 0)
        {
            return;
        }

        LoadFiles(files);
    }

    private static bool HasFileDrop(DragEventArgs e)
    {
        return e.Data.GetDataPresent(DataFormats.FileDrop);
    }

    private void LoadFiles(IReadOnlyList<string> filePaths)
    {
        if (filePaths.Count == 0)
        {
            return;
        }

        if (filePaths.Count == 1)
        {
            LoadFile(filePaths[0]);
            return;
        }

        var supportedImages = new List<string>();
        foreach (var filePath in filePaths)
        {
            if (string.Equals(Path.GetExtension(filePath), ".pdf", StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(this, "Multi-file loading is available for images only right now. Please load PDFs one at a time.", "PDF Multi-Select Not Supported");
                return;
            }

            if (IsSupportedImagePath(filePath))
            {
                supportedImages.Add(filePath);
            }
        }

        if (supportedImages.Count == 0)
        {
            MessageBox.Show(this, "No supported image files were found in the selection.", "No Supported Images");
            return;
        }

        if (supportedImages.Count > 3)
        {
            supportedImages = supportedImages.GetRange(0, 3);
            MessageBox.Show(this, "Only the first 3 image files were loaded into the tray.", "Tray Limited To 3 Images");
        }

        LoadImageTray(supportedImages);
    }

    private void LoadFile(string filePath)
    {
        _selectedFilePath = filePath;
        SelectedFileText.Text = filePath;

        try
        {
            if (string.Equals(Path.GetExtension(filePath), ".pdf", StringComparison.OrdinalIgnoreCase))
            {
                ClearImageTray();
                LoadPdf(filePath);
                return;
            }

            LoadImageTray([filePath]);
        }
        catch (Exception ex)
        {
            ResetLoadedState(filePath);
            MessageBox.Show(this, $"The file could not be opened.\n\n{ex.Message}", "Open Failed");
        }
    }

    private void LoadImageTray(IReadOnlyList<string> filePaths)
    {
        _loadedContentKind = LoadedContentKind.Image;
        _pdfPageCount = 0;
        _currentPdfPageNumber = 0;
        _imageTrayItems.Clear();
        _selectedImageTrayIndex = -1;
        UpdatePdfControls();

        foreach (var filePath in filePaths)
        {
            try
            {
                var previewSource = LoadBitmapSourceFromImageFile(filePath);
                _imageTrayItems.Add(new ImageTrayItem
                {
                    FilePath = filePath,
                    DisplayName = Path.GetFileName(filePath),
                    PreviewSource = previewSource
                });
            }
            catch
            {
                // Skip files that fail preview loading in the tray flow.
            }
        }

        if (_imageTrayItems.Count == 0)
        {
            throw new InvalidOperationException("None of the selected image files could be loaded.");
        }

        RenderImageTray();
        SelectImageTrayItem(0);
    }

    private void LoadPdf(string filePath)
    {
        using var document = PdfDocument.Load(filePath);
        var pageCount = document.PageCount;
        if (pageCount <= 0)
        {
            throw new InvalidOperationException("This PDF did not report any readable pages.");
        }

        _loadedContentKind = LoadedContentKind.Pdf;
        _pdfPageCount = pageCount;
        _currentPdfPageNumber = 1;
        PdfPageTextBox.Text = "1";
        UpdatePdfControls();
        ShowPdfPreview(filePath, 1);
    }

    private void ShowPdfPreview(string filePath, int pageNumber)
    {
        try
        {
            using var bitmap = RenderPdfPage(filePath, pageNumber, PdfPreviewDpi, PdfPreviewMaxDimension);
            PreviewImage.Source = ConvertDrawingImageToBitmapSource(bitmap);
            PreviewImage.Visibility = Visibility.Visible;
            DropHintPanel.Visibility = Visibility.Collapsed;
            _currentPdfPageNumber = pageNumber;
            StatusText.Text = $"PDF page {pageNumber} ready";
            StatusText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(65, 96, 69));
            SetPreviewFitMode();
            UpdatePdfControls();
            PdfPageInfoText.Text = $"PDF loaded with {_pdfPageCount} page(s). Previewing page {pageNumber}.";
        }
        catch (Exception ex)
        {
            SetPreviewUnavailableState();
            PdfPageInfoText.Text = "The PDF could not be previewed in the current build.";

            MessageBox.Show(this, $"The PDF could not be previewed.\n\n{ex.Message}", "PDF Preview Failed");
        }
    }

    private void UpdatePdfControls()
    {
        var isPdf = _loadedContentKind == LoadedContentKind.Pdf;
        PdfNavigationBar.Visibility = isPdf ? Visibility.Visible : Visibility.Collapsed;
        PdfPageTextBox.IsEnabled = isPdf;
        PreviousPdfPageButton.IsEnabled = isPdf && _currentPdfPageNumber > 1;
        NextPdfPageButton.IsEnabled = isPdf && _currentPdfPageNumber < _pdfPageCount;
        PdfPageCountText.Text = isPdf ? $"/ {_pdfPageCount}" : "/ 0";

        if (isPdf && _currentPdfPageNumber > 0)
        {
            PdfPageTextBox.Text = _currentPdfPageNumber.ToString();
        }

        PdfPageInfoText.Text = isPdf
            ? $"PDF loaded with {_pdfPageCount} page(s). Use the arrows under the preview or type a page number to jump."
            : "PDF pages will appear here when a PDF is loaded.";
    }

    private bool TryGetSelectedPdfPage(out int pageNumber)
    {
        if (!int.TryParse(PdfPageTextBox.Text, out pageNumber) || pageNumber < 1 || pageNumber > _pdfPageCount)
        {
            MessageBox.Show(this, $"Enter a PDF page number between 1 and {_pdfPageCount}.", "Invalid PDF Page");
            return false;
        }

        return true;
    }

    private void ShowPreviewUnavailableMessage(string filePath)
    {
        SetPreviewUnavailableState();

        var extension = Path.GetExtension(filePath);
        MessageBox.Show(
            this,
            $"The file was selected successfully, but the preview could not be generated for {extension}.\n\nWe can broaden preview support further if needed.",
            "Preview Not Available");
    }

    private static string CreateSaveFilter(string format, string extension)
    {
        return $"{format} Image|*.{extension}|All Files|*.*";
    }

    private static bool TryResolveOutputFormat(string format, out IImageEncoder? encoder, out string extension)
    {
        switch (format.ToUpperInvariant())
        {
            case "PNG":
                encoder = new PngEncoder();
                extension = "png";
                return true;
            case "JPG":
            case "JPEG":
                encoder = new JpegEncoder
                {
                    Quality = 92
                };
                extension = "jpg";
                return true;
            case "GIF":
                encoder = new GifEncoder();
                extension = "gif";
                return true;
            case "BMP":
                encoder = new BmpEncoder();
                extension = "bmp";
                return true;
            case "TIFF":
                encoder = new TiffEncoder();
                extension = "tiff";
                return true;
            case "WEBP":
                encoder = new WebpEncoder
                {
                    Quality = 90
                };
                extension = "webp";
                return true;
            case "AVIF":
                encoder = null;
                extension = "avif";
                return true;
            default:
                encoder = null;
                extension = string.Empty;
                return false;
        }
    }

    private static void ConvertImageFile(string inputPath, string outputPath, string outputFormat, IImageEncoder? encoder)
    {
        if (IsAvifPath(inputPath) || string.Equals(outputFormat, "AVIF", StringComparison.OrdinalIgnoreCase))
        {
            ConvertWithMagickNet(inputPath, outputPath, outputFormat);
            return;
        }

        using var inputStream = File.OpenRead(inputPath);
        using var outputStream = File.Create(outputPath);
        using var image = SixLabors.ImageSharp.Image.Load(inputStream);
        image.Save(outputStream, encoder!);
    }

    private static void ConvertPdfPage(string inputPath, string outputPath, int pageNumber, string outputFormat, IImageEncoder? encoder)
    {
        using var bitmap = RenderPdfPage(inputPath, pageNumber, PdfExportDpi);
        using var stream = new MemoryStream();
        bitmap.Save(stream, DrawingImaging.ImageFormat.Png);
        stream.Position = 0;

        if (string.Equals(outputFormat, "AVIF", StringComparison.OrdinalIgnoreCase))
        {
            using var magickImage = new MagickImage(stream);
            magickImage.Format = MagickFormat.Avif;
            magickImage.Quality = 88;
            magickImage.Write(outputPath);
            return;
        }

        using var outputStream = File.Create(outputPath);
        using var image = SixLabors.ImageSharp.Image.Load(stream);
        image.Save(outputStream, encoder!);
    }

    private static Drawing.Image RenderPdfPage(string inputPath, int pageNumber, int dpi, int? maxDimension = null)
    {
        using var document = PdfDocument.Load(inputPath);
        var pageSize = document.PageSizes[pageNumber - 1];
        var width = Math.Max(1, (int)Math.Ceiling(pageSize.Width / 72d * dpi));
        var height = Math.Max(1, (int)Math.Ceiling(pageSize.Height / 72d * dpi));

        if (maxDimension is int limit && (width > limit || height > limit))
        {
            var scale = Math.Min((double)limit / width, (double)limit / height);
            width = Math.Max(1, (int)Math.Ceiling(width * scale));
            height = Math.Max(1, (int)Math.Ceiling(height * scale));
        }

        return document.Render(pageNumber - 1, width, height, dpi, dpi, PdfRenderFlags.Annotations);
    }

    private static BitmapSource ConvertDrawingImageToBitmapSource(Drawing.Image image)
    {
        using var stream = new MemoryStream();
        image.Save(stream, DrawingImaging.ImageFormat.Png);
        stream.Position = 0;

        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private static BitmapSource ConvertMagickImageToBitmapSource(MagickImage image)
    {
        using var stream = new MemoryStream();
        image.Format = MagickFormat.Png;
        image.Write(stream);
        stream.Position = 0;

        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private static void ConvertWithMagickNet(string inputPath, string outputPath, string outputFormat)
    {
        using var image = new MagickImage(inputPath);
        image.Format = ResolveMagickFormat(outputFormat);

        if (image.Format is MagickFormat.Avif or MagickFormat.Jpeg or MagickFormat.WebP)
        {
            image.Quality = 88;
        }

        image.Write(outputPath);
    }

    private static MagickFormat ResolveMagickFormat(string outputFormat)
    {
        return outputFormat.ToUpperInvariant() switch
        {
            "PNG" => MagickFormat.Png,
            "JPG" or "JPEG" => MagickFormat.Jpeg,
            "GIF" => MagickFormat.Gif,
            "BMP" => MagickFormat.Bmp,
            "TIFF" => MagickFormat.Tiff,
            "WEBP" => MagickFormat.WebP,
            "AVIF" => MagickFormat.Avif,
            _ => throw new InvalidOperationException($"Unsupported output format: {outputFormat}")
        };
    }

    private static bool IsAvifPath(string filePath)
    {
        var extension = Path.GetExtension(filePath);
        foreach (var avifExtension in AvifExtensions)
        {
            if (string.Equals(extension, avifExtension, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private void NavigatePdfPage(int offset)
    {
        if (_loadedContentKind != LoadedContentKind.Pdf || string.IsNullOrWhiteSpace(_selectedFilePath))
        {
            return;
        }

        var targetPage = Math.Max(1, Math.Min(_pdfPageCount, _currentPdfPageNumber + offset));
        if (targetPage == _currentPdfPageNumber)
        {
            return;
        }

        ShowPdfPreview(_selectedFilePath, targetPage);
    }

    private void ResetLoadedState(string? filePath = null)
    {
        _selectedFilePath = null;
        _loadedContentKind = LoadedContentKind.None;
        _pdfPageCount = 0;
        _currentPdfPageNumber = 0;
        ClearImageTray();
        SelectedFileText.Text = filePath ?? "No file selected yet.";
        PdfPageTextBox.Text = "1";
        UpdatePdfControls();
        SetPreviewUnavailableState();
    }

    private void SetPreviewUnavailableState()
    {
        PreviewImage.Source = null;
        PreviewImage.Visibility = Visibility.Collapsed;
        DropHintPanel.Visibility = Visibility.Visible;
        StatusText.Text = "Preview unavailable";
        StatusText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(140, 84, 39));
        ResetPreviewTransforms();
        UpdatePreviewZoomText();
        PreviewViewport.Cursor = Cursors.Arrow;
    }

    private void SetPreviewFitMode()
    {
        if (PreviewImage.Source is not BitmapSource || PreviewViewport.ActualWidth <= 0 || PreviewViewport.ActualHeight <= 0)
        {
            ResetPreviewTransforms();
            UpdatePreviewZoomText();
            return;
        }

        _previewIsFitMode = true;
        _previewBaseScale = GetFitScale();
        _previewUserZoom = 1.0;
        _previewPanX = 0;
        _previewPanY = 0;
        ApplyPreviewTransform();
    }

    private void AdjustPreviewZoom(double factor)
    {
        if (PreviewImage.Source is not BitmapSource)
        {
            return;
        }

        var center = new Point(PreviewViewport.ActualWidth / 2, PreviewViewport.ActualHeight / 2);
        ZoomPreviewAt(center, factor);
    }

    private void ZoomPreviewAt(Point pivot, double factor)
    {
        if (PreviewImage.Source is not BitmapSource)
        {
            return;
        }

        var currentScale = GetCurrentPreviewScale();
        if (currentScale <= 0)
        {
            return;
        }

        var newScale = Math.Clamp(currentScale * factor, PreviewMinZoom, PreviewMaxZoom);
        if (Math.Abs(newScale - currentScale) < 0.0001)
        {
            return;
        }

        _previewIsFitMode = false;
        _previewBaseScale = 1.0;
        _previewUserZoom = newScale;

        var currentLayout = GetPreviewLayout(currentScale, _previewPanX, _previewPanY);
        var imageSpaceX = (pivot.X - currentLayout.X) / currentScale;
        var imageSpaceY = (pivot.Y - currentLayout.Y) / currentScale;
        var centeredX = (PreviewViewport.ActualWidth - GetPreviewPixelWidth() * newScale) / 2;
        var centeredY = (PreviewViewport.ActualHeight - GetPreviewPixelHeight() * newScale) / 2;
        _previewPanX = pivot.X - centeredX - (imageSpaceX * newScale);
        _previewPanY = pivot.Y - centeredY - (imageSpaceY * newScale);
        ApplyPreviewTransform();
    }

    private void SetPreviewZoom(double zoom, bool resetPan, bool fitMode)
    {
        _previewIsFitMode = fitMode;
        _previewBaseScale = fitMode ? GetFitScale() : 1.0;
        _previewUserZoom = Math.Clamp(zoom, PreviewMinZoom, PreviewMaxZoom);
        if (resetPan)
        {
            _previewPanX = 0;
            _previewPanY = 0;
        }

        ApplyPreviewTransform();
    }

    private void ApplyPreviewTransform()
    {
        if (PreviewImage.Source is not BitmapSource bitmapSource || PreviewViewport.ActualWidth <= 0 || PreviewViewport.ActualHeight <= 0)
        {
            return;
        }

        var scale = GetCurrentPreviewScale();
        var previewWidth = bitmapSource.PixelWidth;
        var previewHeight = bitmapSource.PixelHeight;

        PreviewImage.Width = previewWidth;
        PreviewImage.Height = previewHeight;

        var maxPanX = Math.Max(0, (previewWidth * scale - PreviewViewport.ActualWidth) / 2);
        var maxPanY = Math.Max(0, (previewHeight * scale - PreviewViewport.ActualHeight) / 2);
        _previewPanX = Math.Clamp(_previewPanX, -maxPanX, maxPanX);
        _previewPanY = Math.Clamp(_previewPanY, -maxPanY, maxPanY);

        var layout = GetPreviewLayout(scale, _previewPanX, _previewPanY);
        System.Windows.Controls.Canvas.SetLeft(PreviewImage, layout.X);
        System.Windows.Controls.Canvas.SetTop(PreviewImage, layout.Y);
        PreviewScaleTransform.ScaleX = scale;
        PreviewScaleTransform.ScaleY = scale;
        PreviewTranslateTransform.X = 0;
        PreviewTranslateTransform.Y = 0;

        UpdatePreviewZoomText();
        PreviewViewport.Cursor = CanPanPreview() ? Cursors.SizeAll : Cursors.Arrow;
    }

    private void ResetPreviewTransforms()
    {
        _previewIsFitMode = true;
        _previewBaseScale = 1.0;
        _previewUserZoom = 1.0;
        _previewPanX = 0;
        _previewPanY = 0;
        _isPanningPreview = false;
        PreviewScaleTransform.ScaleX = 1.0;
        PreviewScaleTransform.ScaleY = 1.0;
        PreviewTranslateTransform.X = 0;
        PreviewTranslateTransform.Y = 0;
        PreviewImage.Width = 0;
        PreviewImage.Height = 0;
        System.Windows.Controls.Canvas.SetLeft(PreviewImage, 0);
        System.Windows.Controls.Canvas.SetTop(PreviewImage, 0);
    }

    private double GetFitScale()
    {
        if (PreviewImage.Source is not BitmapSource bitmapSource || PreviewViewport.ActualWidth <= 0 || PreviewViewport.ActualHeight <= 0)
        {
            return 1.0;
        }

        var scaleX = PreviewViewport.ActualWidth / bitmapSource.PixelWidth;
        var scaleY = PreviewViewport.ActualHeight / bitmapSource.PixelHeight;
        return Math.Clamp(Math.Min(scaleX, scaleY), PreviewMinZoom, PreviewMaxZoom);
    }

    private bool CanPanPreview()
    {
        if (PreviewImage.Source is not BitmapSource)
        {
            return false;
        }

        return GetCurrentPreviewScale() > GetFitScale() + 0.001;
    }

    private void UpdatePreviewZoomText()
    {
        PreviewZoomText.Text = _previewIsFitMode && Math.Abs(_previewUserZoom - 1.0) < 0.001
            ? "Fit"
            : $"{Math.Round(GetCurrentPreviewScale() * 100)}%";
    }

    private double GetCurrentPreviewScale()
    {
        return Math.Clamp(_previewBaseScale * _previewUserZoom, PreviewMinZoom, PreviewMaxZoom);
    }

    private double GetPreviewPixelWidth()
    {
        return PreviewImage.Source is BitmapSource bitmapSource ? bitmapSource.PixelWidth : 0;
    }

    private double GetPreviewPixelHeight()
    {
        return PreviewImage.Source is BitmapSource bitmapSource ? bitmapSource.PixelHeight : 0;
    }

    private Point GetPreviewLayout(double scale, double panX, double panY)
    {
        var centeredX = (PreviewViewport.ActualWidth - GetPreviewPixelWidth() * scale) / 2;
        var centeredY = (PreviewViewport.ActualHeight - GetPreviewPixelHeight() * scale) / 2;
        return new Point(centeredX + panX, centeredY + panY);
    }

    private void RenderImageTray()
    {
        ImageTrayPanel.Children.Clear();

        for (var index = 0; index < _imageTrayItems.Count; index++)
        {
            var trayItem = _imageTrayItems[index];
            var border = new Border
            {
                Width = 74,
                Height = 74,
                Margin = new Thickness(0, 0, 10, 0),
                Padding = new Thickness(3),
                CornerRadius = new CornerRadius(14),
                BorderThickness = new Thickness(index == _selectedImageTrayIndex ? 3 : 1.5),
                BorderBrush = new SolidColorBrush(index == _selectedImageTrayIndex ? System.Windows.Media.Color.FromRgb(181, 103, 58) : System.Windows.Media.Color.FromRgb(217, 201, 176)),
                Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(251, 247, 240))
            };

            var button = new Button
            {
                Tag = index,
                Padding = new Thickness(0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                ToolTip = trayItem.DisplayName,
                Cursor = Cursors.Hand,
                Content = new Image
                {
                    Source = trayItem.PreviewSource,
                    Stretch = Stretch.UniformToFill,
                    Width = 64,
                    Height = 64
                }
            };
            button.Click += ImageTrayButton_OnClick;

            border.Child = button;
            ImageTrayPanel.Children.Add(border);
        }

        SelectedFilesTitleText.Text = _imageTrayItems.Count > 0 ? "Selected Files" : "Selected Files";
    }

    private void ImageTrayButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is int index)
        {
            SelectImageTrayItem(index);
        }
    }

    private void SelectImageTrayItem(int index)
    {
        if (index < 0 || index >= _imageTrayItems.Count)
        {
            return;
        }

        _selectedImageTrayIndex = index;
        var trayItem = _imageTrayItems[index];
        _selectedFilePath = trayItem.FilePath;
        PreviewImage.Source = trayItem.PreviewSource;
        PreviewImage.Visibility = Visibility.Visible;
        DropHintPanel.Visibility = Visibility.Collapsed;
        SelectedFileText.Text = $"{trayItem.DisplayName} ({index + 1} of {_imageTrayItems.Count})";
        StatusText.Text = _imageTrayItems.Count > 1 ? $"Previewing image {index + 1}" : "Preview loaded";
        StatusText.Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(65, 96, 69));
        SetPreviewFitMode();
        RenderImageTray();
    }

    private void ClearImageTray()
    {
        _imageTrayItems.Clear();
        _selectedImageTrayIndex = -1;
        ImageTrayPanel.Children.Clear();
    }

    private static BitmapSource LoadBitmapSourceFromImageFile(string filePath)
    {
        if (IsAvifPath(filePath))
        {
            using var image = new MagickImage(filePath);
            return ConvertMagickImageToBitmapSource(image);
        }

        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(filePath);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            using var image = new MagickImage(filePath);
            return ConvertMagickImageToBitmapSource(image);
        }
    }

    private static bool IsSupportedImagePath(string filePath)
    {
        var extension = Path.GetExtension(filePath);
        return extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".gif", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".bmp", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".tif", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".tiff", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".webp", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".avif", StringComparison.OrdinalIgnoreCase);
    }
}
