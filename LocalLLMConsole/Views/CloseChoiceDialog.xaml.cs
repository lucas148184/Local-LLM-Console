using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace LocalLLMConsole.Views
{
    /// <summary>
    /// 关闭二选一弹窗（蓝图 9.3）：无取消、无关闭、Esc 不关闭、遮罩不关闭；
    /// Esc 被吞掉，默认焦点在「最小化到托盘」
    /// </summary>
    public partial class CloseChoiceDialog : UserControl, IDialogContent
    {
        public event Action<bool> Finished;

        public CloseChoiceDialog()
        {
            InitializeComponent();
            PreviewKeyDown += (s, e) =>
            {
                // 二选一不可逃避：Esc 不关闭
                if (e.Key == Key.Escape) e.Handled = true;
            };
        }

        public void OnShown()
        {
            BtnTray.Focus();
        }

        private void BtnExit_Click(object sender, RoutedEventArgs e) => Finished?.Invoke(true);

        private void BtnTray_Click(object sender, RoutedEventArgs e) => Finished?.Invoke(false);
    }
}
