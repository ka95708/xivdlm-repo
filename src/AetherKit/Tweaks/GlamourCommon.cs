using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;
using AetherKit.Core;

namespace AetherKit.Tweaks;

/// <summary>
/// 幻化這組小功能共用的資料：收藏櫃收得下哪些道具、套裝用到哪些裝備、
/// 投影台裡有什麼、右鍵選單裡找某個選項。全部只讀遊戲資料，不做任何動作。
/// </summary>
internal static unsafe class GlamourCommon
{
    /// <summary>HQ（+1000000）、收藏品（+500000）的編號都取這個餘數就是原本的道具編號。</summary>
    private const uint BaseIdModulo = 500_000;

    /// <summary>右鍵選單（ContextMenu）：第 0 個值是選項數，選項文字從第 7 個開始。</summary>
    private const int MenuCountIndex = 0;
    private const int MenuFirstTextIndex = 7;

    /// <summary>HQ 道具名稱後面的圖示字元。</summary>
    public const char HqGlyph = '';

    /// <summary>背包四頁。</summary>
    public static readonly InventoryType[] Bags =
    {
        InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4
    };

    /// <summary>兵裝庫各欄（不含靈魂水晶）。</summary>
    public static readonly InventoryType[] Armoury =
    {
        InventoryType.ArmoryMainHand, InventoryType.ArmoryOffHand, InventoryType.ArmoryHead, InventoryType.ArmoryBody,
        InventoryType.ArmoryHands, InventoryType.ArmoryLegs, InventoryType.ArmoryFeets, InventoryType.ArmoryEar,
        InventoryType.ArmoryNeck, InventoryType.ArmoryWrist, InventoryType.ArmoryRings
    };

    private static Dictionary<uint, uint>? cabinetRows;

    /// <summary>道具編號 → 收藏櫃表（Cabinet）的列編號；不在表裡就是收藏櫃收不下。</summary>
    public static Dictionary<uint, uint> CabinetRows => cabinetRows ??= BuildCabinetRows();

    public static uint BaseId(uint itemId) => itemId % BaseIdModulo;

    private static Dictionary<uint, uint> BuildCabinetRows()
    {
        var rows = new Dictionary<uint, uint>();
        foreach (var row in Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Cabinet>())
        {
            if (row.Item.RowId != 0)
                rows[row.Item.RowId] = row.RowId;
        }

        return rows;
    }

    /// <summary>收藏櫃資料讀到了沒（這次登入要打開過收藏櫃才有）。</summary>
    public static bool CabinetLoaded()
    {
        var ui = FFXIVClientStructs.FFXIV.Client.Game.UI.UIState.Instance();
        return ui != null && ui->Cabinet.IsCabinetLoaded();
    }

    /// <summary>這件道具已經收在收藏櫃裡了嗎。</summary>
    public static bool InCabinet(uint row)
    {
        var ui = FFXIVClientStructs.FFXIV.Client.Game.UI.UIState.Instance();
        return ui != null && ui->Cabinet.IsItemInCabinet((int)row);
    }

    /// <summary>所有套裝（套裝列表）用到的裝備，存原本的道具編號（不分 HQ）。</summary>
    public static HashSet<uint> GearsetItemIds()
    {
        var result = new HashSet<uint>();
        var module = RaptureGearsetModule.Instance();
        if (module == null) return result;

        foreach (ref var entry in module->Entries)
        {
            if (!entry.Flags.HasFlag(RaptureGearsetModule.GearsetFlag.Exists)) continue;

            foreach (ref var item in entry.Items)
            {
                if (item.ItemId != 0)
                    result.Add(BaseId(item.ItemId));
            }
        }

        return result;
    }

    /// <summary>道具名稱（遊戲語言）；找不到是空字串。</summary>
    public static string ItemName(uint itemId) =>
        Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(BaseId(itemId))?.Name.ExtractText() ?? string.Empty;

    /// <summary>兩個染色的名稱（遊戲語言），用「、」接起來；沒染的那個不列。</summary>
    public static string StainName(byte stain0, byte stain1)
    {
        var sheet = Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Stain>();
        var names = new List<string>();

        foreach (var stain in new[] { stain0, stain1 })
        {
            if (stain == 0) continue;

            var name = sheet.GetRowOrDefault(stain)?.Name.ExtractText();
            names.Add(string.IsNullOrEmpty(name) ? $"#{stain}" : name);
        }

        return string.Join("、", names);
    }

    /// <summary>投影台資料讀到了沒；讀到了才給 MirageManager。</summary>
    public static MirageManager* PrismBox()
    {
        var mirage = MirageManager.Instance();
        return mirage != null && mirage->PrismBoxRequested && mirage->PrismBoxLoaded ? mirage : null;
    }

