using System.Windows;
using System.Windows.Media;
using Brush = System.Windows.Media.Brush;

namespace Counterplay;

/// <summary>
/// Тег карточки пика: плашка со значком и текстом с цифрой («Линия +1,3%»).
/// Цвет — по знаку: зелёный за пик, красный против. Объяснение — в подсказке.
/// Strength (0…1) — сила тега среди показанных того же вида и цвета: от неё
/// яркость текста, рамки и заливки; у самого сильного — 1. Glow — мягкое
/// свечение своего цвета у лидера во всю силу, у остальных null.
/// </summary>
public sealed record TagVm(string Kind, int Sign, Geometry? Glyph, string Text, string Tip, Brush Fg, Brush Bg, Brush Border,
                           double Value, double Strength, System.Windows.Media.Effects.Effect? Glow)
{
    // Сборка тролл-пика (режим «Тролл-пики»): три ключевых предмета иконками
    // на самом теге, вся сборка с названиями и кейстоун — в подсказке. У
    // прочих тегов пусто, и шаблон их не рисует.
    public IReadOnlyList<ImageSource?> KeyIcons { get; init; } = [];
    public IReadOnlyList<TagItemVm> BuildItems { get; init; } = [];
    public TagItemVm? Keystone { get; init; }
    public string BuildHead { get; init; } = "";
    public string KeystoneHead { get; init; } = "";
    public string Foot { get; init; } = "";

    public Visibility KeyIconsVis  => KeyIcons.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility BuildVis     => BuildItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility KeystoneVis  => Keystone is not null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FootVis      => Foot.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
}

/// Предмет или руна в подсказке тега: иконка и название.
public sealed record TagItemVm(ImageSource? Icon, string Name);

/// <summary>
/// Иконка карточки пика: линейный значок цветом знака, имя и фраза — в
/// подсказке. Faded — признак есть почти у всех кандидатов: иконка бледнеет,
/// а не пропадает, и Note объясняет почему.
/// </summary>
public sealed record IconVm(Geometry? Glyph, Brush Fg, string Title, string Tip, bool Faded, string Note)
{
    public double     Opacity        => Faded ? 0.38 : 1.0;
    public Visibility NoteVisibility => Note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
}
