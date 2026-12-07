# Vermilune Aurora Minecraft Launcher

一个由WPF转Avalonia的纯娱乐性质的个人minecraft启动器

> **旧版在哪？** [Vermilune Minecraft Launcher-Legacy](https://github.com/ScarletSnow123/Vermilune)


## 截图

![主页](screenshots/01-home.png)

| 版本管理 | 下载 |
|---|---|
| ![版本](screenshots/02-versions.png) | ![下载](screenshots/03-download.png) |

| 社区资源 | 设置 |
|---|---|
| ![社区](screenshots/04-community.png) | ![设置](screenshots/05-settings.png) |

| 实例同步 | 联机 |
|---|---|
| ![同步](screenshots/06-sync.png) | ![联机](screenshots/07-multiplayer.png) |

| 报错分析 | 更多 |
|---|---|
| ![报错](screenshots/08-error.png) | ![更多](screenshots/09-more.png) |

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

默认产物约 26 MB

## 运行

- 启动时依次找 `--data-dir`、环境变量 `VERMILUNE_DATA_DIR`、exe 同级的 `launcher.json` 或 `Vermilune/launcher.json`，以及往上三层的同样位置；
- 都没有才在 exe 同级创建 `Vermilune/`；
- 数据目录里放 `launcher.json`、`instances/`、`cache/`、`logs/`、`reports/`，游戏本体默认找 exe 同级或上级的 `.minecraft`。

## 致谢

- 中文 Mod 名数据来自 [MC百科](https://www.mcmod.cn/)，已随 exe 内置（约 0.8 MB），中文搜索/中文名展示不需要联网；把 `WikiEntries.txt` 放进数据目录也可以手动更新这份数据。（BY-NC-SA 3.0），通过 [PCL](https://github.com/Meloong-Git/PCL) 整理的 `WikiEntries` 快照在运行时下载并缓存到数据目录，本仓库不直接分发该数据。
- 图标来自各自 Mod / 整合包作者。

## 许可

见 [LICENSE](LICENSE)。
