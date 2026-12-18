using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace AetherKit.Tweaks;

/// <summary>
/// 移除重複幻化：投影台裡同一件道具放了好幾份的，留第一份，其他取出到背包。
/// 預設染色不同的不算重複（可以在選項關掉）。按下去先列出每件留哪一份、取哪幾份。
/// </summary>
public sealed unsafe class RemoveDuplicateGlamours : DresserTakeOutTweak
{
    private const string Section = "重複的道具";

    public override string Id => "remove-duplicate-glamours";
    public override string Name => "移除重複幻化";
    public override string Description => "投影台加「取出重複」按鈕，同一件道具放了好幾份的只留一份，其他取出到背包。";

    protected override string StartLabel => "取出重複";
    protected override string NothingMessage => "投影台裡沒有重複的";

    protected override List<TakeOutGroup> BuildPreview(MirageManager* mirage, List<string> notes)
    {
        var keepDyed = Config.DresserDuplicateKeepDyed;
        var copies = new Dictionary<(uint Id, byte Stain0, byte Stain1), List<DresserItem>>();
        var order = new List<(uint, byte, byte)>();

        var ids = mirage->PrismBoxItemIds;
        for (var i = 0; i < ids.Length; i++)
        {
            if (ids[i] == 0) continue;

            var item = DresserItem.At(mirage, i);
            var key = keepDyed
                ? (GlamourCommon.BaseId(item.Id), item.Stain0, item.Stain1)
                : (GlamourCommon.BaseId(item.Id), (byte)0, (byte)0);

            if (!copies.TryGetValue(key, out var list))
            {
                copies[key] = list = new List<DresserItem>();
                order.Add(key);
            }

            list.Add(item);
        }

        var result = new List<TakeOutGroup>();
        foreach (var key in order)
        {
            var list = copies[key];
            if (list.Count < 2) continue;

            var group = new TakeOutGroup(Section, $"{GlamourCommon.ItemName(key.Item1)} ×{list.Count}");
            group.Lines.Add($"留：{list[0].Label}");

            foreach (var item in list.Skip(1))
            {
                group.Lines.Add($"取出：{item.Label}");
                group.Items.Add(item);
            }

            result.Add(group);
        }

        return result;
    }

    protected override Action QuickOptions => DrawSettings;

    public override bool HasSettings => true;

    public override void DrawSettings()
    {
        var keep = Config.DresserDuplicateKeepDyed;
        if (ImGui.Checkbox("染色不同的不算重複", ref keep))
        {
            Config.DresserDuplicateKeepDyed = keep;
            Save();
        }
    }
}

/// <summary>
/// 移出可放收藏櫃的：投影台裡收藏櫃也收得下的道具取出到背包，之後可以改放收藏櫃，省投影台的格子。
/// 預覽分成「收藏櫃還沒有」（取出後拿去放）和「收藏櫃已經有了」（投影台那份是多的）。
/// </summary>
public sealed unsafe class RemoveArmoireItemsFromDresser : DresserTakeOutTweak
{
    private const string NotStored = "收藏櫃還沒有（取出後拿去放收藏櫃）";
    private const string Stored = "收藏櫃已經有了（投影台這份是多的，取出後可以賣掉或丟掉）";
    private const string Unknown = "收藏櫃收得下";

    public override string Id => "dresser-armoire-items";
    public override string Name => "移出可放收藏櫃的";
    public override string Description => "投影台加「取出可放收藏櫃的」按鈕，收藏櫃也收得下的道具取出到背包，之後可以改放收藏櫃。";

    protected override string StartLabel => "取出可放收藏櫃的";
    protected override string NothingMessage => "投影台裡沒有收藏櫃收得下的";

    protected override List<TakeOutGroup> BuildPreview(MirageManager* mirage, List<string> notes)
    {
        var rows = GlamourCommon.CabinetRows;
        var loaded = GlamourCommon.CabinetLoaded();
        if (!loaded)
            notes.Add("這次登入還沒打開過收藏櫃，分不出收藏櫃裡已經有哪些。先去打開一次收藏櫃再按，就會分開列。");

        var notStored = new List<TakeOutGroup>();
        var stored = new List<TakeOutGroup>();

        var ids = mirage->PrismBoxItemIds;
        for (var i = 0; i < ids.Length; i++)
        {
            if (ids[i] == 0 || !rows.TryGetValue(GlamourCommon.BaseId(ids[i]), out var row)) continue;

            var item = DresserItem.At(mirage, i);
            var inCabinet = loaded && GlamourCommon.InCabinet(row);
            var section = !loaded ? Unknown : inCabinet ? Stored : NotStored;

            var group = new TakeOutGroup(section, item.Label);
            group.Items.Add(item);
            (inCabinet ? stored : notStored).Add(group);
        }

        return notStored.Concat(stored).ToList();
    }
}
