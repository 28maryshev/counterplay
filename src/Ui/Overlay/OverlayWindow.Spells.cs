using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace Counterplay;

// Окно драфта — строка заклинаний призывателя: три самые ходовые пары,
// четвёртая от Counterplay AI под врагов (когда по ним набралась база игр), «Экспорт» и «D ⇄ F». Флеш стоит на той
// клавише, где был в прошлых играх (FlashSide).
public partial class OverlayWindow
{
    /// Номер пары Counterplay AI — всегда после трёх ходовых.
    private const int AiSpells = 3;

    private IReadOnlyList<SpellPair> _spellPairs = [];
    private SpellAdvisor.Advice? _spellAdvice;

    private int _spellSelected;
    internal int SelectedSpells => _spellSelected;
    private bool _spellTouched;   // выбрал сам — подбор, появившись, выбор не перехватит
    private bool _spellFlip;      // «D ⇄ F» для пары без Флеша

    // Пара, которую принял клиент, — она зелёная. null — ещё не отправляли.
    private (int Index, int D, int F)? _spellsDone;
    private bool _spellsBusy;

    // Обычный вид «Экспорта» заклинаний — тот же, что в разметке.
    private static readonly System.Windows.Media.Brush SpellsFill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x28, 0x36, 0xD6, 0xE7));
    private static readonly System.Windows.Media.Brush SpellsEdge = new SolidColorBrush(System.Windows.Media.Color.FromArgb(0x88, 0x36, 0xD6, 0xE7));

    /// Вопрос перед «D ⇄ F»; проверки отвечают за игрока.
    internal Func<string, bool>? AskSwap { get; set; }

    /// Отправленная пара стоит в клиенте до сих пор — игрок не поменял её там.
    private bool SpellsLive => _spellsDone is { } s && (_clientSpells is not { } now || now == (s.D, s.F));

    private void ResetSpells()
    {
        _spellSelected = 0;
        _spellTouched = _spellFlip = false;
        _spellsDone = null;
        _spellAdvice = null;
    }

    /// Пара по клавишам: Флеш на своей, без Флеша — как в данных или наоборот.
    private (int D, int F) OnKeys(int a, int b) =>
        a == FlashSide.Flash || b == FlashSide.Flash ? FlashSide.Arrange(a, b)
        : _spellFlip ? (b, a) : (a, b);

    /// Пара под номером, как она уйдёт в клиент. null — такой нет.
    internal (int D, int F)? SpellsAt(int index) =>
        index >= 0 && index < _spellPairs.Count && index < AiSpells ? OnKeys(_spellPairs[index].A, _spellPairs[index].B)
        : index == AiSpells && _spellAdvice is { } a ? OnKeys(a.A, a.B)
        : null;

    private void RenderSpells()
    {
        SpellPairs.Children.Clear();
        if (_runeStats is not { } stats) return;
        // Пар в данных нет — та, с которой играли показанную сборку.
        _spellPairs = SpellAdvisor.Best(stats.SpellPairs.Count > 0 ? stats.SpellPairs
            : [.. stats.Builds.Where(b => b.Spells.Count >= 2)
                  .Select(b => new SpellPair(b.Spells[0], b.Spells[1], b.Games, b.Winrate))]);
        SpellsBar.Visibility = _spellPairs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_spellPairs.Count == 0) return;

        var troll = stats.Troll is not null;
        var was = _spellAdvice;
        var enemies = _lastDraft?.TheirTeam.Select(p => p.EffectiveChampionId).Where(x => x != 0).Distinct().ToList() ?? [];
        _spellAdvice = !troll && DraftProgress().Done ? SpellAdvisor.Pick(stats.SpellVs, enemies) : null;
        // Владелец (31.12): пара Counterplay AI появляется, «когда наберётся нужная
        // база». Нет её — нет и места под пару; пики ещё идут — место ждёт.
        var ai = !troll && stats.SpellVs is not null && (_spellAdvice is not null || !DraftProgress().Done);
        // Подбор пришёл и советует другое — выбираем его, как и у рун; но не
        // поверх выбора игрока и не поверх уже отправленного.
        if (was is null && _spellAdvice is { Foes.Count: > 0 } && !_spellTouched && _spellsDone is null)
            _spellSelected = AiSpells;
        if (SpellsAt(_spellSelected) is null) _spellSelected = 0;

        for (var i = 0; i < _spellPairs.Count; i++) SpellPairs.Children.Add(SpellCard(i, _spellPairs[i]));
        if (ai) SpellPairs.Children.Add(SpellCard(AiSpells, null));

        // Выбрана ровно та пара, что уже в клиенте, — зелёная и сама кнопка
        // (владелец, 31.12). Другая пара или «D ⇄ F» — снова обычная.
        var sent = SpellsLive && SpellsAt(_spellSelected) is { } k && _spellsDone == (_spellSelected, k.D, k.F);
        SpellsExportBtn.Background = sent ? LoadoutUi.GreenDim : SpellsFill;
        SpellsExportBtn.BorderBrush = sent ? LoadoutUi.Green : SpellsEdge;
        SpellsExportText.Foreground = sent ? LoadoutUi.Green : LoadoutUi.Strong;
        SpellsExportText.Text = Loc.T(_spellsBusy ? "own.sending" : "runes.export");
        SwapKeysBtn.ToolTip = Loc.T("own.swapAsk");
    }

    private Border SpellCard(int index, SpellPair? pair)
    {
        var keys = SpellsAt(index);
        var done = SpellsLive && keys is { } k && _spellsDone == (index, k.D, k.F);
        var on = index == _spellSelected && keys is not null;
        var row = LoadoutUi.Row(SpellFace(keys?.D, "D"), SpellFace(keys?.F, "F"));
        if (pair is not null)
        {
            var wr = LoadoutUi.Text(pair.Winrate.ToString("0.0") + "%", 12, done ? LoadoutUi.Green : LoadoutUi.Strong, bold: true);
            wr.Margin = new Thickness(3, 0, 0, 0);
            row.Children.Add(wr);
        }
        else row.Children.Add(SpellAiMark(ready: keys is not null));

        var card = new Border
        {
            Child = row, Tag = index, CornerRadius = new CornerRadius(7), Padding = new Thickness(6, 4, 7, 4),
            Margin = new Thickness(0, 0, 6, 0), BorderThickness = new Thickness(1.5),
            Background = done ? LoadoutUi.GreenDim : on ? RuneOnFill : RuneOffFill,
            BorderBrush = done ? LoadoutUi.Green : on ? RuneOnEdge : RuneOffEdge,
            Cursor = keys is null ? System.Windows.Input.Cursors.Arrow : System.Windows.Input.Cursors.Hand,
        };
        card.ToolTip = index == AiSpells
            ? new System.Windows.Controls.ToolTip
              {
                  Content = SpellAiTip(keys is null ? null : _spellAdvice, OnKeys),
                  ContentTemplate = (DataTemplate)RunesBar.FindResource("SpellAiTip"),
              }
            : SpellTip(keys, pair);
        ToolTipService.SetShowDuration(card, 30000);
        LoadoutUi.OnClick(card, () => ChooseSpells(index));
        return card;
    }

    private static string SpellTip((int D, int F)? keys, SpellPair? pair)
    {
        if (keys is not { } k) return "";
        var names = $"D — {SpellIcons.NameOf(k.D)}\nF — {SpellIcons.NameOf(k.F)}";
        if (pair is not null) return $"{names}\n{Loc.T("runes.tipBase", pair.Winrate.ToString("0.0"), pair.Games.ToString("N0"))}";
        return names;
    }

    /// Заклинание с буквой клавиши в углу; пустая рамка — подбора ещё нет.
    private static Grid SpellFace(int? id, string key)
    {
        var g = new Grid { Width = 26, Height = 26, Margin = new Thickness(0, 0, 3, 0) };
        if (id is null)
        {
            g.Children.Add(new Border { BorderBrush = SkelEdge, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Background = SkelFill });
            return g;
        }
        var img = new Image { Source = SpellIcons.Icon(id.Value) };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        g.Children.Add(img);
        g.Children.Add(new Border
        {
            Background = LoadoutUi.Field, CornerRadius = new CornerRadius(3), Padding = new Thickness(2, 0, 2, 0),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Child = LoadoutUi.Text(key, 8, LoadoutUi.Strong, bold: true),
        });
        return g;
    }

    internal void ChooseSpells(int index)
    {
        if (SpellsAt(index) is null) return;
        _spellSelected = index;
        _spellTouched = true;
        RenderSpells();
    }

    private void ExportSpells_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _ = ExportSpellsAsync();
    }

    internal async Task ExportSpellsAsync()
    {
        if (_spellsBusy || ApplySpellsHandler is null || SpellsAt(_spellSelected) is not { } k) return;
        var (index, champ) = (_spellSelected, _runeChampId);
        _spellsBusy = true;
        SpellsExportText.Text = Loc.T("own.sending");
        try
        {
            var got = await ApplySpellsHandler([k.D, k.F]);
            if (champ != _runeChampId) return;   // драфт ушёл дальше — ответ уже не про это
            // Прошлых игр не видно — сторону Флеша отправка узнала у клиента.
            if (got == Sent.Ok && SpellsAt(index) is { } sent) { _spellsDone = (index, sent.D, sent.F); _clientSpells = null; }
            ShowSent(got, null, "own.refusedSpells");
        }
        finally { _spellsBusy = false; RenderSpells(); }
    }

    private void SwapKeys_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        SwapKeys();
    }

    /// «D ⇄ F»: до подтверждения ничего не меняется. Сторону Флеша запоминаем.
    internal void SwapKeys()
    {
        if (_spellsBusy || SpellsAt(_spellSelected) is not { } k) return;
        // Пара уже в клиенте — меняем и там: иначе игрок вошёл бы со старыми клавишами.
        var there = _spellsDone == (_spellSelected, k.D, k.F);
        var flash = k.D == FlashSide.Flash || k.F == FlashSide.Flash;
        var (from, to) = k.D == FlashSide.Flash ? ("D", "F") : ("F", "D");
        var text = Loc.T("own.swapAsk") + "\n\n" + (flash
            ? Loc.T("own.swapFlash", SpellIcons.NameOf(FlashSide.Flash), from, to)
            : Loc.T("own.swapPair", SpellIcons.NameOf(k.D), SpellIcons.NameOf(k.F)))
            + (there ? "\n" + Loc.T("own.swapNow") : "");
        var yes = AskSwap is { } ask ? ask(text) : ConfirmWindow.Ask(text, Loc.T("own.swapYes"), Loc.T("own.cancel"), this);
        if (!yes) return;
        if (flash) FlashSide.SetManual(to == "D" ? 1 : 2, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        else _spellFlip = !_spellFlip;
        RenderSpells();
        if (there) _ = ExportSpellsAsync();
    }
}
