using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;

namespace AetherKit.Game;

/// <summary>套裝列表的一組套裝。Index = 遊戲裡的套裝編號（從 0 算），換套裝用；Name＋Job 用來對自訂欄的釘選。</summary>
public readonly record struct GearsetEntry(int Index, string Name, uint Job, JobRole Role, ActionItem Face);

/// <summary>面板上的一個情感動作。</summary>
public readonly record struct EmoteEntry(ushort Id, ActionItem Face);

/// <summary>
/// 面板裡從遊戲讀的內容：套裝、情感動作。每幀重讀 — 資料都在記憶體裡，
/// 而且遊戲那邊一改（新增套裝、做了新的情感動作）就立刻反映。
///
/// 這裡只回答「有什麼」，不管顏色或排版。
/// </summary>
public static unsafe class PanelContent
{
    public static List<GearsetEntry> Gearsets()
    {
        var result = new List<(GearsetEntry Entry, byte Priority)>();
        var module = RaptureGearsetModule.Instance();
        if (module == null) return new List<GearsetEntry>();

        var jobs = Services.Data.GetExcelSheet<ClassJob>();

        for (var i = 0; i < 100; i++)
        {
            if (!module->IsValidGearset(i)) continue;

            var entry = module->GetGearset(i);
            if (entry == null) continue;

            var name = entry->NameString;
            if (string.IsNullOrWhiteSpace(name)) continue;

            var job = jobs?.GetRowOrDefault(entry->ClassJob);
            var abbreviation = job?.Abbreviation.ExtractText() ?? string.Empty;
            var icon = module->GetClassJobIconForGearset(i);

            var face = new ActionItem
            {
                Label = name,
                SubLabel = string.IsNullOrEmpty(abbreviation)
                    ? $"IL {entry->ItemLevel}"
                    : $"{abbreviation} · IL {entry->ItemLevel}",
                IconId = (uint)Math.Max(0, icon)
            };

            var role = RoleOf(entry->ClassJob, job?.Role ?? 0, job?.PrimaryStat ?? 0);
            result.Add((new GearsetEntry(i, name, entry->ClassJob, role, face), job?.UIPriority ?? byte.MaxValue));
        }

        // 小組裡的順序跟遊戲職業頁一樣（騎士、戰士、暗黑騎士…），同職業多組時照套裝編號。
        // OrderBy 是穩定排序，同職業的相對順序不變
        return result.OrderBy(x => x.Priority).Select(x => x.Entry).ToList();
    }

    /// <summary>主屬性是智力的遠程算魔法職業（BaseParam 4 = 智力）。</summary>
    private const byte Intelligence = 4;

    /// <summary>
    /// ClassJob.Role 只分到坦克／近戰／遠程／治療，生產採集是 0，
    /// 所以生產採集改用職業 ID 分段判斷；遠程再用主屬性分物理與魔法。
    /// </summary>
    private static JobRole RoleOf(byte classJob, byte role, byte primaryStat) => classJob switch
    {
        >= 8 and <= 15 => JobRole.Crafter,
        >= 16 and <= 18 => JobRole.Gatherer,
        _ => role switch
        {
            1 => JobRole.Tank,
            2 => JobRole.Melee,
            4 => JobRole.Healer,
            _ => primaryStat == Intelligence ? JobRole.MagicalRanged : JobRole.PhysicalRanged
        }
    };

    /// <summary>情感動作視窗的「常用」。</summary>
    public static List<EmoteEntry> EmoteFavorites()
    {
        var module = EmoteHistoryModule.Instance();
        return module == null ? new List<EmoteEntry>() : Emotes(module->Favorites);
    }

    /// <summary>情感動作視窗的「履歷」：最近做過的情感動作，新的在前面。</summary>
    public static List<EmoteEntry> EmoteHistory()
    {
        var module = EmoteHistoryModule.Instance();
        return module == null ? new List<EmoteEntry>() : Emotes(module->History);
    }

    public static List<EmoteEntry> Emotes(ReadOnlySpan<ushort> ids)
    {
        var result = new List<EmoteEntry>(ids.Length);

        foreach (var id in ids)
        {
            if (Emote(id) is { } entry)
                result.Add(entry);
        }

        return result;
    }

    public static List<EmoteEntry> Emotes(IEnumerable<uint> ids)
    {
        var result = new List<EmoteEntry>();

        foreach (var id in ids)
        {
            if (id <= ushort.MaxValue && Emote((ushort)id) is { } entry)
                result.Add(entry);
        }

        return result;
    }

    /// <summary>名稱、圖示、指令查一次就記住，不用每幀查表。</summary>
    private static readonly Dictionary<ushort, EmoteEntry?> emoteCache = new();

    private static EmoteEntry? Emote(ushort id)
    {
        if (id == 0) return null;
        if (emoteCache.TryGetValue(id, out var cached)) return cached;

        EmoteEntry? result = null;

        if (Services.Data.GetExcelSheet<Emote>()?.GetRowOrDefault(id) is { } emote)
        {
            var name = emote.Name.ExtractText();
            if (!string.IsNullOrWhiteSpace(name))
            {
                result = new EmoteEntry(id, new ActionItem
                {
                    Label = name,
                    SubLabel = GameCommands.Emote(emote),
                    IconId = emote.Icon
                });
            }
        }

        emoteCache[id] = result;
        return result;
    }
}
