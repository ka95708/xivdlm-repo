using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;

namespace AetherKit.UI;

/// <summary>
/// 游標旁的提示圖示：自動循環開著時，在滑鼠旁畫一個圓形圖示，外圈轉動，一眼看得出「正在自動打」。
/// 畫在最上層的 draw list，不是視窗 — 不會擋到滑鼠，也不會被其他視窗蓋住。
/// </summary>
public static class CursorOverlay
{
    /// <summary>裁掉遊戲圖示自帶的方框邊，裁成圓形才乾淨。</summary>
    private const float IconCrop = 0.08f;

    /// <summary>每段弧線佔多少角度。兩段各 140°，中間留兩個 40° 的缺口。</summary>
    private const float ArcSpan = MathF.PI * 140f / 180f;

    private const int ArcSegments = 24;

    private const uint IconId = 101;

    /// <summary>圖示的直徑。外圈畫在它外面。</summary>
    private const float Size = 28f;

    /// <summary>離游標尖端多遠（右下方）。</summary>
    private static readonly Vector2 Offset = new(4f, 18f);

    private const float Opacity = 0.9f;

    /// <summary>外圈每秒轉幾圈。</summary>
    private const float Speed = 0.8f;

    private const float RingGap = 3f;
    private const float HeadWidth = 3.5f;
    private const float TailWidth = 0.6f;

    public static void Draw(Plugin plugin)
    {
        // 每幀都要追按鍵狀態，才抓得到「按下的那一刻」
        var dragging = IsDraggingInGame();
        if (dragging || plugin.Toolbar.Rotation.AutoOn != true) return;

        var outer = Size + (RingGap + HeadWidth) * 2f;
        var center = ImGui.GetMousePos() + Offset + new Vector2(outer / 2f);
        DrawIndicator(ImGui.GetForegroundDrawList(), center, plugin.Config.Theme);
    }

    private const int VkLeftButton = 0x01;
    private const int VkRightButton = 0x02;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    private static bool buttonWasDown;
    private static bool draggingInGame;

    /// <summary>
    /// 按住滑鼠在遊戲畫面上（不是在 ImGui 上）通常是在轉視角，那時遊戲游標會消失，
    /// 提示還留在原地反而奇怪。
    ///
    /// 按鍵狀態要問 Windows：轉視角時遊戲會接管滑鼠，ImGui 收不到那次按下，
    /// 用 ImGui.IsMouseDown 會一直是 false。「按在哪」則在按下的那一刻判斷，
    /// 之後拖到插件視窗上也不改變。
    /// </summary>
    private static bool IsDraggingInGame()
    {
        var down = (GetAsyncKeyState(VkLeftButton) & 0x8000) != 0
                   || (GetAsyncKeyState(VkRightButton) & 0x8000) != 0;

        if (down && !buttonWasDown)
            draggingInGame = !ImGui.GetIO().WantCaptureMouse;
        else if (!down)
            draggingInGame = false;

        buttonWasDown = down;
        return draggingInGame;
    }

    private static void DrawIndicator(ImDrawListPtr draw, Vector2 center, Theme theme)
    {
        var radius = Size / 2f;

        // 深色底圈：亮的場景上圖示邊緣才看得清楚
        draw.AddCircleFilled(center, radius + 1f, Paint.Color(theme.PanelBackground with { W = theme.PanelBackground.W * Opacity }));

        if (Icons.Get(IconId) is { } texture)
        {
            var half = new Vector2(radius);

            // 圓角等於邊長一半就是正圓
            draw.AddImageRounded(texture.Handle, center - half, center + half,
                new Vector2(IconCrop), new Vector2(1f - IconCrop),
                Paint.Color(new Vector4(1f, 1f, 1f, Opacity)), radius);
        }

        DrawRing(draw, center, theme.Accent with { W = theme.Accent.W * Opacity });
    }

    /// <summary>
    /// 兩段弧線，頭粗尾細，一起繞著圖示轉。角度往正方向增加（螢幕上是順時針），
    /// 所以頭在弧線的結尾、領著尾巴跑。
    /// </summary>
    private static void DrawRing(ImDrawListPtr draw, Vector2 center, Vector4 color)
    {
        var radius = Size / 2f + RingGap + HeadWidth / 2f;

        var turns = ImGui.GetTime() * Speed;
        var rotation = (float)(turns % 1.0 * Math.PI * 2.0);
        var packed = Paint.Color(color);

        for (var arc = 0; arc < 2; arc++)
        {
            var start = rotation + arc * MathF.PI;
            var previous = Edge(center, radius, start, TailWidth);

            for (var i = 1; i <= ArcSegments; i++)
            {
                var t = i / (float)ArcSegments;
                var current = Edge(center, radius, start + ArcSpan * t, TailWidth + (HeadWidth - TailWidth) * t);

                // 每一小段是一個四邊形：上一個點的內外緣 → 這一個點的內外緣
                draw.AddQuadFilled(previous.Outer, current.Outer, current.Inner, previous.Inner, packed);
                previous = current;
            }

            // 頭端補一個圓，看起來是圓頭而不是被切平
            var tip = center + Direction(start + ArcSpan) * radius;
            draw.AddCircleFilled(tip, HeadWidth / 2f, packed);
        }
    }

    private static (Vector2 Outer, Vector2 Inner) Edge(Vector2 center, float radius, float angle, float width)
    {
        var direction = Direction(angle);
        return (center + direction * (radius + width / 2f), center + direction * (radius - width / 2f));
    }

    private static Vector2 Direction(float angle) => new(MathF.Cos(angle), MathF.Sin(angle));
}
