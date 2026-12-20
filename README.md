# Vermilune Aurora Minecraft Launcher

一个由WPF转Avalonia的纯娱乐性质的个人minecraft启动器

> **旧版在哪？** [Vermilune Legacy（旧版）](https://github.com/ScarletSnow123/Vermilune)


## 截图

![主页](screenshots/home-1.1.0.png)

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

默认产物约 29 MB

## 运行

- 启动时依次找 `--data-dir`、环境变量 `VERMILUNE_DATA_DIR`、exe 同级的 `launcher.json` 或 `Vermilune/launcher.json`，以及往上三层的同样位置；
- 都没有才在 exe 同级创建 `Vermilune/`；
- 数据目录里放 `launcher.json`、`instances/`、`cache/`、`logs/`、`reports/`，游戏本体默认找 exe 同级或上级的 `.minecraft`。

## 致谢

- 中文 Mod 名数据来自 [MC百科](https://www.mcmod.cn/)，已随 exe 内置（约 0.8 MB），中文搜索/中文名展示不需要联网；把 `WikiEntries.txt` 放进数据目录也可以手动更新这份数据。（BY-NC-SA 3.0），通过 [PCL](https://github.com/Meloong-Git/PCL) 整理的 `WikiEntries` 快照在运行时下载并缓存到数据目录，本仓库不直接分发该数据。
- 图标来自各自 Mod / 整合包作者。

## 许可

见 [LICENSE](LICENSE)。
