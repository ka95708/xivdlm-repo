using System.Collections.Generic;
using System.Linq;
using AetherKit.Game;

namespace AetherKit.UI;

/// <summary>工具列上的一張卡片：滑過展開面板。Columns = 面板裡的欄，每欄由上到下幾個分區。</summary>
public sealed class Card
{
    public Card(string label, uint icon, bool grayIcon, params Section[][] columns)
    {
        Face = new ActionItem { Label = label, IconId = icon, Grayscale = grayIcon };
        Columns = columns;
    }

    public ActionItem Face { get; }

    public Section[][] Columns { get; }

    public IEnumerable<Section> Sections => Columns.SelectMany(c => c);
}

/// <summary>
/// 工具列的內容，寫死在這裡。要加按鈕、換位置就改這個檔案，重新建置。
/// 只有「拖進自訂區的套裝與情感動作」和工具列位置存在設定檔（TopBarConfig）。
/// </summary>
public static class ToolbarLayout
{
    /// <summary>`（反引號）：切換自動循環。</summary>
    private static readonly Hotkey AutoKey = new() { Key = 0xC0, BlocksGame = true };

    public static Card[] Build(Plugin plugin, RotationControl rotation)
    {
        string? RotationBlocked() => rotation.Switching ? "切換中…"
            : rotation.Active == RotationChoice.None ? "沒有載入循環插件（Wrath／RSR）"
            : null;

        return new[]
        {
            new Card(string.Empty, 61529, true,
                new Section[]
                {
                    new FixedSection("插件",
                        new CommandCell("Dalamud", "/xlplugins"),
                        new CommandCell("AetherKit", "/aetherkit"),
                        new CommandCell("Artisan", "/artisan"),
                        new CommandCell("GatherBuddy", "/gbr"),
                        new CommandCell("Questionable", "/qst"))
                },
                new Section[]
                {
                    new FixedSection("開關",
                        new SwitchCell("隱藏玩家",
                            () => plugin.IsEnabled(plugin.HideOthers),
                            on => Services.Framework.RunOnFrameworkThread(() => plugin.SetEnabled(plugin.HideOthers, on))))
                }),

            new Card("戰鬥", 0, false,
                new Section[]
                {
                    new FixedSection("戰鬥功能",
                        new SwitchCell("Auto", () => rotation.AutoOn, rotation.SetAuto, RotationBlocked, AutoKey),
                        new SwitchCell("AI", () => rotation.AiOn, rotation.SetAi,
                            () => rotation.AiOn == null ? "BossMod 沒有載入" : null),
                        new ChoiceCell("選目標", new[] { "最近", "手動" }, () => rotation.Targeting, rotation.SetTargeting,
                            () => rotation.Switching ? "切換中…"
                                : rotation.Active == RotationChoice.Rsr ? "RSR 的選目標請在 RSR 裡設定"
                                : rotation.Active != RotationChoice.Wrath ? "Wrath 沒有載入"
                                : null)),
                    new FixedSection("循環插件",
                        new ChoiceCell(string.Empty, new[] { "關", "Wrath", "RSR" }, () => (int)rotation.Active,
                            i => rotation.Choose((RotationChoice)i),
                            () => rotation.Switching ? "切換中…" : null))
                },
                new Section[]
                {
                    new FixedSection("插件設定",
                        new CommandCell("WrathCombo", "/wrath"),
                        new CommandCell("RSR", "/rotation"),
                        new CommandCell("Bossmod", "/bmr"))
                }),

            new Card("職業", 0, false,
                new Section[] { new GearsetSection() }),

            new Card("表情", 0, false,
                new Section[]
                {
                    new EmotePinSection("自訂",
                        new CommandCell("大家好", "/p 安安 (oﾟvﾟ)b\n/wave"),
                        new CommandCell("謝謝大家", "/p 謝謝大家 (oﾟvﾟ)b\n/goodbye"))
                },
                new Section[]
                {
                    new EmoteListSection("最近使用", f => f.EmoteHistory)
                },
                new Section[]
                {
                    new EmoteListSection("常用", f => f.EmoteFavorites, 2)
                })
        };
    }

    /// <summary>有快捷鍵的開關（快捷鍵管理器每幀檢查這些）。</summary>
    public static IEnumerable<SwitchCell> HotkeyCells(IEnumerable<Card> cards) =>
        cards.SelectMany(c => c.Sections)
            .OfType<FixedSection>()
            .SelectMany(s => s.Cells)
            .OfType<SwitchCell>()
            .Where(c => c.Hotkey is { IsSet: true });
}
