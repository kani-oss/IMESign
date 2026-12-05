using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;

namespace IMESign;

/// <summary>WPFテンプレート接続用の空画面。通常はタスクトレイ常駐のため表示しない。</summary>
public partial class MainWindow : Window
{
    /// <summary>XAMLで定義された要素を初期化する。</summary>
    public MainWindow()
    {
        InitializeComponent();
        Icon = AppIconProvider.LoadWindowIcon();
    }
}
