using System.Diagnostics;
using System.Text;

namespace Counterplay.Tests;

/// <summary>
/// Сборка из терминала VS Code не зовёт задачу C# Dev Kit.
///
/// 7 декабря песочница перестала запускаться: <c>dotnet run -- test</c> в
/// терминале VS Code падал на сборке с MSB4062. Расширение C# Dev Kit
/// (11.12.6) кладёт в каждый терминал <c>CustomAfterMicrosoftCommonTargets</c>
/// со своими целями и <c>EnableProjectDataOnBuild=true</c>: после компиляции
/// запускается его задача, собранная под .NET 10, а MSBuild SDK 8 её не грузит.
/// Корневой <c>Directory.Build.props</c> выключает этот флаг для всех проектов.
///
/// Проверка вычисляет проекты (без сборки) с той же переменной, что ставит
/// расширение, и ждёт, что сборка видит <c>false</c>. Главный проект и одна
/// проверка: свойство приходит по папке, а не из файла проекта.
/// </summary>
internal static class Program
{
    private static int _fails;

    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.WriteLine("Сборка из терминала VS Code (C# Dev Kit)");

        var root = FindRoot();
        if (root is null)
        {
            Console.WriteLine("  ✗ не нашёл Counterplay.csproj выше папки проверки");
            return 1;
        }

        foreach (var project in new[]
                 {
                     "Counterplay.csproj",
                     Path.Combine("tests", "SandboxRunes", "SandboxRunes.csproj"),
                 })
        {
            var value = Evaluate(Path.Combine(root, project), "EnableProjectDataOnBuild");
            Check(value == "false",
                $"{project}: EnableProjectDataOnBuild = «{value}»",
                "с переменной расширения сборка зовёт его задачу после компиляции и падает "
                + "(MSB4062): нет корневого Directory.Build.props или он не ставит false");
        }

        Console.WriteLine(_fails == 0 ? "Всё в порядке" : $"Падений: {_fails}");
        return _fails == 0 ? 0 : 1;
    }

    /// <summary>Значение свойства после вычисления проекта, как в терминале VS Code.</summary>
    private static string Evaluate(string project, string property)
    {
        var psi = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("msbuild");
        psi.ArgumentList.Add(project);
        psi.ArgumentList.Add($"-getProperty:{property}");
        psi.ArgumentList.Add("-nologo");
        // Ровно то, что расширение кладёт в окружение терминала. Пути на его
        // цели не нужно: вопрос в том, включится ли его задача.
        psi.Environment["EnableProjectDataOnBuild"] = "true";

        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEnd();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0)
            return $"ошибка {p.ExitCode}: {(stdout + stderr).Trim()}";
        return stdout.Trim();
    }

    private static string? FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Counterplay.csproj")))
                return dir.FullName;
        return null;
    }

    private static void Check(bool ok, string what, string why)
    {
        Console.WriteLine(ok ? $"  ✓ {what}" : $"  ✗ {what} — {why}");
        if (!ok) _fails++;
    }
}
