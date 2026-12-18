using System.Collections.Generic;
using System.Linq;

namespace AetherKit.Game;

/// <summary>
/// 優雷卡NM追蹤用的靜態資料：四座島、各島的 NM。
/// Id、名稱、暱稱照 Eureka Tracker 網站（cookiebox0501.github.io/Eureka-Tracker）的 NM_DATA，
/// 網站用這些 Id 當資料庫的鍵，網站改版改了 Id 這裡要跟著改。
/// </summary>
public static class EurekaTrackerData
{
    /// <summary>一座島。Key = 網站的區域代號；Territory 用來從遊戲文字表讀台服地名。</summary>
    public sealed record Zone(string Key, uint Territory, string Fallback, string Short);

    /// <summary>
    /// 一隻 NM。Main = 網站上的主要 NM（掉寶、王級，有天氣或時間條件的那些）；
    /// 其它 NM 是網站 v2.6 加的「其它 NM」。
    /// </summary>
    public sealed record Nm(string Id, string Zone, string Name, string Nickname, int Level, bool Main, string? Weather = null, bool Night = false)
    {
        public bool HasCondition => Weather != null || Night;
    }

    public static readonly IReadOnlyList<Zone> Zones = new Zone[]
    {
        new("anemos", 732, "常風之地", "風"),
        new("pagos", 763, "恆冰之地", "冰"),
        new("pyros", 795, "湧火之地", "火"),
        new("hydatos", 827, "豐水之地", "水"),
    };

    public static readonly IReadOnlyList<Nm> Nms = BuildNms();

    private static readonly Dictionary<string, Nm> byId = Nms.ToDictionary(n => n.Id);
    private static readonly Dictionary<string, string> zoneNames = new();

    public static Nm? Find(string id) => byId.GetValueOrDefault(id);

    /// <summary>島名：遊戲文字表的台服地名，讀不到用內建的。</summary>
    public static string ZoneName(string key)
    {
        if (zoneNames.TryGetValue(key, out var name)) return name;

        var zone = Zones.FirstOrDefault(z => z.Key == key);
        if (zone == null) return key;

        var read = Aetherytes.ZoneName(zone.Territory);
        name = read.StartsWith("區域 #") ? zone.Fallback : read;
        zoneNames[key] = name;
        return name;
    }

    /// <summary>島名縮成一個字（風、冰、火、水），窄的清單用。</summary>
    public static string ZoneShort(string key) => Zones.FirstOrDefault(z => z.Key == key)?.Short ?? key;

    private static List<Nm> BuildNms()
    {
        var list = new List<Nm>
        {
            new("pazuzu", "anemos", "帕祖祖", "暴風魔王(PZZ)", 20, true, "強風", true),

            new("arthro", "pagos", "亞瑟羅王", "螃蟹", 29, true, "薄霧"),
            new("cassie", "pagos", "複製魔花凱西", "KC", 35, true, "暴雪"),
            new("louhi", "pagos", "婁希", "蒼藍冰刃", 35, true, Night: true),

            new("lamebrix", "pyros", "傭兵雷姆普里克斯", "傭兵", 45, true),
            new("yinyang", "pyros", "陰·陽", "YY", 49, true),
            new("skoll", "pyros", "斯庫爾", "狗", 50, true, "暴雪"),
            new("penthesilea", "pyros", "彭忒西勒亞", "炎蝶的女王", 50, true, "熱浪"),

            new("molech", "hydatos", "摩洛", "牛", 52, true),
            new("goldemar", "hydatos", "戈爾德馬爾王", "馬王", 56, true, Night: true),
            new("ceto", "hydatos", "刻托", "CT", 59, true),
            new("pw", "hydatos", "起源守望者", "水晶之龍(PW)", 60, true),
        };

        // 其它 NM：Id 格式 o_區域_等級_編號
        (string Id, string Name)[] others =
        {
            ("o_anemos_1_2959", "科里多仙人刺"), ("o_anemos_2_2093", "常風領主"), ("o_anemos_3_5872", "忒勒斯"),
            ("o_anemos_4_6031", "常風皇帝"), ("o_anemos_5_3368", "卡利斯托"), ("o_anemos_6_5722", "群偶"),
            ("o_anemos_7_2923", "哲罕南"), ("o_anemos_8_2668", "阿米特"), ("o_anemos_9_6986", "蓋因"),
            ("o_anemos_10_7975", "龐巴德"), ("o_anemos_11_5228", "塞爾凱特"), ("o_anemos_12_7277", "武斷魔花茱莉卡"),
            ("o_anemos_13_4187", "白騎士"), ("o_anemos_14_942", "波呂斐摩斯"), ("o_anemos_15_4295", "闊步西牟鳥"),
            ("o_anemos_16_5231", "極其危險物質"), ("o_anemos_17_4403", "法夫納"), ("o_anemos_18_9636", "阿瑪洛克"),
            ("o_anemos_19_8804", "拉瑪什圖"),

            ("o_pagos_20_4005", "雪之女王"), ("o_pagos_21_8448", "塔克西姆"), ("o_pagos_22_5316", "灰燼龍"),
            ("o_pagos_23_7297", "異形魔蟲"), ("o_pagos_24_9984", "安娜波"), ("o_pagos_25_175", "白澤"),
            ("o_pagos_26_8076", "雪屋王"), ("o_pagos_27_5784", "阿薩格"), ("o_pagos_28_9276", "蘇羅毗"),
            ("o_pagos_30_3536", "牛頭魔長老／看守"), ("o_pagos_31_6136", "優雷卡聖牛"), ("o_pagos_32_570", "哈達約什"),
            ("o_pagos_33_4840", "荷魯斯"), ("o_pagos_34_3437", "總領安哥拉·曼紐"),

            ("o_pyros_35_7030", "琉科西亞"), ("o_pyros_36_3335", "佛勞洛斯"), ("o_pyros_37_989", "詭辯者"),
            ("o_pyros_38_1244", "格拉菲亞卡內"), ("o_pyros_39_2267", "阿斯卡拉福斯"), ("o_pyros_40_6992", "巴錢大公爵"),
            ("o_pyros_41_2613", "埃托洛斯"), ("o_pyros_42_9107", "來薩特"), ("o_pyros_43_853", "火巨人"),
            ("o_pyros_44_8032", "伊麗絲"), ("o_pyros_46_1074", "閃電督軍"), ("o_pyros_47_1030", "樵夫傑科"),
            ("o_pyros_48_1869", "明眸"),

            ("o_hydatos_50_8658", "卡拉墨魚"), ("o_hydatos_51_7072", "劍齒象"), ("o_hydatos_53_2207", "皮艾薩邪鳥"),
            ("o_hydatos_54_5861", "霜鬃獵魔"), ("o_hydatos_55_2653", "達佛涅"), ("o_hydatos_57_4205", "琉刻"),
            ("o_hydatos_58_4972", "巴龍"),
        };

        foreach (var (id, name) in others)
        {
            var parts = id.Split('_');
            list.Add(new Nm(id, parts[1], name, string.Empty, int.Parse(parts[2]), false));
        }

        return list.OrderBy(n => Zones.ToList().FindIndex(z => z.Key == n.Zone)).ThenBy(n => n.Level).ToList();
    }
}
