# Vermilune Aurora

一个由WPF转Avalonia的纯娱乐性质的个人minecraft启动器

> **旧版在哪？** [Vermilune Minecraft Launcher Legacy](https://github.com/ScarletSnow123/Vermilune-Minecraft-Launcher-Legacy)


## 构建

需要 .NET 10 SDK 和 Windows。

```powershell
dotnet build Vermilune.Avalonia.csproj -c Release
```

## 打包单文件 exe

```powershell
.\build-exe.ps1                     # 输出到 ..\exe\Vermilune Aurora.exe
.\build-exe.ps1 -OutDir D:\somewhere
```

默认产物约 26 MB

## 运行

- 启动时依次找 `--data-dir`、环境变量 `VERMILUNE_DATA_DIR`、exe 同级的 `launcher.json` 或 `Vermilune/launcher.json`，以及往上三层的同样位置；
- 都没有才在 exe 同级创建 `Vermilune/`；
- 数据目录里放 `launcher.json`、`instances/`、`cache/`、`logs/`、`reports/`，游戏本体默认找 exe 同级或上级的 `.minecraft`。

## 许可

见 [LICENSE](LICENSE)。
