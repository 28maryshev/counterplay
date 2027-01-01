namespace Counterplay;

/// <summary>Блок набора предметов в магазине игры (<see cref="RunesImporter.ReadySet"/>).</summary>
/// <param name="Kind">Что за блок: название игрок в своей странице меняет, а это — нет.</param>
/// <param name="Title">Ключ подписи.</param>
internal sealed record SetBlock(string Kind, string Title, IReadOnlyList<int> Items)
{
    public const string Start = "start", Parts = "parts", Core = "core", Alt = "alt";
}
