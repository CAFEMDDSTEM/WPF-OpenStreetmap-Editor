using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using WPF_OpenStreetmap_Editor.Services;

namespace WPF_OpenStreetmap_Editor.Views;

public partial class ThemeEditorWindow : Window {
    private readonly ThemeDefinition _sourceTheme;
    private readonly bool _createNew;
    private readonly ObservableCollection<ThemeColorField> _colorFields = [];
    private ThemeColorField? _selectedColorField;
    private bool _updatingColorSliders;
    private bool _isDraggingHueSpectrum;
    private bool _isDraggingShadeSpectrum;
    private double _selectedHue;

    public ThemeDefinition? ResultTheme { get; private set; }

    public ThemeEditorWindow(ThemeDefinition sourceTheme, bool createNew, string defaultName) {
        InitializeComponent();
        ThemeService.ApplyWindowTheme(this);
        _sourceTheme = sourceTheme;
        _createNew = createNew;

        NameTextBox.Text = defaultName;
        AuthorTextBox.Text = sourceTheme.Author;
        BaseThemeComboBox.SelectedValue = sourceTheme.BaseTheme;
        FontFamilyComboBox.ItemsSource = Fonts.SystemFontFamilies
            .OrderBy(fontFamily => fontFamily.Source, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        FontFamilyComboBox.Text = sourceTheme.FontFamily;

        AddColorField("window", "Settings.ThemeColorWindow", sourceTheme.Colors.Window);
        AddColorField("surface", "Settings.ThemeColorSurface", sourceTheme.Colors.Surface);
        AddColorField("surfaceAlt", "Settings.ThemeColorSurfaceAlt", sourceTheme.Colors.SurfaceAlt);
        AddColorField("text", "Settings.ThemeColorText", sourceTheme.Colors.Text);
        AddColorField("mutedText", "Settings.ThemeColorMutedText", sourceTheme.Colors.MutedText);
        AddColorField("border", "Settings.ThemeColorBorder", sourceTheme.Colors.Border);
        AddColorField("accent", "Settings.ThemeColorAccent", sourceTheme.Colors.Accent);
        AddColorField("accentText", "Settings.ThemeColorAccentText", sourceTheme.Colors.AccentText);
        AddColorField("selection", "Settings.ThemeColorSelection", sourceTheme.Colors.Selection);
        AddColorField("selectionText", "Settings.ThemeColorSelectionText", sourceTheme.Colors.SelectionText);
        AddColorField("mapBackground", "Settings.ThemeColorMapBackground", sourceTheme.Colors.MapBackground);
        AddColorField("error", "Settings.ThemeColorError", sourceTheme.Colors.Error);
        ColorFieldsItemsControl.ItemsSource = _colorFields;
        LocalizationService.Instance.PropertyChanged += LocalizationService_PropertyChanged;
        Closed += (_, _) => LocalizationService.Instance.PropertyChanged -= LocalizationService_PropertyChanged;
    }

    private void LocalizationService_PropertyChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName is not ("Item[]" or nameof(LocalizationService.LanguageId))) return;
        foreach (var field in _colorFields) field.RefreshLabel();
    }

    private void Save_Click(object sender, RoutedEventArgs e) {
        var baseTheme = BaseThemeComboBox.SelectedValue as string;
        if (baseTheme is null) return;

        var fields = _colorFields.ToDictionary(field => field.Key, field => field.Value, StringComparer.Ordinal);
        var theme = new ThemeDefinition {
            SchemaVersion = _sourceTheme.SchemaVersion,
            Id = _createNew ? $"custom-{Guid.NewGuid():N}" : _sourceTheme.Id,
            Name = NameTextBox.Text.Trim(),
            Author = AuthorTextBox.Text.Trim(),
            Version = _createNew ? "1.0" : _sourceTheme.Version,
            BaseTheme = baseTheme,
            FontFamily = FontFamilyComboBox.Text.Trim(),
            BackgroundImage = _createNew ? "" : _sourceTheme.BackgroundImage,
            BackgroundImageOpacity = _sourceTheme.BackgroundImageOpacity,
            Colors = new ThemeColors {
                Window = fields["window"],
                Surface = fields["surface"],
                SurfaceAlt = fields["surfaceAlt"],
                Text = fields["text"],
                MutedText = fields["mutedText"],
                Border = fields["border"],
                Accent = fields["accent"],
                AccentText = fields["accentText"],
                Selection = fields["selection"],
                SelectionText = fields["selectionText"],
                MapBackground = fields["mapBackground"],
                Error = fields["error"]
            },
            MapStyle = _sourceTheme.MapStyle,
            IsBuiltIn = false,
            SourcePath = _createNew ? null : _sourceTheme.SourcePath,
            Icon = _sourceTheme.Icon,
            Description = _sourceTheme.Description
        };

        var validationError = ThemeCatalog.ValidateUserTheme(theme);
        if (!string.IsNullOrEmpty(validationError)) {
            MessageBox.Show(
                validationError,
                LocalizationService.Instance.GetString("Settings.ThemeSaveErrorTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        ResultTheme = theme;
        DialogResult = true;
    }

    private void ChooseColor_Click(object sender, RoutedEventArgs e) {
        if (sender is not FrameworkElement button ||
            button.DataContext is not ThemeColorField field ||
            !ThemeColorField.TryParseHexColor(field.Value, out var color)) return;

        _selectedColorField = field;
        if (TryGetHue(color, out var hue)) _selectedHue = hue;
        UpdateShadeSpectrum();
        ColorPickerPreview.Background = field.PreviewBrush;
        SetColorSliders(color);
        ColorPickerPopup.PlacementTarget = button;
        ColorPickerPopup.IsOpen = true;
    }

    private void HueSpectrumBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) {
        if (_selectedColorField is null) return;

        _isDraggingHueSpectrum = true;
        HueSpectrumBar.CaptureMouse();
        SetHueFromPosition(e.GetPosition(HueSpectrumBar).X);
        e.Handled = true;
    }

    private void HueSpectrumBar_MouseMove(object sender, MouseEventArgs e) {
        if (!_isDraggingHueSpectrum || e.LeftButton != MouseButtonState.Pressed) return;
        SetHueFromPosition(e.GetPosition(HueSpectrumBar).X);
    }

    private void HueSpectrumBar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) {
        if (!_isDraggingHueSpectrum) return;

        _isDraggingHueSpectrum = false;
        HueSpectrumBar.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void ShadeSpectrumBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) {
        if (_selectedColorField is null) return;

        _isDraggingShadeSpectrum = true;
        ShadeSpectrumBar.CaptureMouse();
        SetShadeFromPosition(e.GetPosition(ShadeSpectrumBar).X);
        e.Handled = true;
    }

    private void ShadeSpectrumBar_MouseMove(object sender, MouseEventArgs e) {
        if (!_isDraggingShadeSpectrum || e.LeftButton != MouseButtonState.Pressed) return;
        SetShadeFromPosition(e.GetPosition(ShadeSpectrumBar).X);
    }

    private void ShadeSpectrumBar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e) {
        if (!_isDraggingShadeSpectrum) return;

        _isDraggingShadeSpectrum = false;
        ShadeSpectrumBar.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void SetHueFromPosition(double x) {
        if (_selectedColorField is null || HueSpectrumBar.ActualWidth <= 0) return;

        _selectedHue = Math.Clamp(x / HueSpectrumBar.ActualWidth * 360, 0, 360);
        UpdateShadeSpectrum();
        ApplySelectedColor(ColorFromHue(_selectedHue));
    }

    private void SetShadeFromPosition(double x) {
        if (_selectedColorField is null || ShadeSpectrumBar.ActualWidth <= 0) return;

        var position = Math.Clamp(x / ShadeSpectrumBar.ActualWidth, 0, 1);
        var hueColor = ColorFromHue(_selectedHue);
        var color = position <= 0.5
            ? BlendColor(Colors.White, hueColor, position * 2)
            : BlendColor(hueColor, Colors.Black, (position - 0.5) * 2);
        ApplySelectedColor(color);
    }

    private void ApplySelectedColor(Color color) {
        if (_selectedColorField is null) return;

        _selectedColorField.Value = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        ColorPickerPreview.Background = _selectedColorField.PreviewBrush;
        SetColorSliders(color);
    }

    private void UpdateShadeSpectrum() {
        var brush = new LinearGradientBrush {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5)
        };
        brush.GradientStops.Add(new GradientStop(Colors.White, 0));
        brush.GradientStops.Add(new GradientStop(ColorFromHue(_selectedHue), 0.5));
        brush.GradientStops.Add(new GradientStop(Colors.Black, 1));
        brush.Freeze();
        ShadeSpectrumVisual.Background = brush;
    }

    private static Color BlendColor(Color first, Color second, double amount) {
        var inverse = 1 - amount;
        return Color.FromRgb(
            (byte)Math.Round(first.R * inverse + second.R * amount),
            (byte)Math.Round(first.G * inverse + second.G * amount),
            (byte)Math.Round(first.B * inverse + second.B * amount));
    }

    private static bool TryGetHue(Color color, out double hue) {
        var red = color.R / 255d;
        var green = color.G / 255d;
        var blue = color.B / 255d;
        var maximum = Math.Max(red, Math.Max(green, blue));
        var minimum = Math.Min(red, Math.Min(green, blue));
        var delta = maximum - minimum;
        hue = 0;
        if (delta == 0) return false;

        if (maximum == red) hue = 60 * (((green - blue) / delta) % 6);
        else if (maximum == green) hue = 60 * ((blue - red) / delta + 2);
        else hue = 60 * ((red - green) / delta + 4);
        if (hue < 0) hue += 360;
        return true;
    }

    private static Color ColorFromHue(double hue) {
        if (hue < 60) return Color.FromRgb(255, (byte)Math.Round(hue / 60 * 255), 0);
        if (hue < 120) return Color.FromRgb((byte)Math.Round((120 - hue) / 60 * 255), 255, 0);
        if (hue < 180) return Color.FromRgb(0, 255, (byte)Math.Round((hue - 120) / 60 * 255));
        if (hue < 240) return Color.FromRgb(0, (byte)Math.Round((240 - hue) / 60 * 255), 255);
        if (hue < 300) return Color.FromRgb((byte)Math.Round((hue - 240) / 60 * 255), 0, 255);
        if (hue < 360) return Color.FromRgb(255, 0, (byte)Math.Round((360 - hue) / 60 * 255));
        return Color.FromRgb(255, 0, 0);
    }

    private void ColorValueTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) {
        if (_updatingColorSliders || !ColorPickerPopup.IsOpen ||
            sender is not System.Windows.Controls.TextBox textBox ||
            textBox.DataContext is not ThemeColorField field ||
            !ReferenceEquals(field, _selectedColorField) ||
            !ThemeColorField.TryParseHexColor(textBox.Text, out var color)) return;

        field.Value = textBox.Text;
        if (TryGetHue(color, out var hue)) _selectedHue = hue;
        UpdateShadeSpectrum();
        ColorPickerPreview.Background = field.PreviewBrush;
        SetColorSliders(color);
    }

    private void ColorChannelSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) {
        if (_updatingColorSliders || _selectedColorField is null) return;

        var color = Color.FromRgb(
            (byte)Math.Round(RedSlider.Value),
            (byte)Math.Round(GreenSlider.Value),
            (byte)Math.Round(BlueSlider.Value));
        if (TryGetHue(color, out var hue)) _selectedHue = hue;
        UpdateShadeSpectrum();
        _selectedColorField.Value = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        ColorPickerPreview.Background = _selectedColorField.PreviewBrush;
        RedValueTextBlock.Text = color.R.ToString(CultureInfo.CurrentCulture);
        GreenValueTextBlock.Text = color.G.ToString(CultureInfo.CurrentCulture);
        BlueValueTextBlock.Text = color.B.ToString(CultureInfo.CurrentCulture);
    }

    private void SetColorSliders(Color color) {
        _updatingColorSliders = true;
        try {
            RedSlider.Value = color.R;
            GreenSlider.Value = color.G;
            BlueSlider.Value = color.B;
            RedValueTextBlock.Text = color.R.ToString(CultureInfo.CurrentCulture);
            GreenValueTextBlock.Text = color.G.ToString(CultureInfo.CurrentCulture);
            BlueValueTextBlock.Text = color.B.ToString(CultureInfo.CurrentCulture);
        } finally {
            _updatingColorSliders = false;
        }
    }

    private void AddColorField(string key, string localizationKey, string value) {
        _colorFields.Add(new ThemeColorField(key, localizationKey, value));
    }
}

