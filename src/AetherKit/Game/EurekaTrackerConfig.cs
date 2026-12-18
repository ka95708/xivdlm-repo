using System.Collections.Generic;
using System.Linq;
using AetherKit.Game;
using Newtonsoft.Json;

namespace AetherKit;

/// <summary>優雷卡NM追蹤（EurekaTracker）的設定。</summary>
public class EurekaTrackerConfig
{
    /// <summary>
    /// 出現時要通知的 NM（存 NM 的 Id）。null = 預設（網站上的主要 NM）。
    /// 不直接給一份有內容的預設清單：載入設定時清單會被「加在後面」而不是取代，每次載入就多一份。
    /// </summary>
    public List<string>? NotifySpawn { get; set; }

    /// <summary>冷卻快結束要提醒的 NM（存 NM 的 Id），預設不提醒。</summary>
    public List<string> WatchCooldown { get; set; } = new();

    /// <summary>冷卻剩幾分鐘時提醒。</summary>
    public int CooldownLeadMinutes { get; set; } = 5;

    public bool NotifyReset { get; set; } = true;

    /// <summary>NM 出現通知時一起播提示音。</summary>
    public bool PlaySound { get; set; } = true;

    /// <summary>提示音編號，跟聊天欄的 &lt;se.1&gt;～&lt;se.16&gt; 一樣。</summary>
    public int SoundEffect { get; set; } = 6;

    /// <summary>提示音連續響幾次。</summary>
    public int SoundRepeat { get; set; } = 3;

    /// <summary>進入優雷卡時自動開啟追蹤視窗。</summary>
    public bool OpenInEureka { get; set; } = true;

    public static List<string> DefaultNotifySpawn() =>
        EurekaTrackerData.Nms.Where(n => n.Main).Select(n => n.Id).ToList();

    public bool NotifiesSpawn(string nmId) => (NotifySpawn ?? DefaultNotifySpawn()).Contains(nmId);

    /// <summary>勾或取消某隻的出現通知；第一次改時把預設變成實際的清單。</summary>
    public void SetNotifySpawn(string nmId, bool on)
    {
        NotifySpawn ??= DefaultNotifySpawn();
        if (on && !NotifySpawn.Contains(nmId)) NotifySpawn.Add(nmId);
        if (!on) NotifySpawn.Remove(nmId);
    }

    /// <summary>NM 列表的勾選設回預設：主要 NM 出現時通知、不提醒冷卻。</summary>
    public void ResetNmSelection()
    {
        NotifySpawn = null;
        WatchCooldown.Clear();
    }

    [JsonIgnore]
    public int NotifySpawnCount => (NotifySpawn ?? DefaultNotifySpawn()).Count;
}