    /// <summary>右鍵選單裡文字等於（或包含）text 的選項位置；沒有是 -1。</summary>
    public static int FindMenuEntry(AtkUnitBase* menu, string text)
    {
        if (menu == null || string.IsNullOrEmpty(text)) return -1;

        var count = menu->AtkValuesCount > MenuCountIndex ? (int)menu->AtkValues[MenuCountIndex].UInt : 0;
        for (var i = 0; i < count; i++)
        {
            var entry = Addons.ValueText(menu, MenuFirstTextIndex + i);
            if (entry.Contains(text, StringComparison.Ordinal)) return i;
        }

        return -1;
    }

    /// <summary>點右鍵選單第 index 個選項，跟滑鼠點下去送的 callback 一樣。</summary>
    public static void ClickMenuEntry(AtkUnitBase* menu, int index) => Addons.Fire(menu, 0, index, 0u, 0, 0);
}

/// <summary>投影台裡的一件：道具編號（含 HQ 偏移）和兩個染色。同一個值的幾件視為一樣。</summary>
public readonly unsafe record struct DresserItem(uint Id, byte Stain0, byte Stain1)
{
    public static DresserItem At(MirageManager* mirage, int index) =>
        new(mirage->PrismBoxItemIds[index], mirage->PrismBoxStain0Ids[index], mirage->PrismBoxStain1Ids[index]);

    public bool Dyed => Stain0 != 0 || Stain1 != 0;

    /// <summary>給人看的名稱：道具名、HQ 記號、染色。</summary>
    public string Label
    {
        get
        {
            var name = GlamourCommon.ItemName(Id);
            if (Id >= 1_000_000) name += GlamourCommon.HqGlyph;
            return Dyed ? $"{name}（染色：{GlamourCommon.StainName(Stain0, Stain1)}）" : name;
        }
    }
}

/// <summary>預覽裡的一組（一套套裝、一件重複的道具……）。勾了就取出 Items；Items 是空的只是給人看的資訊。</summary>
public sealed class TakeOutGroup
{
    public TakeOutGroup(string section, string title, bool selected = true)
    {
        Section = section;
        Title = title;
        Selected = selected;
    }

    public string Section { get; }
    public string Title { get; }
    public List<string> Lines { get; } = new();
    public List<DresserItem> Items { get; } = new();
    public bool Selected;
}

/// <summary>
/// 「從投影台把某些幻影取出來」的共用部分。按下按鈕先跳預覽，一組一行可以取消勾選，
/// 按「開始取出」後才開始：每一步找下一個要取的，用投影台「取出」同一個動作取出一件。
/// 取出的道具會回到背包，背包滿了就停。
/// </summary>
public abstract unsafe class DresserTakeOutTweak : LoopTweak
{
    private static readonly Vector4 WarnColor = new(1f, 0.75f, 0.3f, 1f);

    private List<TakeOutGroup>? preview;
    private List<string> previewNotes = new();

    /// <summary>要取幾件，和開始時投影台裡各有幾件（取出的件數 = 開始時 − 現在）。</summary>
    private Dictionary<DresserItem, int> planCounts = new();
    private Dictionary<DresserItem, int> startCounts = new();

    public override TweakGroup Group => TweakGroup.Glamour;
    public override string Where => "投影台視窗上方";

    protected override string Addon => "MiragePrismPrismBox";

    /// <summary>預覽的內容，照顯示順序；同一個 Section 的會放在一起。notes 是整個預覽上方的提醒。</summary>
    protected abstract List<TakeOutGroup> BuildPreview(MirageManager* mirage, List<string> notes);

    /// <summary>一組都沒有時的訊息。</summary>
    protected virtual string NothingMessage => "沒有要取出的";

    protected override void OnStartClicked()
    {
        var mirage = GlamourCommon.PrismBox();
        if (mirage == null)
        {
            Notify.Error(Name, "投影台資料還沒讀到，等視窗載入完再按");
            return;
        }

        var notes = new List<string>();
        var groups = BuildPreview(mirage, notes);
        if (groups.Count == 0)
        {
            Notify.Error(Name, NothingMessage);
            return;
        }

        preview = groups;
        previewNotes = notes;
        Log.Write($"預覽：{groups.Count} 組，可取 {groups.Sum(g => g.Items.Count)} 件");
    }

    protected override string? CanStart(AtkUnitBase* addon)
    {
        var mirage = GlamourCommon.PrismBox();
        if (mirage == null) return "投影台資料還沒讀到，等視窗載入完再按";
        if (planCounts.Count == 0) return "沒有勾選要取出的";

        startCounts = CountItems(mirage).ToDictionary(p => p.Key, p => p.Value.Count);
        return null;
    }

    /// <summary>
    /// 現在投影台裡還要取出的格子，照順序。每種只看還差幾件；同一種有好幾件時從後面的取，
    /// 「取出重複」留下的就是最前面那一件。
    /// </summary>
    private List<int> Targets(MirageManager* mirage)
    {
        var result = new List<int>();
        var current = CountItems(mirage);

        foreach (var (item, want) in planCounts)
        {
            if (!current.TryGetValue(item, out var slots)) continue;

            var taken = startCounts.GetValueOrDefault(item) - slots.Count;
            var remaining = Math.Min(want - taken, slots.Count);
            for (var i = 0; i < remaining; i++)
                result.Add(slots[slots.Count - 1 - i]);
        }

        return result;
    }

