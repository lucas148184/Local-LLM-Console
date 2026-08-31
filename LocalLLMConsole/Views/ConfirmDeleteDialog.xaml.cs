using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace LocalLLMConsole.Views
{
    /// <summary>
    /// 删除二次确认弹窗（蓝图 9.4）：取消（默认焦点，Esc 等同取消）+ 红色删除（Enter 等同删除）
    /// </summary>
    public partial class ConfirmDeleteDialog : UserControl, IDialogContent
    {
        public event Action<bool> Finished;

        public ConfirmDeleteDialog(string targetName)
        {
            InitializeComponent();
            MessageText.Text = $"确定要删除「{targetName}」吗？此操作不可撤销。";
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    Finished?.Invoke(false);
                }
                else if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    Finished?.Invoke(true);
                }
            };
        }

        public void OnShown()
        {
            BtnCancel.Focus(); // 安全优先
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e) => Finished?.Invoke(false);

        private void BtnDelete_Click(object sender, RoutedEventArgs e) => Finished?.Invoke(true);
    }
}
