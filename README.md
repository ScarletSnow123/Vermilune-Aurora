# Vermilune · Avalonia

Vermilune 启动器的 **Avalonia 重写版**，和 WPF 版并行开发、功能对齐。

- 稳定版 / 参考实现：[Vermilune-Launcher](https://github.com/ScarletSnow123/Vermilune-Launcher)
- 本仓库：[Vermilune-Launcher-Ava](https://github.com/ScarletSnow123/Vermilune-Launcher-Ava)
- 版本号带 `-ava` 后缀的是重写版

## 为什么重写

WPF 的动画时钟锁在约 60Hz，自定义无边框窗口还得走分层窗口（软件合成），想要的流畅度和视觉密度做不出来。Avalonia 走 Skia/GPU 渲染、跟着显示器刷新率走，C# 和 XAML 的既有能力也都还在，所以拿它重写。

## 还差什么

- 壁纸引擎的 3D 场景（scene）还没真跑起来qwq

## 构建与运行

```bash
dotnet build Vermilune.Avalonia.csproj -c Release
dotnet run --project Vermilune.Avalonia.csproj
```

## 功能同步约定

WPF 版是参考实现，新功能先在那边落地，再搬到 Avalonia 这边；两边版本号一一对应，Avalonia 版带 `-ava` 后缀。除了动画实现、控件行为这类 UI 技术栈差异，功能与交互要保持一致。

## 许可

原创代码采用 [MIT License](LICENSE)。第三方素材与参考实现的授权见主仓库的 NOTICE。
