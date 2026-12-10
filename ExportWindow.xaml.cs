using System.Windows;

namespace MultiCards;

/// <summary>导出选项小窗：选格式（PNG / PDF）和要不要网格线。</summary>
public partial class ExportWindow : Window
{
    public bool AsPdf { get; private set; }
    public bool IncludeGrid { get; private set; } = true;

    public ExportWindow()
    {
        InitializeComponent();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        AsPdf = PdfRadio.IsChecked == true;
        IncludeGrid = GridCheck.IsChecked == true;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}