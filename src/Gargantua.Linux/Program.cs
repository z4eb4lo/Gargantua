using System.Diagnostics;
using System.Net;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;
using Gargantua.Core;

namespace Gargantua;

/// Хост Linux: локальный сервер с встроенным интерфейсом и мостом по WebSocket вместо WebView2.
/// Один экземпляр: занятый порт означает, что программа уже работает, — тогда только открываем окно браузера.
static class Program
{
    const int Port = 47615;
    static readonly string Url = $"http://127.0.0.1:{Port}/";

    static async Task Main(string[] args)
    {
        if (args.Contains("--quit")) { await AskRunningToQuit(); return; }

        HttpListener listener;
        try
        {
            listener = new() { IgnoreWriteExceptions = true };
            listener.Prefixes.Add(Url);
            listener.Start();
        }
        catch (Exception e)
        {
            Log.Write($"Вторая попытка запуска: {e.Message}");
            if (!args.Contains("--tray")) OpenBrowser();
            return;
        }

        using var agent = new Agent();
        agent.Start();
        void Quit()
        {
            try { agent.Quasar.Extinguish(); }
            catch (Exception e) { Log.Write($"Гашение квазара: {e.Message}"); }
            Environment.Exit(0);
        }

        using var tray = new Tray(OpenBrowser, Quit);
        if (!args.Contains("--tray")) OpenBrowser();

        while (true)
        {
            var context = await listener.GetContextAsync();
            _ = Task.Run(() => Handle(context, agent, Quit));
        }
    }

    static void OpenBrowser()
    {
        try { Process.Start("xdg-open", $"\"{Url}\"")?.Dispose(); }
        catch (Exception e) { Log.Write($"Браузер: {e.Message}"); }
    }

    static async Task AskRunningToQuit()
    {
        try
        {
            using var socket = new ClientWebSocket();
            await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{Port}/bridge"), CancellationToken.None);
            await socket.SendAsync(
                Encoding.UTF8.GetBytes("""{"id":1,"cmd":"window","args":{"action":"quit"}}"""),
                WebSocketMessageType.Text, true, CancellationToken.None);
        }
        catch (Exception e) { Log.Write($"Запрос на выход: {e.Message}"); }
    }

    static async Task Handle(HttpListenerContext context, Agent agent, Action quit)
    {
        var path = context.Request.Url!.AbsolutePath;
        try
        {
            if (path == "/bridge" && context.Request.IsWebSocketRequest) await Bridge(context, agent, quit);
            else await Serve(context, path);
        }
        catch (Exception e) { Log.Write($"Запрос {path}: {e.Message}"); }
    }

    /// Каждое подключение — свой мост: вкладки и перезагрузки не мешают друг другу.
    static async Task Bridge(HttpListenerContext context, Agent agent, Action quit)
    {
        var socket = (await context.AcceptWebSocketAsync(null)).WebSocket;
        using var link = new Link(socket);
        using var bridge = new Bridge(agent, link.Send, action => { if (action == "quit") quit(); }, preview: false);
        await link.Receive(bridge);
    }

    sealed class Link(WebSocket socket) : IDisposable
    {
        readonly SemaphoreSlim _send = new(1, 1);

        public void Dispose() => _send.Dispose();

        public void Send(string text)
        {
            _send.Wait();
            try { socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None).GetAwaiter().GetResult(); }
            finally { _send.Release(); }
        }

        public async Task Receive(Bridge bridge)
        {
            var buffer = new byte[16 * 1024];
            var message = new StringBuilder();
            while (socket.State == WebSocketState.Open)
            {
                var part = await socket.ReceiveAsync(buffer, CancellationToken.None);
                if (part.MessageType == WebSocketMessageType.Close) break;
                message.Append(Encoding.UTF8.GetString(buffer, 0, part.Count));
                if (part.EndOfMessage) { bridge.Receive(message.ToString()); message.Clear(); }
            }
            try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None); }
            catch (Exception e) { Log.Write($"Мост: {e.Message}"); }
        }
    }

    static readonly Lazy<Dictionary<string, string>> Resources = new(() =>
        Assembly.GetExecutingAssembly().GetManifestResourceNames()
            .Where(n => n.StartsWith("ui", StringComparison.Ordinal))
            .ToDictionary(n => n.Replace('\\', '/')[3..], n => n));

    static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".woff2"] = "font/woff2",
        [".glb"] = "model/gltf-binary",
    };

    static async Task Serve(HttpListenerContext context, string path)
    {
        var response = context.Response;
        var name = path is "/" or "" ? "index.html" : path.TrimStart('/');
        if (!Resources.Value.TryGetValue(name, out var resource)) { response.StatusCode = 404; response.Close(); return; }
        using var input = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)!;
        var body = await ReadAll(input);
        if (name.EndsWith(".html", StringComparison.OrdinalIgnoreCase)) body = Encoding.UTF8.GetBytes(Inject(Encoding.UTF8.GetString(body)));
        response.ContentType = Types.TryGetValue(Path.GetExtension(name), out var type) ? type : "application/octet-stream";
        response.ContentLength64 = body.Length;
        await response.OutputStream.WriteAsync(body);
        response.Close();
    }

    static async Task<byte[]> ReadAll(Stream stream)
    {
        using var output = new MemoryStream();
        await stream.CopyToAsync(output);
        return output.ToArray();
    }

    /// Подставной движок WebView2: интерфейс думает, что говорит с окном программы, а на самом деле — с WebSocket-мостом.
    const string Shim = """
        <script>
        (() => {
          const queue = [];
          let socket = null, handler = null;
          const send = message => {
            if (socket && socket.readyState === WebSocket.OPEN) socket.send(JSON.stringify(message));
            else queue.push(message);
          };
          window.chrome = { webview: {
            postMessage: send,
            addEventListener: (type, fn) => {
              handler = event => fn({ data: JSON.parse(event.data) });
              if (socket) socket.onmessage = handler;
            },
          } };
          const connect = () => {
            socket = new WebSocket(`ws://${location.host}/bridge`);
            socket.onmessage = handler;
            socket.onopen = () => { while (queue.length) socket.send(queue.shift()); };
            socket.onclose = () => setTimeout(connect, 1000);
          };
          connect();
        })();
        </script>
        """;

    static string Inject(string html)
    {
        var index = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
        return index < 0 ? html : html[..index] + Shim + html[index..];
    }
}