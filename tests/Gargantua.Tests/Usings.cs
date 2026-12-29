global using Xunit;
using System.Runtime.CompilerServices;
using Gargantua.Core;

namespace Gargantua.Tests;

static class Setup
{
    /// Журнал и настройки проверок живут отдельно от настоящих.
    [ModuleInitializer]
    internal static void Isolate() => Home.Folder = Path.Combine(Path.GetTempPath(), "gargantua-tests", "home");
}
