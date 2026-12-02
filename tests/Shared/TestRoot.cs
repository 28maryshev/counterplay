using System;
using System.IO;

namespace Counterplay;

/// <summary>
/// Своя папка проверки вместо папки игрока (%APPDATA%\Counterplay).
///
/// Звать ПЕРВОЙ строкой Main — до любого обращения к хранилищам: язык
/// (`Loc.SetLanguage` пишет settings.json), настройки интерфейса (ui.json),
/// окна (кэш объявлений notice.json), журнал игр. 02.12.2026 четырнадцать
/// проверок без подмены переписали за прогон ui.json, notice.json и
/// settings.json владельца; на машине с английской программой она после
/// прогона стала бы русской. «Сохранить и вернуть» не годится: откатывает
/// правки работающей рядом программы.
///
/// База матчей — настоящая, только чтение (`DataDb.DirOverride`). Справочник
/// имён (ddragon) — копией к себе: без него в выводе номера вместо имён.
/// Папка проверки каждый запуск начинается пустой — состояние от прошлого
/// раза делает проверку неповторяемой.
///
/// tests/PlayerData следит, чтобы проверка не трогала хранилища до подмены.
/// </summary>
internal static class TestRoot
{
    /// Настоящая папка игрока — только читать.
    public static string Player => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Counterplay");

    public static string Use(string name)
    {
        var root = Path.Combine(Path.GetTempPath(), "counterplay-test-root", name);
        try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { /* занято — поверх */ }
        Directory.CreateDirectory(root);
        AppPaths.RootOverride = root;
        DataDb.DirOverride = Player;
        var dd = Path.Combine(Player, "ddragon");
        if (Directory.Exists(dd))
        {
            var mine = Path.Combine(root, "ddragon");
            Directory.CreateDirectory(mine);
            foreach (var f in Directory.EnumerateFiles(dd))
                File.Copy(f, Path.Combine(mine, Path.GetFileName(f)), overwrite: true);
        }
        return root;
    }
}
