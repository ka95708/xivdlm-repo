using System;
using System.Collections.Generic;

namespace AetherKit.Game;

/// <summary>
/// 優雷卡四島的天氣預報與艾奧傑亞時間（日夜），算法和天氣機率表照 Eureka Tracker 網站，
/// 算出來的「即將可觸發」才會跟網站一致。時間都用 Unix 秒。
/// </summary>
public static class EurekaWeather
{
    /// <summary>一段天氣 = 艾奧傑亞 8 小時 = 現實 1400 秒。</summary>
    public const long Window = 1400;

    /// <summary>艾奧傑亞 1 分鐘 = 現實 175/60 秒。</summary>
    private const double RealSecondsPerEorzeaMinute = 175.0 / 60;

    // 機率 < 門檻就是這個天氣（網站的 WEATHER_RATES）
    private static readonly Dictionary<string, (int Max, string Name)[]> rates = new()
    {
        ["anemos"] = new[] { (30, "晴朗"), (60, "強風"), (90, "暴雨"), (100, "小雪") },
        ["pagos"] = new[] { (10, "晴朗"), (28, "薄霧"), (46, "熱浪"), (64, "小雪"), (82, "打雷"), (100, "暴雪") },
        ["pyros"] = new[] { (10, "晴朗"), (28, "熱浪"), (46, "打雷"), (64, "暴雪"), (82, "靈風"), (100, "小雪") },
        ["hydatos"] = new[] { (12, "晴朗"), (34, "暴雨"), (56, "妖霧"), (78, "雷雨"), (100, "小雪") },
    };

    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>某一段天氣開始時的機率（0–99）。</summary>
    private static int Chance(long unixSeconds)
    {
        var bell = unixSeconds / 175.0;
        var increment = (int)((bell + 8 - bell % 8) % 24);
        var totalDays = (uint)(unixSeconds / 4200);
        var x = unchecked(totalDays * 100 + (uint)increment);
        var step1 = unchecked((x << 11) ^ x);
        var step2 = (step1 >> 8) ^ step1;
        return (int)(step2 % 100);
    }

    /// <summary>某個時間點所在那一段的天氣。</summary>
    public static string WeatherAt(string zone, long unixSeconds)
    {
        var table = rates[zone];
        var chance = Chance(unixSeconds / Window * Window);
        foreach (var (max, name) in table)
        {
            if (chance < max) return name;
        }

        return table[^1].Name;
    }

    /// <summary>
    /// 現在是不是這個天氣：是的話回傳連續幾段同天氣一起算、還剩幾秒結束；
    /// 不是的話回傳幾秒後開始。找不到（理論上不會）回傳 null。
    /// </summary>
    public static (bool Current, long StartsIn, long EndsIn)? Find(string zone, string weather, long now)
    {
        var start = now / Window * Window;

        if (WeatherAt(zone, start) == weather)
        {
            var end = start + Window;
            for (var i = 1; i < 50 && WeatherAt(zone, end) == weather; i++)
                end += Window;
            return (true, 0, end - now);
        }

        for (var i = 1; i < 50; i++)
        {
            var s = start + i * Window;
            if (WeatherAt(zone, s) == weather) return (false, s - now, 0);
        }

        return null;
    }

    /// <summary>從某個時間起第一個是這個天氣的時刻（已經是就回傳那個時間）。</summary>
    public static long? EffectiveFrom(string zone, string weather, long from)
    {
        var start = from / Window * Window;
        for (var i = 0; i < 80; i++)
        {
            var s = start + i * Window;
            if (WeatherAt(zone, s) == weather) return Math.Max(from, s);
        }

        return null;
    }

    /// <summary>艾奧傑亞時間（時、分）。</summary>
    public static (int Hour, int Minute) EorzeaTime(long unixMilliseconds)
    {
        var minutes = (long)Math.Floor(unixMilliseconds / (175000.0 / 60));
        return ((int)(minutes / 60 % 24), (int)(minutes % 60));
    }

    /// <summary>現在是不是夜晚（艾奧傑亞 18:00–05:59），和還有幾秒換日夜。</summary>
    public static (bool Night, double SecondsLeft) Night(long unixMilliseconds)
    {
        var (hour, minute) = EorzeaTime(unixMilliseconds);
        var night = hour >= 18 || hour < 6;

        int remaining;
        if (night)
            remaining = hour >= 18 ? (24 - hour) * 60 - minute + 6 * 60 : (6 - hour) * 60 - minute;
        else
            remaining = (18 - hour) * 60 - minute;

        return (night, remaining * RealSecondsPerEorzeaMinute);
    }
}
