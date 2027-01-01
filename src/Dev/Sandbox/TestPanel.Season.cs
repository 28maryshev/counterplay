using System.Windows;
using Button = System.Windows.Controls.Button;

namespace Counterplay;

// Панель песочницы — «Новый сезон»: переход по шагам, по нажатию на шаг.
sealed partial class TestPanel
{
    private readonly Button _seasonBtn = new();

    // 0 — обычный профиль; 1 — сезон кончился, пусто; 2 — отборочная сыграна;
    // 3 — шесть игр.
    private int _seasonStep;

    private static readonly string[] SeasonSteps =
        ["Новый сезон", "Сезон: пусто ▸", "Сезон: Iron IV ▸", "Сезон: 6 игр ▸"];

    private void InitSeasonButton()
    {
        StyleButton(_seasonBtn, SeasonSteps[0],
            "Смена сезона по шагам на выбранном профиле: первый день без игр → отборочная и Iron IV → "
            + "шесть игр с большими LP → обратно. Журнал не меняется", BtnKind.Plain);
        _seasonBtn.Margin = new Thickness(8, 0, 0, 0);
        _seasonBtn.Padding = new Thickness(10, 1, 10, 1);   // не выше списка профилей рядом
        _seasonBtn.Click += (_, _) => NextSeasonStep();
    }

    private void NextSeasonStep()
    {
        if (_seasonStep == SeasonSteps.Length - 1) { ApplyProfileScenario(); return; }
        if (_seasonStep == 0)
        {
            SetStage(TestStage.Ready);
            SessionTracker.SeasonPreview = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            SessionTracker.DropCache();
        }
        _seasonStep++;
        _seasonBtn.Content = SeasonSteps[_seasonStep];
        // Пустой экран у аккаунта из журнала — настоящим расчётом, как в бою.
        var stored = _dataAccount is null ? null : SessionTracker.StoredView(_dataAccount);
        _overlay.ShowSession(_seasonStep == 1 && stored is not null
            ? stored : TestMode.SeasonSession(stored?.Nick ?? "TestSummoner", _seasonStep));
        _overlay.SetChampsPreview(_seasonStep switch
        {
            2 => TestMode.FirstGameChamps,
            3 => TestMode.FiveGamesChamps,
            _ => null,
        });
    }

    private void LeaveSeason()
    {
        if (_seasonStep == 0) return;
        _seasonStep = 0;
        _seasonBtn.Content = SeasonSteps[0];
        SessionTracker.SeasonPreview = null;
        SessionTracker.DropCache();
    }
}
