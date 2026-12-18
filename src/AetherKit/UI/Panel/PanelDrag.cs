using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace AetherKit.UI;

/// <summary>
/// 面板裡的拖曳：把套裝、情感動作拖進自訂區、排順序、拖出去移除。
/// 不用 ImGui 內建的拖放 — 它要「落點」是一個元件，而落點常常是一整塊區域（整欄、整個分區）。
/// 改成畫的時候登記落點矩形，放開滑鼠時找滑鼠底下最小的那一個：一列比整塊區域小，自然優先。
/// 不需要編輯模式：點一下照常執行，按住拖超過門檻才算拖曳。
/// </summary>
internal static class PanelDrag
{
    private static object? payload;
    private static string label = string.Empty;

    private static readonly List<(Vector2 Min, Vector2 Max, Action<object> Drop)> targets = new();

    public static bool Active => payload != null;

    /// <summary>剛畫完的那一格可以拖。拖超過門檻就開始，data 是放開時交給落點的東西。</summary>
    public static void Source(object data, string text)
    {
        if (payload != null || !ImGui.IsItemActive() || !ImGui.IsMouseDragging(ImGuiMouseButton.Left)) return;

        payload = data;
        label = text;
    }

    /// <summary>登記一個落點（這一幀有效）。accepts 不收這種東西就不登記。</summary>
    public static void Target<T>(Vector2 min, Vector2 max, Action<T> drop, Func<T, bool>? accepts = null) where T : class
    {
        if (payload is not T data || (accepts != null && !accepts(data))) return;

        targets.Add((min, max, o => drop((T)o)));
    }

    /// <summary>面板畫完後呼叫：畫落點框、跟著滑鼠的名稱；放開時交給落點。</summary>
    public static void Finish()
    {
        if (payload == null)
        {
            targets.Clear();
            return;
        }

        var theme = Plugin.Instance.Config.Theme;
        var mouse = ImGui.GetMousePos();
        var draw = ImGui.GetForegroundDrawList();

        var hit = -1;
        var hitArea = float.MaxValue;

        for (var i = 0; i < targets.Count; i++)
        {
            var (min, max, _) = targets[i];
            if (mouse.X < min.X || mouse.X > max.X || mouse.Y < min.Y || mouse.Y > max.Y) continue;

            var area = (max.X - min.X) * (max.Y - min.Y);
            if (area >= hitArea) continue;

            hit = i;
            hitArea = area;
        }

        if (hit >= 0)
            draw.AddRect(targets[hit].Min, targets[hit].Max, Paint.Color(theme.Accent), theme.Rounding, ImDrawFlags.None, 2f);

        // 跟著滑鼠的名稱
        var pos = mouse + new Vector2(14, 14);
        var size = ImGui.CalcTextSize(label) + new Vector2(theme.Padding * 2, theme.Gap * 2);
        draw.AddRectFilled(pos, pos + size, Paint.Color(theme.PanelBackground), theme.Rounding);
        draw.AddRect(pos, pos + size, Paint.Color(theme.Accent), theme.Rounding);
        draw.AddText(pos + new Vector2(theme.Padding, theme.Gap), Paint.Color(theme.TextPrimary), label);

        if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            var data = payload;
            payload = null;

            if (hit >= 0)
                targets[hit].Drop(data);
        }

        targets.Clear();
    }

    public static void Cancel()
    {
        payload = null;
        targets.Clear();
    }
}
