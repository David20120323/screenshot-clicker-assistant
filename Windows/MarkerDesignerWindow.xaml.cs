using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ScreenshotClicker.Models;
using ScreenshotClicker.Services;

namespace ScreenshotClicker.Windows;

public partial class MarkerDesignerWindow : Window
{
    private readonly MarkerDesign _design;
    private int _selectedIndex = -1;
    private bool _loading = true;

    public MarkerDesign? Result { get; private set; }
    public event Action<string, MarkerDesign>? SavePresetRequested;

    public MarkerDesignerWindow(MarkerDesign? initial = null)
    {
        InitializeComponent();

        _design = initial?.Clone() ?? new MarkerDesign
        {
            Name = string.Empty
        };

        DesignColorCombo.SelectionChanged += (_, _) =>
        {
            if (_loading)
            {
                return;
            }

            var color = (DesignColorCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "#FF2222";
            if (_selectedIndex >= 0)
            {
                _design.Parts[_selectedIndex].ColorHex = color;
            }
            else
            {
                _design.ColorHex = color;
            }

            UpdatePreview();
        };

        DesignTextBox.TextChanged += (_, _) =>
        {
            if (!_loading)
            {
                _design.Text = DesignTextBox.Text;
                UpdatePreview();
            }
        };

        OffsetDirectionCombo.SelectionChanged += (_, _) =>
        {
            if (_loading)
            {
                return;
            }

            if (!Enum.TryParse<MarkerOffsetDirection>(
                    (OffsetDirectionCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(),
                    out var direction))
            {
                return;
            }

            if (_selectedIndex >= 0)
            {
                _design.Parts[_selectedIndex].OffsetDirection = direction;
            }
            else
            {
                _design.OffsetDirection = direction;
            }

            UpdatePreview();
        };

        PresetNameBox.Text = _design.Name;
        _selectedIndex = _design.Parts.Count > 0 ? 0 : -1;
        LoadSelectedProperties();
        RefreshParts();
        UpdatePreview();
    }

    private void AddPart_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not string tag)
        {
            return;
        }

        if (!Enum.TryParse<MarkerPartType>(tag, out var type))
        {
            return;
        }

        var size = _design.Size;
        var thickness = _design.Thickness > 0 ? _design.Thickness : Math.Max(1.5, size * 0.08);
        var gap = type is MarkerPartType.HorizontalLine or MarkerPartType.VerticalLine
            ? 0
            : _design.GapPercent;

        if (type == MarkerPartType.CenterDot)
        {
            size *= 0.18;
            thickness = 1;
        }

        var part = new MarkerPart
        {
            Type = type,
            ColorHex = _design.ColorHex,
            Size = size,
            Thickness = thickness,
            LengthPercent = _design.LengthPercent,
            GapPercent = gap,
            OffsetDirection = _design.OffsetDirection,
            Text = type == MarkerPartType.Text ? _design.Text : null
        };

        _design.Parts.Add(part);
        _selectedIndex = _design.Parts.Count - 1;
        LoadSelectedProperties();
        RefreshParts();
        UpdatePreview();
    }

    private void ClearParts_Click(object sender, RoutedEventArgs e)
    {
        _design.Parts.Clear();
        _selectedIndex = -1;
        LoadSelectedProperties();
        RefreshParts();
        UpdatePreview();
    }

