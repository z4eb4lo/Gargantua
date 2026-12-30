using System.Text.Json;
using Gargantua.Core;
using Gargantua.Core.Quasar;
using Gargantua.Tests.Devour;

namespace Gargantua.Tests.Host;

[CollectionDefinition("Изолированный агент", DisableParallelization = true)]
public sealed class AgentCollection;

[Collection("Изолированный агент")]
public class SettingsBridgeTests : OnDisk
{
    // У агента собственный каталог и пустая библиотека. Наблюдатель игр не запускаем.
    async Task Isolated(Func<Agent, Task> test)
    {
        var saved = Home.Folder;
        try
        {
            Home.Folder = Root;
            using var agent = new Agent(At("Game.exe"));
            await test(agent);
        }
        finally { Home.Folder = saved; }
    }

    static async Task<JsonElement> Ask(Agent agent, string command, bool preview = false)
    {
        var reply = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var bridge = new Bridge(agent, json =>
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("reply", out _)) reply.TrySetResult(doc.RootElement.Clone());
        }, _ => { }, preview);
        bridge.Receive(JsonSerializer.Serialize(new { id = 1, cmd = command, args = new { } }));
        return await reply.Task.WaitAsync(TimeSpan.FromSeconds(10), Stop);
    }

    [Fact]
    public async Task Broken_preferences_put_the_normal_window_into_preview_and_explain_recovery()
    {
        Put("settings.json", "{");
        await Isolated(async agent =>
        {
            var hello = (await Ask(agent, "hello")).GetProperty("data");
            Assert.True(hello.GetProperty("preview").GetBoolean());
            Assert.Contains("settings.json", hello.GetProperty("settingsError").GetString());
            Assert.False(hello.GetProperty("settings").GetProperty("quasar").GetProperty("record").GetBoolean());
        });
    }

    [Fact]
    public async Task Broken_preferences_block_even_direct_requests_before_cleanup_or_editing()
    {
        var path = Put("settings.json", "null");
        await Isolated(async agent =>
        {
            foreach (var cmd in new[] { "devour", "ignore", "forgive", "settings" })
            {
                var response = await Ask(agent, cmd);
                Assert.Contains("settings.json", response.GetProperty("error").GetString());
            }
        });
        Assert.Equal("null", File.ReadAllText(path));
    }

    [Fact]
    public async Task Ignition_from_the_tray_is_blocked_when_preferences_are_unavailable()
    {
        Put("settings.json", "{}");
        await Isolated(agent =>
        {
            Assert.All(agent.Quasar.Engine.Stages, s => Assert.Contains(s.Id, agent.Settings.Quasar.Off));
            Assert.Throws<InvalidOperationException>(agent.Ignite);
            Assert.Equal(QuasarMood.Off, agent.Quasar.Mood);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Resetting_exclusions_waits_for_an_idle_agent_and_preserves_every_other_setting()
    {
        var path = At("settings.json");
        new AppSettings { Ignored = ["6543210987654321"], Sound = false }.Save(path);
        await Isolated(async agent =>
        {
            var denied = await Ask(agent, "forgive", preview: true);
            Assert.Contains("просмотра", denied.GetProperty("error").GetString());
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var finish = new ManualResetEventSlim();
            var busy = Task.Run(() => agent.Alone("скан", _ =>
            {
                started.SetResult();
                return finish.Wait(TimeSpan.FromSeconds(15), Stop);
            }), Stop);
            try
            {
                await started.Task.WaitAsync(TimeSpan.FromSeconds(5), Stop);
                var blocked = await Ask(agent, "forgive");
                Assert.Contains("скан", blocked.GetProperty("error").GetString());
                Assert.Single(AppSettings.Load(path).Ignored);
            }
            finally { finish.Set(); await busy; }
            var ok = await Ask(agent, "forgive");
            Assert.Empty(ok.GetProperty("data").GetProperty("ignored").EnumerateArray());
            Assert.Empty(AppSettings.Load(path).Ignored);
            Assert.False(AppSettings.Load(path).Sound);
        });
    }
}
