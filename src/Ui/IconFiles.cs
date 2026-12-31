using System.IO;
using System.Net.Http;
using System.Windows.Media.Imaging;

namespace Counterplay;

/// <summary>
/// Картинки с Data Dragon: скачать в фоне и прочитать с диска. Окно «Выбрать
/// самому» показывает их сотнями — качать по одной на отрисовке значило бы
/// заморозить окно посреди драфта.
/// </summary>
internal static class IconFiles
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    /// Докачать недостающие файлы. Неудача одной — не беда: останется подпись.
    public static async Task FetchAsync(IEnumerable<(string File, string Url)> all, CancellationToken ct)
    {
        var missing = all.Where(x => !File.Exists(x.File)).DistinctBy(x => x.File).ToList();
        await Parallel.ForEachAsync(missing, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct },
            async (x, t) =>
            {
                try
                {
                    var bytes = await Http.GetByteArrayAsync(x.Url, t);
                    Directory.CreateDirectory(Path.GetDirectoryName(x.File)!);
                    // Через соседний файл: окно может читать картинку прямо сейчас.
                    var tmp = $"{x.File}.{Guid.NewGuid():N}.tmp";
                    await File.WriteAllBytesAsync(tmp, bytes, t);
                    File.Move(tmp, x.File, overwrite: true);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !t.IsCancellationRequested) { }
            });
    }

    /// Картинка с диска; null — файла (ещё) нет.
    public static BitmapImage? Read(string file, int width = 0)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var ms = new MemoryStream(File.ReadAllBytes(file));
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.StreamSource = ms;
            if (width > 0) bmp.DecodePixelWidth = width;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }
}
