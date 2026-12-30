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
    QuasarMood _mood, _shown;

    public Shell(Agent agent, Options options)
    {
        (_agent, _options) = (agent, options);
        _ = _thread.Handle; // привязывает к потоку окна, чтобы события агента приходили сюда

        _quasarItem = new("Зажечь квазар", null, async (_, _) => await SwitchQuasar(_shown)) { Enabled = false };
        var menu = new ContextMenuStrip { ShowImageMargin = false, Renderer = new NightRenderer(), Font = new("Segoe UI", 9.5f) };
        menu.Opening += (_, _) => PrepareMenu();
        menu.Items.AddRange([new ToolStripMenuItem("Открыть Гаргантюа", null, (_, _) => ShowWindow()) { Font = new(menu.Font, FontStyle.Bold) }, _quasarItem, new ToolStripSeparator(), new ToolStripMenuItem("Выход", null, (_, _) => Quit())]);
        _icon = new() { Icon = _calm, Text = "Гаргантюа", ContextMenuStrip = menu, Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };

        agent.Quasar.Changed += () =>
        {
            // Даже короткая попытка Off → Igniting → Off должна донести причину отказа.
            var mood = agent.Quasar.Mood;
            Post(() => OnQuasar(mood));
        };
        agent.Quasar.Recorded += s => Post(() => OnRecorded(s));
        agent.Watcher.Started += _ => Post(() => _window?.StepAside());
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

    void PrepareMenu()
    {
        _shown = _agent.Quasar.Mood;
        (_quasarItem.Text, _quasarItem.Enabled) = _shown switch
        {
            QuasarMood.On => ("Погасить квазар", true),
            QuasarMood.Igniting => ("Квазар разгорается…", false),
            QuasarMood.Extinguishing => ("Квазар гаснет…", false),
            _ when _agent.IsBusy => ("Квазар занят", false),
            _ when _agent.Settings.Error is not null => ("Квазар: проверьте настройки", false),
            _ when !_agent.Quasar.Engine.CanIgnite => ("Квазар: проверьте журнал отката", false),
            _ => ("Зажечь квазар", true),
        };
    }

    async Task SwitchQuasar(QuasarMood shown)
    {
        // Пока меню открыто, автопрофиль может переключиться. Не меняем смысл уже показанной команды.
        _quasarItem.Enabled = false;
        var q = _agent.Quasar;
        if (shown != q.Mood) return;
        try
        {
            if (shown == QuasarMood.On) await Task.Run(q.Extinguish);
            else if (shown == QuasarMood.Off)
            {
                await Task.Run(_agent.Ignite);
                if (!_thread.IsDisposed && q.Mood == QuasarMood.Off && q.Report.Count > 0 && q.Report.All(r => r.Status == StageStatus.Skipped))
                    Toast.Show("Железо без изменений", "Все ступени пропущены. Причины указаны в разделе «Квазар».", Glyph.Ember, () => ShowWindow("quasar"));
            }
        }
        catch (Exception e)
        {
            Log.Write($"Квазар из трея: {e}");
            if (!_thread.IsDisposed) Toast.Show("Не удалось переключить квазар", e.Message, Glyph.Ember, () => ShowWindow("quasar"));
        }
    }

    void OnQuasar(QuasarMood mood)
    {
        var q = _agent.Quasar;
        if (mood == _mood) return;
        _mood = mood;
        if (_mood != q.Mood) return;
        _icon.Icon = _mood == QuasarMood.On ? _burning : _calm;
        _icon.Text = _mood switch
        {
            QuasarMood.On => "Гаргантюа: квазар горит",
            QuasarMood.Igniting => "Гаргантюа: квазар разгорается",
            QuasarMood.Extinguishing => "Гаргантюа: квазар гаснет",
            _ => "Гаргантюа",
        };
        if (_shown != _mood) _quasarItem.Enabled = false;
        // Рукой зажигают из окна или меню, там всё и так видно. Уведомление нужно, когда квазар зажёгся сам.
        if (_mood == QuasarMood.On && !q.ByHand && q.Game is { } g)
        {
            var report = q.Report;
            var done = report.Where(r => r.Status == StageStatus.Applied).ToDictionary(r => r.Id, r => r.Detail);
            var failed = report.Any(r => r.Status == StageStatus.Failed);
            var parts = new List<string>();
            if (done.TryGetValue("gpu-clocks", out var clocks)) parts.Add(clocks);
            if (done.TryGetValue("gpu-power", out var watts)) parts.Add(watts);
            if (done.ContainsKey("power")) parts.Add("план питания");
            if (done.TryGetValue("screen", out var screen)) parts.Add(screen);
            var title = failed ? "Есть ошибки" : "Квазар зажжён";
            var text = string.Join(", ", parts) + (failed ? ". См. «Квазар»." : "");
            Toast.Show($"{title}: {g.Game.Name}", text, failed ? Glyph.Ember : Glyph.Quasar, failed ? () => ShowWindow("quasar") : null);
        }
        if (_mood == QuasarMood.Off && q.Report.Any(r => r.Status == StageStatus.Failed))
            Toast.Show("Проверьте настройки", "Квазар не смог применить или вернуть настройки. Подробности в разделе «Квазар».", Glyph.Ember, () => ShowWindow("quasar"));
    }

    void OnRecorded(Session s)
    {
        var v = Verdict.Of(s);
        Toast.Show($"{s.GameName}: {s.Summary.Fps:0} FPS", $"{s.ActiveSeconds / 60} мин игры, 1 % медленных — {s.Summary.Low1:0} FPS. {v.Headline}", Glyph.Ember, () => ShowWindow("blackbox"));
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
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Glyph.Warm : Color.FromArgb(167, 162, 156);
            base.OnRenderItemText(e);
        }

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
