# LocalLLMConsole · 本地大模型可视化监测系统

一个基于 **Ollama** 的本地大模型可视化监测与管理桌面应用（WPF / .NET 6）。无需云端，所有数据均保存在本机，通过图形界面实时监测系统资源占用、管理本地模型、进行流式对话并可视化编辑 Modelfile。

---

## ✨ 功能特性

- **本地模型管理（模型控制面板）**
  - 检测并连接本机 Ollama 服务（默认 `http://127.0.0.1:11434`）
  - 拉取、切换已下载的本地模型列表

- **流式 AI 对话（AI 聊天对话页）**
  - 基于 Ollama `/api/chat` 的 SSE/NDJSON 流式输出，逐字实时渲染
  - 多会话管理：新建、重命名、删除、历史会话按时间倒序展示
  - 全局共享推理参数：Temperature / MaxTokens / ContextWindow（多端实时同步）
  - 支持随时停止生成

- **预设快捷指令面板**
  - 自定义 / 编辑 / 删除常用 Prompt 指令，一键发送

- **Modelfile 可视化编辑器**
  - 通过表单（基础模型、系统提示、对话模板、LoRA、推理参数）或源码两种模式编辑 Modelfile
  - 一键流式构建新模型（Ollama `/api/create`）

- **实时系统性能监测（底部状态栏，1Hz 低开销刷新）**
  - CPU 占用率
  - 内存占用率（与任务管理器同口径）
  - GPU 占用率 / 显存占用（NVIDIA NVML，自动回退 Windows GPU Engine 性能计数器以兼容 AMD / Intel 任意显卡）
  - CPU 温度（WMI `MSAcpi_ThermalZoneTemperature`，自动回退 AMD ADL）
  - Ollama 服务连通性指示
  - 60 秒历史性能曲线（CPU / GPU 双线）

- **桌面交互体验**
  - 自绘标题栏、自管全屏/还原
  - 系统托盘驻留：最小化到托盘、气泡提示、右键菜单

---

## 🖥️ 环境依赖

| 依赖 | 说明 |
| --- | --- |
| Windows | 应用为 WPF，仅支持 Windows |
| [.NET 6 SDK](https://dotnet.microsoft.com/download/dotnet/6.0) | 用于构建运行 |
| [Ollama](https://ollama.com/) | 本地推理服务，默认监听 `127.0.0.1:11434` |
| NuGet 包 `System.Management` (6.0.2) | 系统性能数据采集（构建时自动还原） |

> 未安装 Ollama 时应用仍可启动，性能监测照常工作，聊天/模型管理功能会显示“未连接”。

---

## 🔨 构建与运行

在项目根目录执行：

```bash
dotnet restore
dotnet build LocalLLMConsole.sln -c Debug
dotnet run --project LocalLLMConsole
```

也可以直接用 Visual Studio 打开 `LocalLLMConsole.sln`，按 **F5** 运行。

### 离线联调（可选）

`mock_ollama.ps1` 是一个模拟 Ollama SSE 流式端点的 PowerShell 脚本，用于本机无 Ollama 时验证流式聊天是否逐字回调：

```powershell
powershell -ExecutionPolicy Bypass -File mock_ollama.ps1
```

---

## 🗂️ 项目结构

```
本地大模型可视化监测系统/
├── LocalLLMConsole.sln          # 解决方案
├── LocalLLMConsole/
│   ├── App.xaml(.cs)            # 应用入口、全局异常兜底
│   ├── AppServices.cs           # 全局服务容器与共享参数
│   ├── MainWindow.xaml(.cs)     # 窗口框架、性能监测、托盘、模态弹窗调度
│   ├── mock_ollama.ps1          # 离线联调用 Ollama 模拟服务
│   ├── Helpers/                 # UI 辅助
│   ├── Models/                  # 数据模型（设置/会话/指令/Modelfile 模板）
│   ├── Services/                # Ollama 客户端、各 JSON 存储
│   ├── Themes/                  # 主题样式
│   ├── Views/                   # 四个功能页面与对话框
│   └── Resources/               # 应用图标
```

---

## 💾 数据存储

所有运行时数据保存在程序目录下的 `data/` 文件夹，**不提交到版本库**（已在 `.gitignore` 中忽略）：

| 文件 | 内容 |
| --- | --- |
| `data/settings.json` | 全局设置（推理参数、选中模型、托盘提示标记） |
| `data/sessions/` | 各会话消息 JSON + `index.json` 索引 |
| `data/prompts.json` | 自定义快捷指令 |
| `data/modelfiles.json` | Modelfile 模板 |
| `data/internal.log` | 内部诊断日志 |

---

## 📜 开源协议

本项目基于 **MIT License** 开源，详见 [LICENSE](LICENSE)。