    private static Dictionary<DresserItem, List<int>> CountItems(MirageManager* mirage)
    {
        var result = new Dictionary<DresserItem, List<int>>();
        var ids = mirage->PrismBoxItemIds;

        for (var i = 0; i < ids.Length; i++)
        {
            if (ids[i] == 0) continue;

            var item = DresserItem.At(mirage, i);
            if (!result.TryGetValue(item, out var slots)) result[item] = slots = new List<int>();
            slots.Add(i);
        }

        return result;
    }

    public override void Draw()
    {
        if (preview == null) return;

        if (Running || Addons.Get(Addon) == null)
        {
            preview = null;
            return;
        }

        var open = true;
        ImGui.SetNextWindowSize(new Vector2(480, 520), ImGuiCond.FirstUseEver);

        if (ImGui.Begin($"{Name}：預覽###aetherkit-takeout-{Id}", ref open))
            DrawPreview(preview);

        ImGui.End();

        if (!open) preview = null;
    }

    private void DrawPreview(List<TakeOutGroup> groups)
    {
        var count = groups.Where(g => g.Selected).Sum(g => g.Items.Count);
        var free = FreeSlots();

        ImGui.TextUnformatted($"勾選的會取出 {count} 件，背包空 {free} 格");
        if (count > free) DrawWarning("背包放不下全部，滿了就會停");

        foreach (var note in previewNotes)
            DrawWarning(note);

        if (ImGui.SmallButton("全選")) SelectAll(groups, true);
        ImGui.SameLine();
        if (ImGui.SmallButton("全不選")) SelectAll(groups, false);

        if (ImGui.BeginChild("##takeout-list", new Vector2(0, -ImGui.GetFrameHeightWithSpacing()), true))
        {
            foreach (var section in groups.Select(g => g.Section).Distinct().ToList())
                DrawSection(section, groups.Where(g => g.Section == section).ToList());
        }

        ImGui.EndChild();

        ImGui.BeginDisabled(count == 0);
        var start = ImGui.Button($"開始取出（{count} 件）");
        ImGui.EndDisabled();

        ImGui.SameLine();
        if (ImGui.Button("取消")) preview = null;

        if (start) StartPlan(groups);
    }

    private static void DrawSection(string section, List<TakeOutGroup> groups)
    {
        var selectable = groups.Any(g => g.Items.Count > 0);
        var flags = selectable ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None;

        if (!ImGui.CollapsingHeader($"{section}（{groups.Count}）###{section}", flags)) return;

        ImGui.PushID(section);
        for (var i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            ImGui.PushID(i);

            if (group.Items.Count > 0)
                ImGui.Checkbox(group.Title, ref group.Selected);
            else
                ImGui.BulletText(group.Title);

            if (group.Lines.Count > 0)
            {
                ImGui.Indent();
                foreach (var line in group.Lines)
                    ImGui.TextDisabled(line);
                ImGui.Unindent();
            }

            ImGui.PopID();
        }

        ImGui.PopID();
    }

    private static void DrawWarning(string text)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, WarnColor);
        ImGui.TextWrapped(text);
        ImGui.PopStyleColor();
    }

    private static void SelectAll(List<TakeOutGroup> groups, bool value)
    {
        foreach (var group in groups)
        {
            if (group.Items.Count > 0) group.Selected = value;
        }
    }

    private void StartPlan(List<TakeOutGroup> groups)
    {
        planCounts = new Dictionary<DresserItem, int>();
        foreach (var group in groups.Where(g => g.Selected))
        {
            foreach (var item in group.Items)
                planCounts[item] = planCounts.GetValueOrDefault(item) + 1;
        }

        preview = null;
        Log.Write($"開始取出：勾了 {groups.Count(g => g.Selected && g.Items.Count > 0)} 組，{planCounts.Values.Sum()} 件");
        Start();
    }

    protected override string? Step(AtkUnitBase* addon, DateTime now)
    {
        if (EventBusy)
        {
            Wait(TimeSpan.FromMilliseconds(200));
            return null;
        }

        var mirage = GlamourCommon.PrismBox();
        if (mirage == null)
        {
            Wait(TimeSpan.FromMilliseconds(500));
            return null;
        }

        var targets = Targets(mirage);
        if (targets.Count == 0) return $"完成，共取出 {Done} 件";
        if (!Progress(targets.Count)) return "取出沒有進行，停止";
        if (FreeSlots() == 0) return $"背包滿了，停止（已取出 {Done} 件）";

        var index = targets[0];
        Log.Write($"取出 第 {index} 格 道具={mirage->PrismBoxItemIds[index]}（剩 {targets.Count} 件）");
        mirage->RestorePrismBoxItem((uint)index);
        Wait(TimeSpan.FromMilliseconds(800));
        return null;
    }
}