public sealed class ThemeColorField : INotifyPropertyChanged {
    private string _label;
    private string _value;
    private Brush _previewBrush = Brushes.Transparent;

    public string Key { get; }
    public string LocalizationKey { get; }
    public string Label {
        get => _label;
        private set {
            if (_label == value) return;
            _label = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label)));
        }
    }
    public string Value {
        get => _value;
        set {
            if (_value == value) return;
            _value = value;
            if (TryParseHexColor(value, out var color)) {
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                _previewBrush = brush;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PreviewBrush)));
            }
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
        }
    }
    public Brush PreviewBrush => _previewBrush;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ThemeColorField(string key, string localizationKey, string value) {
        Key = key;
        LocalizationKey = localizationKey;
        _label = LocalizationService.Instance.GetString(localizationKey);
        _value = value;
        if (TryParseHexColor(value, out var color)) {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            _previewBrush = brush;
        }
    }

    public void RefreshLabel() {
        Label = LocalizationService.Instance.GetString(LocalizationKey);
    }

    public static bool TryParseHexColor(string? value, out Color color) {
        color = default;
        if (value is null || value.Length != 7 || value[0] != '#') return false;
        if (!byte.TryParse(value.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var red) ||
            !byte.TryParse(value.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var green) ||
            !byte.TryParse(value.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var blue)) {
            return false;
        }

        color = Color.FromRgb(red, green, blue);
        return true;
    }
}
