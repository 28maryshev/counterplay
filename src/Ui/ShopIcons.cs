using System.Collections.Concurrent;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Counterplay;

/// <summary>Значки магазина: классы и характеристики (assets/shop). Встроены, без сети.</summary>
public static class ShopIcons
{
    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new();

    public static ImageSource? Reset => Get("reset");
    public static ImageSource? Of(ItemCatalog.Class c) => Get(c.ToString().ToLowerInvariant());
    public static ImageSource? Of(ItemCatalog.Stat s) => Get(s.ToString().ToLowerInvariant());

    private static ImageSource? Get(string name) => Cache.GetOrAdd(name, static n =>
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri($"pack://application:,,,/Counterplay;component/assets/shop/{n}.png");
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    });
}
