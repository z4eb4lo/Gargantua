using System.Reflection;
using System.Runtime.InteropServices;
using Gargantua.Core;
using Gargantua.Core.Platform;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Gargantua;

/// Окно без заголовка: всё, включая кнопки, рисует интерфейс. Закрытие прячет окно, а не программу.
public sealed partial class MainWindow : Form
{
    const string Origin = "https://gargantua.local/";
    static readonly TimeSpan KeepWarm = TimeSpan.FromMinutes(2);

    [LibraryImport("dwmapi")] private static partial int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
    [LibraryImport("user32")] private static partial int GetSystemMetricsForDpi(int index, uint dpi);

    readonly Agent _agent;
    readonly Options _options;
    readonly System.Windows.Forms.Timer _cooling = new() { Interval = (int)KeepWarm.TotalMilliseconds };
    WebView2? _web;
    Bridge? _bridge;
    string? _section;
    FormWindowState _beforeFullscreen;
    bool _fullscreen;

    public MainWindow(Agent agent, Options options)
    {
        (_agent, _options) = (agent, options);
        Text = "Гаргантюа";
        BackColor = Glyph.Void;
        MinimumSize = new(1100, 700);
        var screen = Screen.PrimaryScreen!.WorkingArea;
        Size = new(Math.Min(1720, screen.Width * 86 / 100), Math.Min(1040, screen.Height * 88 / 100));
        StartPosition = FormStartPosition.CenterScreen;
        using var icon = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico");
        if (icon is not null) Icon = new(icon);
        // Пока идёт скан или поглощение, окно остаётся в памяти: ему ещё показывать итог.
        _cooling.Tick += (_, _) => { if (_agent.IsBusy) return; _cooling.Stop(); if (!Visible) Unload(); };
    }

    public void Reveal(string? section)
    {
        _section = section;
        _cooling.Stop();
        if (_web is null) { _agent.NoteRest(); _ = Load(); }
        else if (section is not null) Go(section);
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        Notify("visible", true);
    }

    void Go(string section) => Notify("section", section);

    void Notify(string name, object data) => Send(System.Text.Json.JsonSerializer.Serialize(new { Event = name, Data = data }, Bridge.Json));

