using Gargantua.Core;
using Gargantua.Core.Quasar;
using Gargantua.Core.Recorder;

namespace Gargantua;

/// Значок у часов, окно по требованию и уведомления. Живёт, пока человек не выберет «Выход».
public sealed class Shell : ApplicationContext
{
    readonly Agent _agent;
    readonly Options _options;
    readonly Control _thread = new();
    readonly NotifyIcon _icon;
    readonly ToolStripMenuItem _quasarItem;
    readonly Icon _calm = Glyph.Icon(Glyph.Ember), _burning = Glyph.Icon(Glyph.Quasar);
    MainWindow? _window;
    QuasarMood _mood;

    public Shell(Agent agent, Options options)
    {
        (_agent, _options) = (agent, options);
        _ = _thread.Handle; // привязывает к потоку окна, чтобы события агента приходили сюда

        _quasarItem = new("Зажечь квазар", null, (_, _) => Task.Run(ToggleQuasar));
        var menu = new ContextMenuStrip { ShowImageMargin = false, Renderer = new NightRenderer(), Font = new("Segoe UI", 9.5f) };
        menu.Items.AddRange([new ToolStripMenuItem("Открыть Гаргантюа", null, (_, _) => ShowWindow()) { Font = new(menu.Font, FontStyle.Bold) }, _quasarItem, new ToolStripSeparator(), new ToolStripMenuItem("Выход", null, (_, _) => Quit())]);
        _icon = new() { Icon = _calm, Text = "Гаргантюа", ContextMenuStrip = menu, Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };

        agent.Quasar.Changed += () => Post(OnQuasar);
        agent.Quasar.Recorded += s => Post(() => OnRecorded(s));
        agent.Watcher.Focus += inGame => { if (inGame) Post(() => _window?.StepAside()); };
        Microsoft.Win32.SystemEvents.SessionEnding += OnSessionEnding;
    }

    public void Post(Action act)
    {
        if (!_thread.IsDisposed) _thread.BeginInvoke(() =>
        {
            try { act(); }
            catch (Exception e) { Log.Write($"Оболочка: {e}"); }
        });
    }

    public void ShowWindow() => ShowWindow(null);

    void ShowWindow(string? section)
    {
        if (_window is null || _window.IsDisposed) _window = new(_agent, _options);
        _window.Reveal(section);
    }

    void ToggleQuasar()
    {
        if (_agent.Quasar.Mood == QuasarMood.Off && !_agent.IsBusy) _agent.Ignite();
        else if (_agent.Quasar.Mood == QuasarMood.On) _agent.Quasar.Extinguish();
    }

    void OnQuasar()
    {
        var q = _agent.Quasar;
        if (q.Mood == _mood) return;
        _mood = q.Mood;
        var on = _mood is QuasarMood.On or QuasarMood.Igniting;
        _icon.Icon = on ? _burning : _calm;
        _icon.Text = on ? "Гаргантюа: квазар горит" : "Гаргантюа";
        _quasarItem.Text = on ? "Погасить квазар" : "Зажечь квазар";
        // Рукой зажигают из окна или меню, там всё и так видно. Уведомление нужно, когда квазар зажёгся сам.
        if (_mood == QuasarMood.On && !q.ByHand && q.Game is { } g)
        {
            var done = q.Report.Where(r => r.Status == StageStatus.Applied).ToDictionary(r => r.Id, r => r.Detail);
            var parts = new List<string>();
            if (done.TryGetValue("gpu-power", out var watts)) parts.Add(watts);
            if (done.ContainsKey("power")) parts.Add("игровой план питания");
            if (done.TryGetValue("screen", out var screen)) parts.Add(screen);
            Toast.Show("Квазар зажжён", $"{g.Game.Name}. {string.Join(", ", parts)}", Glyph.Quasar, null);
        }
        if (_mood == QuasarMood.Off && q.Report.Any(r => r.Status == StageStatus.Failed))
            Toast.Show("Проверьте настройки", "Квазар не смог применить или вернуть настройки. Подробности в разделе «Квазар».", Glyph.Ember, () => ShowWindow("quasar"));
        // Игра запущена: интерфейс выгружается, чтобы не занимать ни память, ни видеокарту.
        if (q.Game is not null) _window?.StepAside();
    }

    void OnRecorded(Session s)
    {
        var v = Verdict.Of(s);
        Toast.Show($"{s.GameName}: {s.Summary.Fps:0} FPS", $"{s.Seconds / 60} мин, 1 % кадров {s.Summary.Low1:0}. {v.Headline}", Glyph.Ember, () => ShowWindow("blackbox"));
    }

    void OnSessionEnding(object sender, Microsoft.Win32.SessionEndingEventArgs e) => _agent.Quasar.Extinguish();

    public void Quit()
    {
        _icon.Visible = false;
        _window?.Dispose();
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Microsoft.Win32.SystemEvents.SessionEnding -= OnSessionEnding;
            _icon.Dispose();
            _thread.Dispose();
        }
        base.Dispose(disposing);
    }

    sealed class NightRenderer() : ToolStripProfessionalRenderer(new Night())
    {
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) { e.TextColor = Glyph.Warm; base.OnRenderItemText(e); }

        sealed class Night : ProfessionalColorTable
        {
            static readonly Color Back = Color.FromArgb(16, 15, 17), Line = Color.FromArgb(48, 44, 42), Hover = Color.FromArgb(44, 34, 26);
            public override Color ToolStripDropDownBackground => Back;
            public override Color MenuBorder => Line;
            public override Color MenuItemBorder => Hover;
            public override Color MenuItemSelected => Hover;
            public override Color SeparatorDark => Line;
            public override Color SeparatorLight => Back;
        }
    }
}
