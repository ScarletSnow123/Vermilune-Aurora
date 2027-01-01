using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Vermilune.WebHost;

/// <summary>
/// 离屏运行的 WebView2：窗口放在屏幕外，按固定帧率把画面抓成 JPEG 帧抛给宿主。
/// WinForms 只活在这个独立项目里，Avalonia 项目不受它的类型干扰。
/// </summary>
public sealed class WebWallpaperHost : IDisposable
{
    private volatile int _fps;
    private readonly int _width;
    private readonly int _height;
    private Thread? _thread;
    private volatile bool _stopping;

    public event Action<byte[]>? FrameReady;

    public WebWallpaperHost(int fps = 30, int width = 1600, int height = 900)
    {
        _fps = Math.Clamp(fps, 5, 60);
        _width = Math.Max(320, width);
        _height = Math.Max(180, height);
    }

    /// <summary>运行中调整抓帧帧率（设置里的“动态壁纸帧率”）。</summary>
    public void SetFps(int fps) => _fps = Math.Clamp(fps, 5, 60);

    public void Start(string htmlPath)
    {
        if (_thread is not null) return;
        _thread = new Thread(() => Run(htmlPath)) { IsBackground = true, Name = "vermilune-web-wallpaper" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
    }

    private void Run(string htmlPath)
    {
        var form = new Form
        {
            Width = _width,
            Height = _height,
            Left = -4000,
            Top = -4000,
            ShowInTaskbar = false,
            FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual
        };
        var view = new WebView2 { Dock = DockStyle.Fill };
        form.Controls.Add(view);

        form.Shown += async (_, _) =>
        {
            try
            {
                var options = new CoreWebView2EnvironmentOptions(
                    "--autoplay-policy=no-user-gesture-required --allow-file-access-from-files");
                var env = await CoreWebView2Environment.CreateAsync(null,
                    Path.Combine(Path.GetTempPath(), "Vermilune.WebHost"), options);
                await view.EnsureCoreWebView2Async(env);
                view.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
                view.CoreWebView2.Settings.AreDevToolsEnabled = false;
                view.Source = new Uri(htmlPath);
                await Task.Delay(1200);

                while (!_stopping)
                {
                    using var stream = new MemoryStream();
                    await view.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg, stream);
                    if (stream.Length > 0) FrameReady?.Invoke(stream.ToArray());
                    await Task.Delay(TimeSpan.FromMilliseconds(1000.0 / Math.Clamp(_fps, 5, 60)));
                }
            }
            catch (Exception ex) { Console.WriteLine("web wallpaper: " + ex.Message); }
            finally { form.Close(); }
        };

        Application.Run(form);
    }

    public void Dispose()
    {
        _stopping = true;
        try { _thread?.Join(1500); } catch { }
        _thread = null;
    }
}