    private void DeletePart_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not int index)
        {
            return;
        }

        if (index < 0 || index >= _design.Parts.Count)
        {
            return;
        }

        _design.Parts.RemoveAt(index);
        if (_selectedIndex == index)
        {
            _selectedIndex = _design.Parts.Count == 0 ? -1 : Math.Min(index, _design.Parts.Count - 1);
        }
        else if (_selectedIndex > index)
        {
            _selectedIndex--;
        }

        LoadSelectedProperties();
        RefreshParts();
        UpdatePreview();
    }

    private void SelectPart_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is Button)
        {
            return;
        }

        if (sender is FrameworkElement element && element.Tag is int index)
        {
            _selectedIndex = index;
            LoadSelectedProperties();
            RefreshParts();
        }
    }

    private void Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading)
        {
            return;
        }

        UpdateValueLabels();

        if (_selectedIndex >= 0)
        {
            var part = _design.Parts[_selectedIndex];
            part.Size = SizeSlider.Value;
            part.Thickness = ThicknessSlider.Value;
            part.LengthPercent = LengthSlider.Value;
            part.GapPercent = GapSlider.Value;
        }
        else
        {
            _design.Size = SizeSlider.Value;
            _design.Thickness = ThicknessSlider.Value;
            _design.LengthPercent = LengthSlider.Value;
            _design.GapPercent = GapSlider.Value;
            _design.Opacity = OpacitySlider.Value;
        }

        _design.Opacity = OpacitySlider.Value;
        UpdatePreview();
    }

    private void RefreshParts()
    {
        DesignPartsList.Items.Clear();

        if (_design.Parts.Count == 0)
        {
            DesignPartsList.Items.Add(new TextBlock
            {
                Text = "还没有形状，请从上方添加。",
                Foreground = Brushes.Gray,
                TextWrapping = TextWrapping.Wrap
            });
            return;
        }

        for (var i = 0; i < _design.Parts.Count; i++)
        {
            var index = i;
            var selected = i == _selectedIndex;

            var row = new Border
            {
                Tag = index,
                Background = selected
                    ? new SolidColorBrush(Color.FromRgb(219, 234, 254))
                    : Brushes.Transparent,
                BorderBrush = selected
                    ? new SolidColorBrush(Color.FromRgb(59, 130, 246))
                    : Brushes.Transparent,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 4, 6, 4),
                Margin = new Thickness(0, 0, 0, 4),
                Cursor = Cursors.Hand
            };
            row.MouseLeftButtonUp += SelectPart_Click;

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = new TextBlock
            {
                Text = $"{i + 1}. {_design.Parts[i].DisplayName}",
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(label, 0);
            grid.Children.Add(label);

            var delete = new Button
            {
                Content = "×",
                Width = 44,
                Height = 26,
                Tag = index,
                Foreground = Brushes.Red,
                FontWeight = FontWeights.Bold
            };
            delete.Click += DeletePart_Click;
            Grid.SetColumn(delete, 1);
            grid.Children.Add(delete);

            row.Child = grid;
            DesignPartsList.Items.Add(row);
        }
    }

    private void LoadSelectedProperties()
    {
        _loading = true;

        var hasSelection = _selectedIndex >= 0 && _selectedIndex < _design.Parts.Count;
        MarkerPart? part = hasSelection ? _design.Parts[_selectedIndex] : null;

        SelectedShapeText.Text = hasSelection
            ? $"正在编辑：{_selectedIndex + 1}. {part!.DisplayName}"
            : "尚未选择形状；滑块将作为新形状的默认值";

        var color = part?.ColorHex ?? _design.ColorHex;
        SelectColor(color);

        var size = part?.Size ?? _design.Size;
        var thickness = part?.Thickness ?? (_design.Thickness > 0
            ? _design.Thickness
            : Math.Max(1.5, size * 0.08));
        var length = part?.LengthPercent ?? _design.LengthPercent;
        var gap = part?.GapPercent ?? _design.GapPercent;
        var direction = part?.OffsetDirection ?? _design.OffsetDirection;

        SizeSlider.Value = size;
        ThicknessSlider.Value = thickness;
        LengthSlider.Value = length;
        GapSlider.Value = gap;
        OpacitySlider.Value = _design.Opacity;
        DesignTextBox.Text = _design.Text;
        SelectDirection(direction);

        var type = part?.Type;
        var isLineLike = type is MarkerPartType.ClassicCross
            or MarkerPartType.SolidCross
            or MarkerPartType.HorizontalLine
            or MarkerPartType.VerticalLine;

        SizeSlider.IsEnabled = true;
        ThicknessSlider.IsEnabled = true;
        LengthSlider.IsEnabled = true;
        GapSlider.IsEnabled = true;
        OpacitySlider.IsEnabled = true;
        OffsetDirectionCombo.IsEnabled = true;

        ThicknessRow.Visibility = Visibility.Visible;
        LengthRow.Visibility = Visibility.Visible;
        GapRow.Visibility = Visibility.Visible;
        DirectionRow.Visibility = isLineLike ? Visibility.Collapsed : Visibility.Visible;
        GapLabel.Text = isLineLike ? "中心间距：" : "移动距离：";
        DesignTextBox.IsEnabled = true;
        DesignColorCombo.IsEnabled = true;

        UpdateValueLabels();
        _loading = false;
    }

    private void SelectColor(string colorHex)
    {
        for (var i = 0; i < DesignColorCombo.Items.Count; i++)
        {
            if ((DesignColorCombo.Items[i] as ComboBoxItem)?.Tag?.ToString() == colorHex)
            {
                DesignColorCombo.SelectedIndex = i;
                return;
            }
        }

        DesignColorCombo.SelectedIndex = 0;
    }

    private void SelectDirection(MarkerOffsetDirection direction)
    {
        for (var i = 0; i < OffsetDirectionCombo.Items.Count; i++)
        {
            if ((OffsetDirectionCombo.Items[i] as ComboBoxItem)?.Tag?.ToString() == direction.ToString())
            {
                OffsetDirectionCombo.SelectedIndex = i;
                return;
            }
        }

        OffsetDirectionCombo.SelectedIndex = 0;
    }

    private void UpdateValueLabels()
    {
        if (SizeValueText is null || ThicknessValueText is null ||
            LengthValueText is null || GapValueText is null || OpacityValueText is null)
        {
            return;
        }

        SizeValueText.Text = $"{SizeSlider.Value:0}";
        ThicknessValueText.Text = $"{ThicknessSlider.Value:0.##}";
        LengthValueText.Text = $"{LengthSlider.Value:0}%";
        GapValueText.Text = $"{GapSlider.Value:0}%";
        OpacityValueText.Text = $"{OpacitySlider.Value:0.00}";
    }

    private void UpdatePreview()
    {
        PreviewMarkerLayer.Children.Clear();

        if (_design.Parts.Count == 0)
        {
            return;
        }

        var marker = new ScreenMarker
        {
            Location = new System.Drawing.Point(0, 0),
            Shape = MarkerShape.Custom,
            ColorHex = _design.ColorHex,
            Size = _design.Size,
            Opacity = _design.Opacity,
            Thickness = _design.Thickness,
            Text = _design.Text,
            Parts = _design.Parts.ToList()
        };

        var visual = MarkerRenderer.Create(marker);
        var maxSize = _design.Parts.Count == 0
            ? _design.Size
            : Math.Max(_design.Size, _design.Parts.Max(p => p.Size ?? _design.Size));
        var scale = Math.Min(1.0, 190.0 / Math.Max(1, maxSize));
        visual.RenderTransform = new ScaleTransform(scale, scale, _design.Size / 2, _design.Size / 2);
        Canvas.SetLeft(visual, 120 - _design.Size / 2);
        Canvas.SetTop(visual, 120 - _design.Size / 2);
        PreviewMarkerLayer.Children.Add(visual);
    }

    private void SavePreset_Click(object sender, RoutedEventArgs e)
    {
        if (_design.Parts.Count == 0)
        {
            MessageBox.Show("请至少添加一个形状。", "无法保存");
            return;
        }

        var name = PresetNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            MessageBox.Show("请输入标志名称。", "无法保存");
            return;
        }

        _design.Name = name;
        SavePresetRequested?.Invoke(name, _design.Clone());
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (_design.Parts.Count == 0)
        {
            MessageBox.Show("请至少添加一个形状。", "无法保存");
            return;
        }

        _design.Name = _design.Parts.Count == 1
            ? _design.Parts[0].DisplayName
            : $"组合标志（{_design.Parts.Count} 个形状）";

        Result = _design.Clone();
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
