using System.IO;
using System.IO.Compression;

namespace Vermilune.Core;

/// <summary>
/// 拖入窗口的整合包 zip：自动识别 CurseForge manifest.json 或 Modrinth modrinth.index.json。
/// </summary>
public static class LocalModpackService
{
    public static async Task<ResourceInstallResult> InstallAsync(string archive, string? fallbackName,
        IProgress<DownloadProgress>? progress, CancellationToken ct)
    {
        if (!File.Exists(archive)) throw new InvalidOperationException("整合包文件没找到，看看是不是被挪走了。");
        using var zip = ZipFile.OpenRead(archive);
        var hasCurseForge = zip.Entries.Any(e => string.Equals(e.FullName, "manifest.json", StringComparison.OrdinalIgnoreCase));
        var hasModrinth = zip.Entries.Any(e => string.Equals(e.FullName, "modrinth.index.json", StringComparison.OrdinalIgnoreCase));

        if (hasCurseForge)
            return await LauncherApp.I.CurseForge.InstallLocalModpackAsync(archive, fallbackName, progress, ct);
        if (hasModrinth)
            return await LauncherApp.I.Modrinth.InstallLocalModpackAsync(archive, fallbackName, progress, ct);

        throw new InvalidOperationException(
            "这压缩包看着不像整合包。\n" +
            "CurseForge 的包里得有 manifest.json，Modrinth 的得有 modrinth.index.json。\n" +
            "只有 mods 文件夹的那种普通整合包现在装不了，解压后自己拖进实例目录吧。");
    }
}
