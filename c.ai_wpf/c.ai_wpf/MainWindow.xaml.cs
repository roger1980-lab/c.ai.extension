using System.Net;
using System.Windows;

namespace c.ai_wpf
{
    /// <summary>
    /// 仿 ARCMIS MR006（BOM 查詢）畫面，示範右下角 C.ai 智慧助理。
    /// </summary>
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            InitializeComponent();
            ExportRows.ItemsSource = new[]
            {
                new { Path = @"d:\bom.xls", Label = "Save To Excel" },
                new { Path = @"d:\bom.txt", Label = "Save To Text" },
                new { Path = @"d:\bom.csv", Label = "Save To Csv" },
                new { Path = @"d:\bom.pdf", Label = "Save To PDF" },
            };
        }

        /// <summary>工具列上的助理按鈕（示意圖紅圈處）也能開關對話窗。</summary>
        private void AiToolButton_Click(object sender, RoutedEventArgs e)
        {
            Assistant.Toggle();
        }
    }
}