    new async Task Load()
    {
        try
        {
            var web = _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Glyph.Void };
            Controls.Add(web);
            var flags = "--autoplay-policy=no-user-gesture-required" + (_options.DebugPort > 0 ? $" --remote-debugging-port={_options.DebugPort}" : "");
            var environment = await CoreWebView2Environment.CreateAsync(null, FolderRights.Nook(Home.At("webview")), new() { AdditionalBrowserArguments = flags, Language = "ru-RU" });
            if (_web != web) return;
            await web.EnsureCoreWebView2Async(environment);
            if (_web != web) return; // пока грузились, окно успели выгрузить
            var core = web.CoreWebView2;
            var s = core.Settings;
            (s.IsNonClientRegionSupportEnabled, s.AreDefaultContextMenusEnabled, s.AreBrowserAcceleratorKeysEnabled, s.IsZoomControlEnabled) = (true, false, false, false);
            (s.IsStatusBarEnabled, s.IsSwipeNavigationEnabled, s.IsPasswordAutosaveEnabled, s.IsGeneralAutofillEnabled) = (false, false, false, false);
            s.AreDevToolsEnabled = _options.DebugPort > 0;

            // Интерфейс управляет программой с правами администратора, поэтому чужих страниц здесь не бывает.
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) => { if (!IsOwnMemory(e.Request.Uri)) e.Response = Serve(environment, e.Request.Uri); };
            core.NavigationStarting += (_, e) => e.Cancel = !e.Uri.StartsWith(Origin, StringComparison.Ordinal);
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.ProcessFailed += (_, e) =>
            {
                Log.Write($"Интерфейс упал: {e.ProcessFailedKind} {e.Reason}");
                if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited) BeginInvoke(() => { if (_web != web) return; Unload(); if (Visible) _ = Load(); });
            };
            var preview = _options.DebugPort > 0 || _options.Ui is not null || _options.StandIn is not null;
            _bridge = new(_agent, json => Send(json, web), action => BeginInvoke(() => { if (_web == web) Act(action); }), preview);
            core.WebMessageReceived += (_, e) => { if (_web == web && e.Source.StartsWith(Origin, StringComparison.Ordinal)) _bridge?.Receive(e.WebMessageAsJson); };
            core.Navigate(Origin + (_section is null ? "" : "#" + _section));
        }
        catch (Exception e)
        {
            Log.Write($"Интерфейс не загрузился: {e}");
            MessageBox.Show(this, "Интерфейс не загрузился: " + e.Message, "Гаргантюа", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    void Send(string json, WebView2? source = null)
    {
        if (IsDisposed || !IsHandleCreated) return;
        BeginInvoke(() =>
        {
            if (source is not null && _web != source) return;
            try { if (_web?.CoreWebView2 is { } core && core.Source.StartsWith(Origin, StringComparison.Ordinal)) core.PostWebMessageAsJson(json); }
            catch (InvalidOperationException) { }
            catch (COMException) { }
        });
    }

    /// Текстуры модели интерфейс распаковывает у себя в памяти и читает оттуда же.
    static bool IsOwnMemory(string uri) => uri.StartsWith("blob:" + Origin, StringComparison.Ordinal) || uri.StartsWith("data:", StringComparison.Ordinal);

    CoreWebView2WebResourceResponse Serve(CoreWebView2Environment environment, string uri)
    {
        var stream = uri.StartsWith(Origin, StringComparison.Ordinal) ? Find(Uri.UnescapeDataString(new Uri(uri).AbsolutePath.TrimStart('/'))) : null;
        if (stream is null) return environment.CreateWebResourceResponse(null, 404, "Not Found", "");
        var type = Path.GetExtension(new Uri(uri).AbsolutePath) switch
        {
            ".js" => "text/javascript", ".css" => "text/css", ".svg" => "image/svg+xml", ".woff2" => "font/woff2", ".json" => "application/json", ".png" => "image/png", ".jpg" => "image/jpeg",
            ".webp" => "image/webp", ".avif" => "image/avif", ".glb" => "model/gltf-binary", ".bin" => "application/octet-stream", _ => "text/html; charset=utf-8",
        };
        const string policy = "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; font-src 'self'; connect-src 'self' blob:; media-src 'self' blob:";
        return environment.CreateWebResourceResponse(stream, 200, "OK", $"Content-Type: {type}\nCache-Control: no-store\nContent-Security-Policy: {policy}");
    }

    Stream? Find(string path)
    {
        if (path.Length == 0) path = "index.html";
        if (_options.Ui is not { } folder) return Assembly.GetExecutingAssembly().GetManifestResourceStream("ui/" + path);
        var file = Path.GetFullPath(Path.Combine(folder, path));
        return file.StartsWith(Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase) && File.Exists(file) ? File.OpenRead(file) : null;
    }

    void Act(string action)
    {
        switch (action)
        {
            case "minimize": WindowState = FormWindowState.Minimized; break;
            case "maximize": if (_fullscreen) Fullscreen(false); else WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; break;
            case "fullscreen": Fullscreen(!_fullscreen); break;
            case "close": Close(); break;
        }
    }

    void Fullscreen(bool on)
    {
        if (_fullscreen == on) return;
        _fullscreen = on;
        SuspendLayout();
        if (on)
        {
            _beforeFullscreen = WindowState;
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Maximized;
        }
        else
        {
            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.Sizable;
            WindowState = _beforeFullscreen;
        }
        ResumeLayout();
    }

    /// Игра запустилась или снова перед глазами: уходим с дороги и отдаём ей память и видеокарту.
    public void StepAside()
    {
        if (Visible) Hide();
        _cooling.Stop();
        if (!_agent.IsBusy) { Unload(); return; }
        // Игра прервала замеры или скан: выгрузить окно, как только исполнители отработают отмену.
        Notify("visible", false);
        _cooling.Interval = 250;
        _cooling.Start();
    }

    void Unload()
    {
        _bridge?.Dispose();
        _bridge = null;
        if (_web is not { } web) return;
        _web = null;
        Controls.Remove(web);
        web.Dispose();
        Agent.Compact();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            if (_agent.Watcher.Now is not null) StepAside();
            else
            {
                Hide();
                Notify("visible", false);
                _cooling.Interval = (int)KeepWarm.TotalMilliseconds;
                _cooling.Start();
            }
        }
        base.OnFormClosing(e);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Notify("maximized", WindowState == FormWindowState.Maximized);
        Notify("visible", Visible && WindowState != FormWindowState.Minimized);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Unload(); _cooling.Dispose(); }
        base.Dispose(disposing);
    }

    // Рамка: Windows рисует тень и скругления, а заголовок убран.

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        const int darkMode = 20, borderColor = 34;
        var (dark, line) = (1, 0x1A1614);
        DwmSetWindowAttribute(Handle, darkMode, ref dark, 4);
        DwmSetWindowAttribute(Handle, borderColor, ref line, 4);
    }

    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }

    protected override void WndProc(ref Message m)
    {
        const int calcSize = 0x83, hitTest = 0x84, client = 1, top = 12;
        if (m.Msg == calcSize && m.WParam != 0 && FormBorderStyle == FormBorderStyle.Sizable)
        {
            // Боковые и нижняя невидимые рамки остаются: за них окно тянут. Верх отдаём интерфейсу.
            var before = Marshal.PtrToStructure<Rect>(m.LParam).Top;
            base.WndProc(ref m);
            var r = Marshal.PtrToStructure<Rect>(m.LParam);
            const int sizeFrame = 33, padded = 92;
            r.Top = before + (WindowState == FormWindowState.Maximized ? GetSystemMetricsForDpi(sizeFrame, (uint)DeviceDpi) + GetSystemMetricsForDpi(padded, (uint)DeviceDpi) : 0);
            Marshal.StructureToPtr(r, m.LParam, false);
            m.Result = 0;
            return;
        }
        base.WndProc(ref m);
        if (m.Msg == hitTest && m.Result == client && WindowState == FormWindowState.Normal && !_fullscreen && PointToClient(new((short)m.LParam, (short)(m.LParam >> 16))).Y < 5) m.Result = top;
    }
}
