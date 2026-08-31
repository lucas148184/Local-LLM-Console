using System;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace LocalLLMConsole
{
    /// <summary>
    /// 应用入口：初始化数据目录与各 Store，注册全局异常兜底
    /// </summary>
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            AppServices.Init();

            DispatcherUnhandledException += (s, args) =>
            {
                // 记录完整异常链与堆栈，便于定位 XAML 加载类问题
                var sb = new StringBuilder("UI 异常: " + args.Exception.GetType().Name + ": " + args.Exception.Message);
                var inner = args.Exception.InnerException;
                while (inner != null)
                {
                    sb.Append(" || 内层 ").Append(inner.GetType().Name).Append(": ").Append(inner.Message);
                    inner = inner.InnerException;
                }
                sb.Append(" || 堆栈: ").Append(args.Exception.StackTrace);
                AppServices.LogInternal(sb.ToString());
                args.Handled = true; // 兜底不让进程崩溃
            };
            AppDomain.CurrentDomain.UnhandledException += (s, args) =>
            {
                AppServices.LogInternal("致命异常: " + args.ExceptionObject);
            };

            var win = new MainWindow();
            win.Show();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            base.OnExit(e);
        }
    }
}
