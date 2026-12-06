# Vermilune Aurora

Avalonia 重写版启动器，代号 **Aurora**，是 Vermilune 现在的主线。

> **旧版在哪？** 原来的 WPF 实现已独立成仓库：[Vermilune-Launcher-Legacy](https://github.com/ScarletSnow123/Vermilune-Launcher-Legacy)
> 两个版本功能保持一致：新功能先做，再互相同步。Aurora 现在按自己的版本号走（当前 `v1.0.1`）。

## 构建

需要 .NET 10 SDK 和 Windows。

```powershell
dotnet build Vermilune.Avalonia.csproj -c Release
```

## 打包单文件 exe

```powershell
.\build-exe.ps1                     # 输出到 ..\exe\Vermilune_Aurora.exe
.\build-exe.ps1 -OutDir D:\somewhere
```

默认产物约 26 MB，依赖 .NET 10 桌面运行时；想要不依赖运行时的便携版，给 `dotnet publish` 加 `--self-contained true -p:EnableCompressionInSingleFile=true`，约 60 MB。

## 运行

- 启动时依次找 `--data-dir`、环境变量 `VERMILUNE_DATA_DIR`、exe 同级的 `launcher.json` 或 `Vermilune/launcher.json`，以及往上三层的同样位置；
- 都没有才在 exe 同级创建 `Vermilune/`；
- 数据目录里放 `launcher.json`、`instances/`、`cache/`、`logs/`、`reports/`，游戏本体默认找 exe 同级或上级的 `.minecraft`。

## 许可

见 [LICENSE](LICENSE)。